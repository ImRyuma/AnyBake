using System.Collections.Generic;
using UnityEngine;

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
        [HideInInspector] public string settings; // the bake settings used, as JSON, so the AnyBake window reopens with them

        [System.NonSerialized] Texture2D[] applied; // the lightmaps this storage put in LightmapSettings
        static readonly List<AnyBakeStorage> live = new List<AnyBakeStorage>(); // storages with applied lightmaps; two may share them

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
            for (int i = 0; i < renderers.Length; i++)
            {
                if (!renderers[i]) continue;
                renderers[i].lightmapIndex = indices[i] >= 0 && indices[i] < slot.Length ? slot[indices[i]] : indices[i];
                renderers[i].lightmapScaleOffset = scaleOffsets[i];
            }
            for (int i = 0; i < terrains.Length; i++)
            {
                if (!terrains[i]) continue;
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
        }
    }
}
