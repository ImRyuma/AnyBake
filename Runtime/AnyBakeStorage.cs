using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace AnyBake
{
    // Unity only serializes lightmap bindings through its own LightingDataAsset, so we re-apply them on load. Each storage
    // adds its lightmaps to the ones already loaded (scenes loaded additively each keep theirs) and frees them on unload.
    // Static batching keeps each renderer's lightmapScaleOffset, so it needs nothing here (checked in 2022.3 and 6000.0 Windows builds).
    [ExecuteAlways]
    public class AnyBakeStorage : MonoBehaviour
    {
        public Texture2D[] lightmaps = new Texture2D[0];
        public Texture2D[] directions = new Texture2D[0]; // empty, or one dominant-direction map per lightmap
        // SH lightmaps: L1x, L1y, L1z of each lightmap. RNM: the second and third map of each (the first is the lightmap). Empty for others.
        public Texture2D[] harmonics = new Texture2D[0];
        public Texture2D[] shadowMasks = new Texture2D[0]; // empty, or one shadowmask per lightmap (Shadowmask lighting mode)
        public Renderer[] renderers = new Renderer[0];
        public int[] indices = new int[0];
        public Vector4[] scaleOffsets = new Vector4[0];
        public Terrain[] terrains = new Terrain[0];
        public int[] terrainIndices = new int[0];
        public Vector4[] terrainScaleOffsets = new Vector4[0];
        public ReflectionProbe[] reflectionProbes = new ReflectionProbe[0]; // Baked reflection probes, rendered after the lightmaps
        public Texture[] reflectionTextures = new Texture[0];
        // Baked and Mixed lights, with what the bake made of them (lightmap bake type, mixed lighting mode, shadowmask channel,
        // probe occlusion index). In a build Unity reads that from its own lighting data, which AnyBake does not write:
        // without it, a player draws baked lights in realtime on top of their lightmaps.
        public Light[] lights = new Light[0];
        public Vector4[] lightOutputs = new Vector4[0];
        // Scene: the scene's last bake. State: one kept under a name, inactive until Show. Prefab: the part of a bake a prefab takes along.
        public enum Kind { Scene, State, Prefab }
        [HideInInspector] public Kind kind;
        [HideInInspector] public string stateName = "";
        public AnyBakeProbes probes; // light probes to put back when states are switched; empty in scenes without states
        public AnyBakeVolume[] volumes = new AnyBakeVolume[0];
        public Texture3D[] volumeTextures = new Texture3D[0]; // three per volume

        [HideInInspector] public string settings; // the bake settings used, as JSON, so the AnyBake window reopens with them

        [System.NonSerialized] Texture2D[] applied; // the lightmaps this storage put in LightmapSettings
        static readonly List<AnyBakeStorage> live = new List<AnyBakeStorage>(); // storages with applied lightmaps; two may share them

        // Shows a lighting state kept from the AnyBake window (day, night, power off...), "" for the scene's own last bake. Lightmaps,
        // light probes, volumes and baked reflection probes change at once, and lights baked in other states only go dark. False when the scene has no such state.
        // shortcut: how much probes see each Shadowmask light stays as last baked (Unity keeps it to itself): use the same Mixed lights in all states.
        public static bool Show(string state) { return Show(state, SceneManager.GetActiveScene()); }
        public static bool Show(string state, Scene scene)
        {
            if (!scene.isLoaded) return false;
            AnyBakeStorage target = null;
            var all = new List<AnyBakeStorage>();
            foreach (var root in scene.GetRootGameObjects())
                foreach (var s in root.GetComponentsInChildren<AnyBakeStorage>(true))
                {
                    if (s.kind == Kind.Prefab) continue;
                    all.Add(s);
                    if ((s.kind == Kind.Scene ? "" : s.stateName) == (state ?? "")) target = s;
                }
            if (!target && !string.IsNullOrEmpty(state)) return false;
            bool wasOn = target && target.gameObject.activeSelf, changed = false;
            foreach (var s in all)
            {
                if (s == target || !s.gameObject.activeSelf) continue;
                foreach (var r in s.renderers) if (r) r.lightmapIndex = -1;
                foreach (var t in s.terrains) if (t) t.lightmapIndex = -1;
                s.gameObject.SetActive(false);
                changed = true;
            }
            if (!target) return false;
            if (wasOn && changed) target.Apply(); // both were on: the other one's objects were just let go
            target.gameObject.SetActive(true);
            // A light only other states have stays dark: marked as baked, it is not drawn in realtime.
            foreach (var s in all)
                foreach (var l in s.lights)
                    if (l && System.Array.IndexOf(target.lights, l) < 0) l.bakingOutput = new LightBakingOutput { isBaked = true, lightmapBakeType = LightmapBakeType.Baked, occlusionMaskChannel = -1, probeOcclusionLightIndex = -1 };
            if (target.probes && !target.probes.Apply()) Debug.LogWarning("AnyBake: the light probes of state '" + state + "' do not match the loaded ones and stay as they are.", target);
            return true;
        }

        void OnEnable() { Apply(); }
        void OnDisable() { Release(); }

        // Empties the slots holding this storage's lightmaps (other scenes' indices stay valid) and trims empty ones at the end.
        void Release()
        {
            if (applied == null) return;
#if UNITY_EDITOR
            // A build that strips this component (VRChat) disables it after the scene loaded: its lightmaps must stay for the build to save.
            if (UnityEditor.BuildPipeline.isBuildingPlayer) return;
#endif
            live.Remove(this);
            var all = new List<LightmapData>(LightmapSettings.lightmaps);
            for (int i = 0; i < all.Count; i++)
                if (all[i] != null && all[i].lightmapColor && System.Array.IndexOf(applied, all[i].lightmapColor) >= 0
                    && !live.Exists(o => o && System.Array.IndexOf(o.applied, all[i].lightmapColor) >= 0)) all[i] = new LightmapData();
            while (all.Count > 0 && Empty(all[all.Count - 1])) all.RemoveAt(all.Count - 1);
            LightmapSettings.lightmaps = all.ToArray();
            applied = null;
        }

        // Unity has two textures per lightmap: SH and RNM shaders read theirs from each renderer, under the names Bakery gave them. False: nothing to change.
        bool BindHarmonics(MaterialPropertyBlock block, int map)
        {
            int per = lightmaps.Length > 0 && harmonics != null ? harmonics.Length / lightmaps.Length : 0; // 3: SH, 2: RNM, which are also the numbers Bakery's shaders know them by
            if (per < 2 || map < 0 || map >= lightmaps.Length)
            {
                if (block.GetFloat("bakeryLightmapMode") == 0) return false;
                block.SetFloat("bakeryLightmapMode", 0); // left by another bake
                return true;
            }
            block.SetFloat("bakeryLightmapMode", per);
            for (int k = 0; k < 3; k++)
            {
                var t = per == 3 ? harmonics[map * 3 + k] : k == 0 ? lightmaps[map] : harmonics[map * 2 + k - 1];
                if (t) block.SetTexture("_RNM" + k, t);
            }
            return true;
        }

        static bool Empty(LightmapData d) { return d == null || (!d.lightmapColor && !d.lightmapDir && !d.shadowMask); }

        public void Apply()
        {
            Release();
            var all = new List<LightmapData>(LightmapSettings.lightmaps);
            bool dir = directions != null && directions.Length == lightmaps.Length && lightmaps.Length > 0;
            bool mask = shadowMasks != null && shadowMasks.Length == lightmaps.Length;
            var slot = new int[lightmaps.Length];
            for (int i = 0; i < lightmaps.Length; i++)
            {
                int s = all.FindIndex(d => d != null && d.lightmapColor == lightmaps[i]);
                if (s < 0) s = all.FindIndex(Empty);
                if (s < 0) { s = all.Count; all.Add(null); }
                all[s] = new LightmapData { lightmapColor = lightmaps[i], lightmapDir = dir ? directions[i] : null, shadowMask = mask ? shadowMasks[i] : null };
                slot[i] = s;
            }
            bool anyDir = false;
            foreach (var d in all) anyDir |= d != null && d.lightmapDir;
            LightmapSettings.lightmapsMode = anyDir ? LightmapsMode.CombinedDirectional : LightmapsMode.NonDirectional;
            LightmapSettings.lightmaps = all.ToArray();
            applied = (Texture2D[])lightmaps.Clone();
            live.Add(this);
            var block = new MaterialPropertyBlock();
            for (int i = 0; i < renderers.Length; i++)
            {
                if (!renderers[i]) continue;
                renderers[i].GetPropertyBlock(block);
                if (BindHarmonics(block, indices[i])) renderers[i].SetPropertyBlock(block);
                renderers[i].lightmapIndex = indices[i] >= 0 && indices[i] < slot.Length ? slot[indices[i]] : indices[i];
                renderers[i].lightmapScaleOffset = scaleOffsets[i];
            }
            for (int i = 0; i < terrains.Length; i++)
            {
                if (!terrains[i]) continue;
                terrains[i].GetSplatMaterialPropertyBlock(block);
                if (BindHarmonics(block, terrainIndices[i])) terrains[i].SetSplatMaterialPropertyBlock(block);
                terrains[i].lightmapIndex = terrainIndices[i] >= 0 && terrainIndices[i] < slot.Length ? slot[terrainIndices[i]] : terrainIndices[i];
                terrains[i].lightmapScaleOffset = terrainScaleOffsets[i];
            }
            for (int i = 0; i < lights.Length && i < lightOutputs.Length; i++)
                if (lights[i])
                    lights[i].bakingOutput = new LightBakingOutput
                    {
                        isBaked = true, lightmapBakeType = (LightmapBakeType)(int)lightOutputs[i].x, mixedLightingMode = (MixedLightingMode)(int)lightOutputs[i].y,
                        occlusionMaskChannel = (int)lightOutputs[i].z, probeOcclusionLightIndex = (int)lightOutputs[i].w
                    };
            for (int i = 0; i < reflectionProbes.Length && i < reflectionTextures.Length; i++)
                if (reflectionProbes[i] && reflectionTextures[i]) reflectionProbes[i].bakedTexture = reflectionTextures[i];
            for (int i = 0; i < volumes.Length && i * 3 + 2 < volumeTextures.Length; i++)
            {
                var v = volumes[i];
                if (!v || !volumeTextures[i * 3] || v.bakedTexture0 == volumeTextures[i * 3]) continue;
                v.bakedTexture0 = volumeTextures[i * 3]; v.bakedTexture1 = volumeTextures[i * 3 + 1]; v.bakedTexture2 = volumeTextures[i * 3 + 2];
                if (v.isActiveAndEnabled) v.Apply();
            }
        }
    }
}
