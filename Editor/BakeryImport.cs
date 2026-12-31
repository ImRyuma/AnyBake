using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace AnyBake
{
    // Scenes set up for Bakery (a paid lightmapper): its lights become Unity lights, its settings AnyBake's. Its components are read by name, so
    // AnyBake compiles without it. What each value means was measured on its bakes of one light at a time.
    public static class BakeryImport
    {
        static IEnumerable<MonoBehaviour> Find(string type) { return Baker.All<MonoBehaviour>().Where(c => c && c.GetType().Name == type); }
        static SerializedProperty Get(Object c, string field) { return new SerializedObject(c).FindProperty(field); }
        static float Number(Object c, string field, float missing = 0)
        {
            var p = Get(c, field);
            return p == null ? missing : p.propertyType == SerializedPropertyType.Float ? p.floatValue : p.propertyType == SerializedPropertyType.Boolean ? (p.boolValue ? 1 : 0) : p.intValue;
        }
        static T Asset<T>(Object c, string field) where T : Object { var p = Get(c, field); return p == null ? null : p.objectReferenceValue as T; }

        // Its Shadow Spread blurs more than a disc of that size: these discs give the same shadow edges (within 4% of the light).
        const float SunSpread = 1.4142f, LampSpread = 1.2f;

        static readonly string[] LightTypes = { "BakeryDirectLight", "BakeryPointLight", "BakeryLightMesh" };

        // Its lights that AnyBake cannot see yet: on, and not switched. A glowing mesh and the sky are read as they are (see Glow and Sky).
        static MonoBehaviour[] Waiting()
        {
            return LightTypes.SelectMany(Find).Where(c => c.isActiveAndEnabled && !(c.GetType().Name == "BakeryLightMesh" && c.GetComponent<MeshRenderer>())).ToArray();
        }
        // Lightmaps it left in the scene, which it would put back over AnyBake's when the scene loads.
        static MonoBehaviour[] Storages() { return Find("ftLightmapsStorage").Where(c => c.gameObject.activeSelf).ToArray(); }

        // Whether the open scenes are still set up for Bakery. s: the settings they are baked with.
        public static bool Needed(BakeSettings s)
        {
            return Waiting().Length > 0 || !s.bakeryScene && Find("BakerySkyLight").Concat(Find("BakeryLightMesh")).Any(c => c.isActiveAndEnabled);
        }

        public static string Describe()
        {
            int format = Format(), materials = Materials(format).Count;
            return string.Format("{0} light(s), {1} glowing mesh(es), {2} sky light(s), {3} volume(s){4}", Waiting().Length, Find("BakeryLightMesh").Count(c => c.isActiveAndEnabled && c.GetComponent<MeshRenderer>()),
                Find("BakerySkyLight").Count(c => c.isActiveAndEnabled), Find("BakeryVolume").Count(c => c.isActiveAndEnabled), materials > 0 ? ", " + materials + " material(s) to set to " + FormatName(format) : "");
        }

        // Which directional format the scene is to be baked in (see BakeSettings.Format): Bakery's own; MonoSH in VRChat worlds, where no script can bind the others.
        static int Format()
        {
            var storage = Find("ftLightmapsStorage").FirstOrDefault(c => c.gameObject.scene == EditorSceneManager.GetActiveScene());
            int format;
            if (storage)
            {
                // The scene's own mode; without one, that of its lightmap groups. Materials set to SH in a scene baked plain say nothing: one was enough to double a world's lightmaps.
                format = FormatOf((int)Number(storage, "renderSettingsRenderDirMode"));
                if (format == 0) format = Groups().Select(g => FormatOf((int)Number(g, "renderDirMode", 1000))).DefaultIfEmpty(0).Max();
            }
            else
            {
                var read = Baker.All<Renderer>().SelectMany(r => r.sharedMaterials).Where(m => m).Select(Reads).ToArray();
                format = read.Contains(3) ? 3 : read.Contains(4) ? 4 : 0;
            }
            return format > 2 && VRChat ? 2 : format;
        }
        static int FormatOf(int dir) { return dir == 2 ? 1 : dir == 3 ? 4 : dir == 4 ? 3 : dir == 6 ? 2 : 0; } // Bakery's 2: dominant direction, 3 RNM, 4 SH, 6 MonoSH
        static Object[] Groups() { return Find("BakeryLightmapGroupSelector").Select(c => Asset<Object>(c, "lmgroupAsset")).Where(g => g).Distinct().ToArray(); }
        static string FormatName(int format) { return format == 3 ? "SH" : format == 4 ? "RNM" : "MonoSH"; }
        internal static bool VRChat { get { return Find("VRCSceneDescriptor").Any(); } }

        // Materials of the scene that read SH or RNM lightmaps, when it is to be baked in another format.
        static List<Material> Materials(int format)
        {
            if (format < 2) return new List<Material>(); // they did not find their textures in Bakery either
            return Baker.All<Renderer>().SelectMany(r => r.sharedMaterials).Where(m => m && Reads(m) > 2 && Reads(m) != format).Distinct().ToList();
        }
        internal static int NotReading(IEnumerable<Renderer> renderers, int format) { return renderers.SelectMany(r => r.sharedMaterials).Where(m => m && Reads(m) != format).Distinct().Count(); }

        // The format a material is set to read: 2 MonoSH, 3 SH, 4 RNM, 0 none of them.
        static int Reads(Material m)
        {
            var keys = m.shaderKeywords;
            if (keys.Any(k => ModeKeyword(k, "SH"))) return 3;
            if (keys.Any(k => ModeKeyword(k, "RNM"))) return 4;
            if (keys.Any(k => k.EndsWith("BAKERY_MONOSH"))) return 2;
            float mode = ModeProperty(m) != null ? m.GetFloat(ModeProperty(m)) : 0;
            return mode == 1 ? 3 : mode == 2 ? 4 : mode == 3 ? 2 : 0;
        }
        // AnyBake's own shaders read every format: the bake tells their materials which one. A plain lightmap needs nothing: whatever they are set to, they show it.
        internal static void TellFormat(IEnumerable<Renderer> renderers, int format)
        {
            if (format == 0) return;
            int mode = format == 3 ? 1 : format == 4 ? 2 : format == 2 ? 3 : 0, changed = 0, kept = 0;
            foreach (var m in renderers.SelectMany(r => r.sharedMaterials).Where(m => m && Baker.OwnShader(m.shader) && m.GetFloat("_BakeryMode") != mode).Distinct().ToArray())
            {
                if (m.GetFloat("_BakeryMode") != 0) changed++;
                m.SetFloat("_BakeryMode", mode);
                LitShaderGUI.SetKeywords(m);
                EditorUtility.SetDirty(m);
                AssetDatabase.SaveAssetIfDirty(m); // a bake from the command line saves nothing else
                if (AssetDatabase.GetAssetPath(m).StartsWith("Packages/")) kept++;
            }
            if (changed > 0) Debug.LogWarning("AnyBake: " + changed + " material(s) were set to another lightmap format and now read this bake's. Other scenes and lighting states baked in the old one look wrong with them: bake those again in the same format.");
            if (kept > 0) Debug.LogWarning("AnyBake: " + kept + " material(s) lie in a package, which may not keep the lightmap format this bake set on them: copy them into Assets.");
        }
        static bool ModeKeyword(string k, string mode) { return k == "BAKERY_" + mode || k == "_BAKERY_" + mode; }
        // Mochie and Poiyomi, Filamented, z3y: 0 none, 1 SH, 2 RNM, 3 MonoSH.
        static string ModeProperty(Material m) { return new[] { "_BakeryMode", "_Bakery", "Bakery" }.FirstOrDefault(m.HasProperty); }

        // Turns the scene into one that AnyBake bakes to the same light, and returns the settings Bakery had. What has no equivalent goes to `notes`.
        // Bakery's own components stay, switched off, and what changes is written down for GoBack.
        public static BakeSettings Switch(BakeSettings s, List<string> notes)
        {
            s = JsonUtility.FromJson<BakeSettings>(JsonUtility.ToJson(s));
            var scene = EditorSceneManager.GetActiveScene();
            int undo = Undo.GetCurrentGroup();
            var storage = Find("ftLightmapsStorage").FirstOrDefault(c => c.gameObject.scene == scene);
            int renderMode = 0, format = Format();
            if (storage)
            {
                renderMode = (int)Number(storage, "renderSettingsUserRenderMode");
                s.texelsPerUnit = Mathf.Clamp(Number(storage, "renderSettingsTexelsPerUnit", 20), 0.5f, 128);
                s.bounces = Mathf.Clamp((int)Number(storage, "renderSettingsBounces", 5), 0, 8);
                int n = (int)Number(storage, "renderSettingsGISamples", 16);
                s.samples = Mathf.Clamp(n * n, 64, 1024) / 4 * 4; // Bakery's number is the side of a square of rays; the noisy parts get more samples only with a multiple of 4
                s.atlasSize = Mathf.ClosestPowerOfTwo(Mathf.Clamp((int)Number(storage, "renderSettingsMaxAutoResolution", 4096), 256, 4096));
                int dir = (int)Number(storage, "renderSettingsRenderDirMode"); // 2 dominant direction, 3 RNM, 4 SH, 6 MonoSH
                s.splitByScene = Number(storage, "renderSettingsSplitByScene") > 0;
                s.denoise = Number(storage, "renderSettingsDenoise", 1) > 0; s.fixSeams = Number(storage, "renderSettingsFixSeams", 1) > 0;
                s.indirectIntensity = Number(storage, "renderSettingsHackIndirectBoost", 1);
                s.ambientOcclusion = Number(storage, "renderSettingsHackAOIntensity") > 0;
                if (s.ambientOcclusion) { s.aoMaxDistance = Number(storage, "renderSettingsHackAORadius", 1); notes.Add("Ambient occlusion is on, but its strength is not Bakery's: check Indirect Contribution."); }
                s.emissionIntensity = Number(storage, "renderSettingsHackEmissiveBoost", 1);
                if (dir == 1) notes.Add("Bakery's Baked Normal Maps has no equivalent: Directional shows normal maps instead.");
            }
            if (storage || format > 0) s.Format = format;
            s.bakeryScene = true;
            if (renderMode == 4) notes.Add("Bakery's Ambient Occlusion Only mode has no equivalent: AnyBake bakes the light.");
            KeepLighting(scene);

            if (Baker.Hdrp) notes.Add("HDRP gives lights other units: check their brightness.");
            int masked = 0, clouds = 0, cookies = 0;
            foreach (var c in Waiting())
            {
                string type = c.GetType().Name;
                var l = c.GetComponent<Light>();
                bool added = !l;
                if (added) l = Undo.AddComponent<Light>(c.gameObject);
                var record = Record(c.gameObject.scene); ArrayUtility.Add(ref record.lights, Was(l, added)); ArrayUtility.Add(ref record.off, c);
                Undo.RecordObject(l, "Switch from Bakery");
                Undo.RecordObject(c, "Switch from Bakery");
                float spread = Number(c, "shadowSpread"), intensity = Number(c, "intensity", 1);
                Color color = Get(c, "color") != null ? Get(c, "color").colorValue : Color.white;
                l.enabled = true;
                l.useColorTemperature = false;
                l.color = color; l.intensity = intensity; l.bounceIntensity = Number(c, "indirectIntensity", 1);
                if (!GraphicsSettings.lightsUseLinearIntensity)
                {
                    // Bakery multiplies the linear color, Unity then the gamma one: the same light, in Unity's numbers.
                    Color light = color.linear * intensity;
                    float most = Mathf.LinearToGammaSpace(light.maxColorComponent);
                    if (most > 0) l.color = new Color(Mathf.LinearToGammaSpace(light.r) / most, Mathf.LinearToGammaSpace(light.g) / most, Mathf.LinearToGammaSpace(light.b) / most);
                    l.intensity = most; l.bounceIntensity = Mathf.LinearToGammaSpace(l.bounceIntensity);
                }
                // Mode Indirect leaves the direct light to the game, Shadowmask only for lights that ask for it.
                bool mixed = Number(c, "bakeToIndirect") == 0 && renderMode == 1 || renderMode == 2 && Number(c, "shadowmask") > 0 || renderMode == 3;
                l.lightmapBakeType = mixed ? LightmapBakeType.Mixed : LightmapBakeType.Baked;
                l.shadows = Number(c, "samples", 1) == 0 && type != "BakeryLightMesh" ? LightShadows.None : LightShadows.Soft;
                if (type == "BakeryDirectLight")
                {
                    l.type = LightType.Directional; l.shadowAngle = Mathf.Min(spread * SunSpread * Mathf.Rad2Deg, 90);
                    if (Asset<Texture>(c, "cloudShadow")) clouds++;
                }
                else if (type == "BakeryPointLight")
                {
                    int shape = (int)Number(c, "projMode"); // 0 point, 1 cookie, 2 cubemap, 3 IES, 4 cone
                    l.type = shape == 1 || shape == 4 ? LightType.Spot : LightType.Point;
                    l.range = Number(c, "cutoff", 10); l.shadowRadius = spread * LampSpread;
                    l.cookie = shape == 1 ? Asset<Texture>(c, "cookie") : shape == 2 ? Asset<Texture>(c, "cubemap") : null;
                    if (l.type == LightType.Spot) { l.spotAngle = Number(c, "angle", 30); l.innerSpotAngle = l.spotAngle * (shape == 1 ? 0.66f : Number(c, "innerAngle") / 100); }
                    if (shape == 3)
                    {
                        var file = Asset<Object>(c, "iesFile");
                        try { l.cookie = file ? IesCookie.Make(AssetDatabase.GetAssetPath(file), Number(c, "directionMode") > 0, scene.path == "" ? "Assets" : System.IO.Path.GetDirectoryName(scene.path).Replace('\\', '/')) : null; }
                        catch (InvalidOperationException e) { notes.Add(c.name + " shines evenly now. " + e.Message); }
                    }
                    if (l.cookie) cookies++;
                }
                else // on an area light: only its color, brightness and reach are Bakery's
                {
                    if (l.type != LightType.Rectangle && l.type != LightType.Disc) l.type = LightType.Rectangle;
                    l.range = Number(c, "cutoff", 100);
                }
                if (Number(c, "bitmask", 1) != 1) masked++;
                c.enabled = false;
                EditorUtility.SetDirty(l);
                PrefabUtility.RecordPrefabInstancePropertyModifications(l); PrefabUtility.RecordPrefabInstancePropertyModifications(c);
            }
            var volumes = Find("BakeryVolume").Where(c => c.isActiveAndEnabled && Number(c, "enableBaking", 1) > 0).ToArray(); // the others keep the light they have
            KeepMaterials(scene, Materials(format), volumes);
            foreach (var v in volumes)
            {
                var go = new GameObject("AnyBake " + v.name);
                EditorSceneManager.MoveGameObjectToScene(go, v.gameObject.scene);
                Undo.RegisterCreatedObjectUndo(go, "Switch from Bakery");
                var b = Get(v, "bounds").boundsValue;
                go.transform.position = b.center;
                var own = go.AddComponent<AnyBakeVolume>();
                own.size = b.size; own.voxelsPerUnit = Mathf.Clamp(Voxels(v, b.size), 0.05f, 8); own.isGlobal = Number(v, "isGlobal") > 0;
                own.rotateAroundY = Number(v, "rotateAroundY") > 0; go.transform.eulerAngles = new Vector3(0, v.transform.eulerAngles.y, 0);
                own.bakedTexture0 = Asset<Texture3D>(v, "bakedTexture0"); own.bakedTexture1 = Asset<Texture3D>(v, "bakedTexture1"); own.bakedTexture2 = Asset<Texture3D>(v, "bakedTexture2"); // until the bake, which finds the materials that hold them
                if (Asset<Texture3D>(v, "bakedMask")) notes.Add("Volume " + v.name + ": AnyBake Volumes have no shadowmask.");
                var record = Record(v.gameObject.scene); ArrayUtility.Add(ref record.made, go); ArrayUtility.Add(ref record.off, v);
                if (Number(v, "supportRotationAfterBake") > 0) notes.Add("Volume " + v.name + ": AnyBake Volumes do not turn after the bake.");
                Undo.RecordObject(v, "Switch from Bakery"); v.enabled = false;
                PrefabUtility.RecordPrefabInstancePropertyModifications(v);
            }
            foreach (var old in Storages())
            {
                Undo.RecordObject(old.gameObject, "Switch from Bakery");
                var record = Record(old.gameObject.scene); ArrayUtility.Add(ref record.storages, old.gameObject); ArrayUtility.Add(ref record.storageNames, old.name);
                old.gameObject.SetActive(false); // it would put Bakery's lightmaps back when the scene loads
                if (!old.name.EndsWith(" (off)")) old.name += " (off)"; // Bakery finds it by name
                PrefabUtility.RecordPrefabInstancePropertyModifications(old.gameObject);
            }
            // What it left on the renderers: its SH and RNM textures, and the mode that makes its shaders read them.
            var block = new MaterialPropertyBlock();
            foreach (var r in Baker.All<Renderer>())
            {
                if (!r.HasPropertyBlock()) continue;
                r.GetPropertyBlock(block);
                if (block.GetFloat("bakeryLightmapMode") > 0) r.SetPropertyBlock(null);
            }
            string name = FormatName(format).ToUpperInvariant();
            foreach (var m in Materials(format))
            {
                Undo.RecordObject(m, "Switch from Bakery");
                foreach (var k in m.shaderKeywords)
                    if (ModeKeyword(k, "SH") || ModeKeyword(k, "RNM")) { m.DisableKeyword(k); m.EnableKeyword((k.StartsWith("_") ? "_BAKERY_" : "BAKERY_") + name); }
                string mode = ModeProperty(m);
                if (mode != null) m.SetFloat(mode, format == 3 ? 1 : format == 4 ? 2 : 3);
                foreach (var toggle in new[] { "_BAKERY_SH", "_BAKERY_RNM" }) if (m.HasProperty(toggle)) m.SetFloat(toggle, 0);
                if (m.HasProperty("_BAKERY_" + name)) m.SetFloat("_BAKERY_" + name, 1);
                EditorUtility.SetDirty(m);
            }

            if (masked > 0) notes.Add(masked + " light(s) use Bakery's Bitmask: AnyBake lets every light reach every object.");
            if (clouds > 0) notes.Add(clouds + " sun(s) lose their cloud shadow texture.");
            if (cookies > 0 && !EditorSettings.enableCookiesInLightmapper) notes.Add(cookies + " light(s) have a cookie, and this project bakes none: turn on Project Settings > Editor > Enable baked cookies support.");
            if (Find("BakerySkyLight").Count(c => c.isActiveAndEnabled) > 1) notes.Add("Only one Sky Light is used.");
            int near = Find("BakeryLightMesh").Count(c => c.isActiveAndEnabled && c.GetComponent<MeshRenderer>() && Number(c, "cutoff", 100) < 100);
            if (near > 0) notes.Add(near + " glowing mesh(es) stop at Bakery's Cutoff: AnyBake lets their light go on, fading.");
            HashSet<Object> bigger = new HashSet<Object>(), unpacked = new HashSet<Object>();
            foreach (var c in Find("BakeryLightmapGroupSelector").ToArray())
            {
                var reference = Get(c, "lmgroupAsset"); var asset = reference == null ? null : reference.objectReferenceValue;
                if (!asset || c.GetComponent<AnyBakeLightmapGroup>()) continue;
                int side = Mathf.ClosestPowerOfTwo(Mathf.Clamp((int)Number(asset, "resolution", 512), 64, 4096));
                if (side > s.atlasSize) bigger.Add(asset);
                if ((int)Number(asset, "mode", 1) != 1) unpacked.Add(asset);
                var g = Undo.AddComponent<AnyBakeLightmapGroup>(c.gameObject);
                g.group = asset.name; g.lightmapSize = (AnyBakeLightmapGroup.Size)side; g.mostLightmaps = 1; // a group of Bakery's is one lightmap
                var record = Record(c.gameObject.scene); ArrayUtility.Add(ref record.made, g);
            }
            if (bigger.Count > 0) notes.Add(bigger.Count + " Lightmap Group(s) ask for more than Lightmap Size (" + s.atlasSize + "px), which is the most they get: raise it to keep their detail.");
            if (unpacked.Count > 0) notes.Add(unpacked.Count + " Lightmap Group(s) use Original UV or Vertex: AnyBake packs their objects into one lightmap instead.");
            int apart = Groups().Count(g => Number(g, "renderMode", 1000) != 1000 || Number(g, "computeSSS") > 0);
            if (apart > 0) notes.Add(apart + " Lightmap Group(s) have a render mode of their own or subsurface light: AnyBake bakes them as the rest of the scene.");
            if (Find("BakerySector").Any(c => c.isActiveAndEnabled)) notes.Add("Bakery's Sectors have no equivalent: AnyBake bakes the whole scene, or Selected Only.");
            int dimmed = Find("BakerySkyLight").Concat(Find("BakeryLightMesh").Where(c => c.GetComponent<MeshRenderer>())).Count(c => c.isActiveAndEnabled && Number(c, "indirectIntensity", 1) != 1);
            if (dimmed > 0) notes.Add(dimmed + " sky light(s) or glowing mesh(es) have an Indirect Intensity of their own: their light bounces at full strength.");
            if (storage && Number(storage, "renderSettingsGIBackFaceWeight") > 0) notes.Add("Bakery's Backface GI has no equivalent: no light goes through leaves.");
            int plain = Baker.All<Light>().Count(l => l.isActiveAndEnabled && Baker.ModeOf(l) != LightmapBakeType.Realtime && !LightTypes.Any(t => l.GetComponent(t)));
            if (plain > 0) notes.Add(plain + " Baked or Mixed light(s) have no Bakery component: Bakery left them out, AnyBake bakes them. Set those you do not want to Realtime.");
            // Kept in the scene until the bake: closed before, it would come back with other settings and Unity's sky.
            KeepSettings(scene, JsonUtility.ToJson(s));
            Undo.CollapseUndoOperations(undo);
            foreach (var sc in Baker.OpenScenes()) EditorSceneManager.MarkSceneDirty(sc);
            return s;
        }

        internal static void KeepSettings(UnityEngine.SceneManagement.Scene scene, string settings)
        {
            var keep = Baker.Stores().FirstOrDefault(x => x.gameObject.scene == scene);
            if (!keep) keep = Made("AnyBake Storage", scene).AddComponent<AnyBakeStorage>();
            Undo.RecordObject(keep, "Switch from Bakery");
            keep.settings = settings;
        }

        static GameObject Made(string name, UnityEngine.SceneManagement.Scene scene)
        {
            var go = new GameObject(name);
            EditorSceneManager.MoveGameObjectToScene(go, scene);
            Undo.RegisterCreatedObjectUndo(go, "Switch from Bakery");
            return go;
        }

        static float Voxels(Object v, Vector3 size)
        {
            if (Number(v, "adaptiveRes", 1) > 0) return Number(v, "voxelsPerUnit", 0.5f);
            return Mathf.Max(Number(v, "resolutionX", 16) / Mathf.Max(size.x, 0.01f), Number(v, "resolutionY", 16) / Mathf.Max(size.y, 0.01f), Number(v, "resolutionZ", 16) / Mathf.Max(size.z, 0.01f));
        }

        // ---- Going back ----

        static T[] InScene<T>(UnityEngine.SceneManagement.Scene scene) where T : Component { return scene.isLoaded ? scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<T>(true)).ToArray() : new T[0]; }

        static AnyBakeSwitchRecord Record(UnityEngine.SceneManagement.Scene scene)
        {
            var r = InScene<AnyBakeSwitchRecord>(scene).FirstOrDefault();
            if (!r) { var go = Made("AnyBake Switch Record (editor only)", scene); go.tag = "EditorOnly"; r = go.AddComponent<AnyBakeSwitchRecord>(); }
            Undo.RecordObject(r, "Switch from Bakery");
            EditorUtility.SetDirty(r);
            return r;
        }

        static AnyBakeSwitchRecord.LightWas Was(Light l, bool added)
        {
            return new AnyBakeSwitchRecord.LightWas { light = l, added = added, enabled = l.enabled, useColorTemperature = l.useColorTemperature, color = l.color, intensity = l.intensity, bounceIntensity = l.bounceIntensity, range = l.range,
                spotAngle = l.spotAngle, innerSpotAngle = l.innerSpotAngle, shadowRadius = l.shadowRadius, shadowAngle = l.shadowAngle, type = l.type, shadows = l.shadows, bakeType = (int)l.lightmapBakeType, cookie = l.cookie };
        }

        // Unity keeps light probes in its lighting data, where AnyBake's bakes write theirs.
        // shortcut: that of the active scene only, upgrade if scenes baked together by Bakery come back without their probes.
        static void KeepLighting(UnityEngine.SceneManagement.Scene scene)
        {
            var r = Record(scene);
            if (r.lighting) return; // a second switch, of lights added since
            foreach (var p in InScene<ReflectionProbe>(scene)) if (p.bakedTexture) { ArrayUtility.Add(ref r.probes, p); ArrayUtility.Add(ref r.probeTextures, p.bakedTexture); }
            string path = AssetDatabase.GetAssetPath(Lightmapping.lightingDataAsset);
            if (string.IsNullOrEmpty(path)) return;
            string copy = AssetDatabase.GenerateUniqueAssetPath(Base(scene) + " (Bakery lighting).asset");
            if (AssetDatabase.CopyAsset(path, copy)) { r.lighting = AssetDatabase.LoadMainAssetAtPath(copy); r.lightingPath = path; }
        }
        static string Base(UnityEngine.SceneManagement.Scene scene) { return scene.path.Substring(0, scene.path.Length - ".unity".Length); }

        static readonly string[] Modes = { "_BakeryMode", "_Bakery", "Bakery", "_BAKERY_SH", "_BAKERY_RNM", "_BAKERY_MONOSH", "_BAKERY_VOLUME", "_BAKERY_VOLROTATIONY" };
        static void KeepMaterials(UnityEngine.SceneManagement.Scene scene, List<Material> format, MonoBehaviour[] volumes)
        {
            var light = new HashSet<Texture>(volumes.Select(v => (Texture)Asset<Texture3D>(v, "bakedTexture0")).Where(t => t));
            var r = Record(scene);
            foreach (var m in Baker.All<Renderer>().SelectMany(x => x.sharedMaterials).Where(m => m).Distinct())
            {
                bool bound = m.HasProperty("_Volume0") && m.GetTexture("_Volume0") && light.Contains(m.GetTexture("_Volume0"));
                if (!bound && !format.Contains(m) || r.materials.Any(x => x.material == m)) continue;
                var names = Modes.Where(m.HasProperty).ToArray();
                var was = new AnyBakeSwitchRecord.MaterialWas { material = m, keywords = m.shaderKeywords, names = names, values = names.Select(n => m.GetFloat(n)).ToArray() };
                if (bound)
                {
                    was.volume0 = m.GetTexture("_Volume0"); was.volume1 = m.GetTexture("_Volume1"); was.volume2 = m.GetTexture("_Volume2");
                    was.volumeMin = m.GetVector("_VolumeMin"); was.volumeInvSize = m.GetVector("_VolumeInvSize"); if (m.HasProperty("_VolumeRY")) was.volumeTurn = m.GetVector("_VolumeRY");
                }
                ArrayUtility.Add(ref r.materials, was);
            }
        }

        static Type StorageType { get { return AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("ftLightmapsStorage")).FirstOrDefault(t => t != null); } }

        // Whether an open scene was switched from Bakery, and Bakery is still in the project. Scenes switched before AnyBake wrote its changes down count too.
        public static bool CanGoBack(BakeSettings s)
        {
            return StorageType != null && Baker.OpenScenes().Any(x => InScene<AnyBakeSwitchRecord>(x).Length > 0 || s.bakeryScene && Off(x).Any());
        }
        static IEnumerable<MonoBehaviour> Off(UnityEngine.SceneManagement.Scene scene) { return InScene<MonoBehaviour>(scene).Where(c => c && !c.enabled && (LightTypes.Contains(c.GetType().Name) || c.GetType().Name == "BakeryVolume")); }

        // Puts back what Switch changed, and Bakery's own lightmaps and light probes. AnyBake's bake leaves the scene (see Baker.Clear). What could not be put back goes to `notes`.
        public static void GoBack(List<string> notes)
        {
            var active = EditorSceneManager.GetActiveScene();
            foreach (var scene in Baker.OpenScenes())
            {
                if (!scene.isLoaded) continue;
                var record = InScene<AnyBakeSwitchRecord>(scene).FirstOrDefault();
                bool switched = Baker.SettingsOf(scene).bakeryScene;
                if (!record && !switched && !Off(scene).Any()) continue;
                EditorSceneManager.SetActiveScene(scene);
                Baker.Clear();
                foreach (var store in Baker.Stores()) if (store.gameObject.scene == scene) Object.DestroyImmediate(store.gameObject); // the settings Clear keeps
                if (record) PutBack(record, notes); else Guess(scene, notes);
                EditorSceneManager.MarkSceneDirty(scene);
            }
            EditorSceneManager.SetActiveScene(active);
            // Its storage shows its lightmaps when the scene loads: ask for it now.
            var refresh = StorageType == null ? null : StorageType.Assembly.GetType("ftLightmaps").GetMethod("RefreshScene", new[] { typeof(UnityEngine.SceneManagement.Scene), StorageType, typeof(bool), typeof(bool) });
            foreach (var c in Storages())
                if (refresh != null) refresh.Invoke(null, new object[] { c.gameObject.scene, c, false, false });
                else { notes.Add("Save the scene and open it again to see Bakery's lightmaps."); break; }
        }

        static void PutBack(AnyBakeSwitchRecord r, List<string> notes)
        {
            foreach (var w in r.lights)
            {
                var l = w.light;
                if (!l) continue;
                if (w.added)
                {
                    // What needs a Light came with it (URP's and HDRP's light data), and would keep it from going.
                    foreach (var c in l.GetComponents<Component>().Where(c => c && c.GetType().GetCustomAttributes(typeof(RequireComponent), true).Cast<RequireComponent>().Any(q => q.m_Type0 == typeof(Light) || q.m_Type1 == typeof(Light) || q.m_Type2 == typeof(Light))).ToArray())
                        Object.DestroyImmediate(c);
                    Object.DestroyImmediate(l);
                    continue;
                }
                l.type = w.type; l.enabled = w.enabled; l.useColorTemperature = w.useColorTemperature; l.color = w.color; l.intensity = w.intensity; l.bounceIntensity = w.bounceIntensity; l.range = w.range; l.spotAngle = w.spotAngle;
                l.innerSpotAngle = w.innerSpotAngle; l.shadowRadius = w.shadowRadius; l.shadowAngle = w.shadowAngle; l.shadows = w.shadows; l.lightmapBakeType = (LightmapBakeType)w.bakeType; l.cookie = w.cookie;
                EditorUtility.SetDirty(l); PrefabUtility.RecordPrefabInstancePropertyModifications(l);
            }
            foreach (var o in r.made) if (o) Object.DestroyImmediate(o);
            foreach (var c in r.off) if (c) On(c);
            for (int i = 0; i < r.storages.Length; i++) if (r.storages[i]) Show(r.storages[i], r.storageNames[i]);
            foreach (var w in r.materials)
            {
                var m = w.material;
                if (!m) continue;
                Undo.RecordObject(m, "Go Back to Bakery");
                if (w.names.Length > 0 && !m.HasProperty(w.names[0])) { notes.Add("Material " + m.name + " has another shader now, and stays as it is."); continue; }
                foreach (var k in m.shaderKeywords.Where(k => k.Contains("BAKERY_"))) m.DisableKeyword(k);
                foreach (var k in w.keywords.Where(k => k.Contains("BAKERY_"))) m.EnableKeyword(k);
                for (int i = 0; i < w.names.Length; i++) m.SetFloat(w.names[i], w.values[i]);
                if (w.volume0)
                {
                    m.SetTexture("_Volume0", w.volume0); m.SetTexture("_Volume1", w.volume1); m.SetTexture("_Volume2", w.volume2); m.SetVector("_VolumeMin", w.volumeMin); m.SetVector("_VolumeInvSize", w.volumeInvSize);
                    if (m.HasProperty("_VolumeRY")) m.SetVector("_VolumeRY", w.volumeTurn);
                }
                EditorUtility.SetDirty(m);
            }
            if (r.lighting)
            {
                Lightmapping.lightingDataAsset = (LightingDataAsset)r.lighting;
                SessionState.SetBool(Baker.UnityBakedKey, true); // writing into its probe set closes the editor until the next start, see EnsureProbeSet: AnyBake places another if it bakes again
                // Back to its own place, over the one AnyBake wrote in. Lighting data kept elsewhere may be another scene's: the copy serves then.
                if (r.lightingPath == Base(r.gameObject.scene) + "/LightingData.asset")
                {
                    AssetDatabase.DeleteAsset(r.lightingPath);
                    string error = AssetDatabase.MoveAsset(AssetDatabase.GetAssetPath(r.lighting), r.lightingPath);
                    if (error.Length > 0) Debug.LogWarning("AnyBake: " + error);
                }
            }
            int lost = 0;
            for (int i = 0; i < r.probes.Length; i++) if (r.probes[i]) { if (r.probeTextures[i]) r.probes[i].bakedTexture = r.probeTextures[i]; else lost++; }
            if (lost > 0) notes.Add(lost + " reflection probe(s) lost their picture: press Render Reflection Probes in Bakery.");
            Object.DestroyImmediate(r.gameObject);
        }

        // A scene switched before there was a record.
        static void Guess(UnityEngine.SceneManagement.Scene scene, List<string> notes)
        {
            foreach (var c in Off(scene).ToArray())
            {
                On(c);
                if (c.GetType().Name != "BakeryVolume") continue;
                foreach (var v in InScene<AnyBakeVolume>(scene).Where(v => v.name == "AnyBake " + c.name).ToArray()) Object.DestroyImmediate(v.gameObject);
            }
            foreach (var c in Find("BakeryLightmapGroupSelector").Where(c => c.gameObject.scene == scene)) Object.DestroyImmediate(c.GetComponent<AnyBakeLightmapGroup>());
            foreach (var c in InScene<MonoBehaviour>(scene).Where(c => c && c.GetType().Name == "ftLightmapsStorage" && c.name.EndsWith(" (off)")).ToArray()) Show(c.gameObject, c.name.Substring(0, c.name.Length - " (off)".Length));
            notes.Add(scene.name + " was switched by an older AnyBake, which did not write down what it changed. Bakery's components are on again, also any that were off before. Its Unity lights keep the values AnyBake gave them, and light probes and materials stay as they are: bake again with Bakery, or open the copy named '(Bakery)'.");
        }

        static void On(Behaviour c) { c.enabled = true; EditorUtility.SetDirty(c); PrefabUtility.RecordPrefabInstancePropertyModifications(c); }
        static void Show(GameObject go, string name) { go.name = name; go.SetActive(true); EditorUtility.SetDirty(go); PrefabUtility.RecordPrefabInstancePropertyModifications(go); }

        // How a light switched from Bakery fades with distance, for the path tracer (Light.flags.w): 2 its default, 3 + minimum radius squared its
        // Physical Falloff, 0 not one of its lights. Area lights: 2.
        internal static Func<Light, float> Falloff = ReadFalloff; // the self-test, which has no Bakery, puts its own here
        static float ReadFalloff(Light l)
        {
            if (l.type == LightType.Rectangle || l.type == LightType.Disc) { var area = l.GetComponent("BakeryLightMesh") as MonoBehaviour; return area && !area.enabled ? 2 : 0; }
            var c = l.type == LightType.Point || l.type == LightType.Spot ? l.GetComponent("BakeryPointLight") as MonoBehaviour : null;
            if (!c || c.enabled) return 0;
            float r = Number(c, "falloffMinRadius", 1);
            return Number(c, "realisticFalloff") > 0 ? 3 + r * r : 2;
        }

        // The glow Bakery gives a mesh with its Light Mesh component, whatever its material shows. False without one.
        internal static bool Glow(Renderer r, out Color color, out Texture map)
        {
            color = Color.black; map = null;
            var c = r.GetComponent("BakeryLightMesh") as MonoBehaviour;
            if (!c || !c.enabled) return false;
            color = Get(c, "color").colorValue.linear * Number(c, "intensity", 1);
            map = Asset<Texture>(c, "texture");
            return true;
        }

        // The picture that colors light going through a mesh with Bakery's Light Filter, null without one.
        internal static Func<Renderer, Texture> Filter = ReadFilter; // the self-test puts its own here
        static Texture ReadFilter(Renderer r) { var c = r.GetComponent("BakeryLightFilter") as MonoBehaviour; return c && c.enabled ? Asset<Texture>(c, "texture") : null; }

        // Bakery's sky: black without a Sky Light. cube: null for one color.
        internal static Color Sky(out Cubemap cube, out Quaternion turn, out bool upperHalf)
        {
            var c = Find("BakerySkyLight").FirstOrDefault(x => x.isActiveAndEnabled);
            cube = c ? Asset<Cubemap>(c, "cubemap") : null;
            turn = !c ? Quaternion.identity : Number(c, "correctRotation") > 0 ? Quaternion.Inverse(c.transform.rotation) : c.transform.rotation;
            upperHalf = c && Number(c, "hemispherical") > 0;
            return c ? Get(c, "color").colorValue.linear * Number(c, "intensity", 1) : Color.black;
        }
    }
}
