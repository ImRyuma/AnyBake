using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

namespace AnyBake
{
    public class BakeWindow : EditorWindow
    {
        public enum Mode { Simple, Advanced, Expert }

        public BakeSettings settings = new BakeSettings();
        public bool checkDetails;
        public Mode mode;

        static readonly int[] Sizes = { 256, 512, 1024, 2048, 4096 };
        static readonly string[] SizeNames = { "256", "512", "1024", "2048", "4096" };
        static readonly int[] TexSizes = { 64, 128, 256, 512, 1024 };
        static readonly string[] TexSizeNames = { "64", "128", "256", "512", "1024" };
        // Quality presets: samples and bounces. Any other pair shows as Custom.
        static readonly string[] Qualities = { "Preview", "Standard", "High", "Custom" };
        static readonly int[] PresetSamples = { 64, 256, 1024 }, PresetBounces = { 2, 3, 4 };
        // Detail presets: texels per unit. Any other value shows as Custom.
        static readonly string[] Details = { "Low", "Medium", "High", "Very High", "Custom" };
        static readonly float[] PresetTexels = { 5, 10, 20, 40 };
        static readonly int[] PresetSizes = { 1024, 1024, 2048, 4096 };
        static readonly string[] CompressionNames = { "None", "Low Quality", "Normal Quality", "High Quality" };
        static readonly string[] DirectionalNames = { "None", "Dominant Direction", "MonoSH", "SH", "RNM" };
        static readonly LightmapCompression[] Compressions = { LightmapCompression.None, LightmapCompression.LowQuality, LightmapCompression.NormalQuality, LightmapCompression.HighQuality };

        static GUIStyle titleStyle, sub, bakeButton;
        Vector2 scroll;

        [MenuItem("Tools/AnyBake")]
        static void Open() { GetWindow<BakeWindow>("AnyBake").minSize = new Vector2(340, 260); }

        // System check: a prompt before the first run, then one status line with a Re-run button and the details on demand.
        void CheckGUI()
        {
            if (!SystemCheck.Done)
            {
                EditorGUILayout.HelpBox("AnyBake checks this computer once before the first bake: GPU, memory, and a tiny test bake. It takes a few seconds.", MessageType.Info);
                if (GUILayout.Button("Check This Computer")) { SystemCheck.Run(true); GUIUtility.ExitGUI(); }
                return;
            }
            var all = SystemCheck.Items;
            bool fail = !SystemCheck.Passed, warn = all.Exists(i => i.level == SystemCheck.Level.Warn);
            string icon = fail ? "console.erroricon.sml" : warn ? "console.warnicon.sml" : "TestPassed";
            using (new EditorGUILayout.HorizontalScope())
            {
                checkDetails = EditorGUILayout.Foldout(checkDetails || fail, new GUIContent(fail ? " System check failed" : warn ? " System check passed, with warnings" : " System check passed", EditorGUIUtility.IconContent(icon).image), true);
                if (GUILayout.Button(new GUIContent("Re-run", "Checks this computer again, for example after a driver update."), EditorStyles.miniButton, GUILayout.Width(60))) { SystemCheck.Run(true); GUIUtility.ExitGUI(); }
            }
            if (!checkDetails && !fail) return;
            EditorGUI.indentLevel++;
            EditorGUIUtility.SetIconSize(new Vector2(14, 14)); // the editor's icons come in different sizes
            foreach (var i in all)
            {
                string itemIcon = i.level == SystemCheck.Level.Fail ? "console.erroricon.sml" : i.level == SystemCheck.Level.Warn ? "console.warnicon.sml" : i.level == SystemCheck.Level.Ok ? "TestPassed" : "console.infoicon.sml";
                EditorGUILayout.LabelField(new GUIContent(" " + i.text, EditorGUIUtility.IconContent(itemIcon).image), sub);
            }
            EditorGUIUtility.SetIconSize(Vector2.zero);
            if (GUILayout.Button(new GUIContent("Copy Report", "Copies this, with the Unity and AnyBake versions, to paste in a bug report. It holds no name, path or project."), EditorStyles.miniButton, GUILayout.Width(100))) EditorGUIUtility.systemCopyBuffer = SystemCheck.Report();
            EditorGUI.indentLevel--;
        }

        // What the scene holds, found again when it changes.
        List<ModelImporter> noUv; // models without lightmap UVs
        List<Renderer> tinyEmitters; // emissive objects whose glow Unity's bake would drop
        int noUvOther, lightmapped = -1, contributors, bakedLights;
        Light[] realtime = new Light[0];
        [SerializeField] string settingsFrom; // the scene the settings were loaded for: a script reload keeps the user's edits
        bool hasStorage;
        string unfinished; // where a bake was when the editor closed
        bool canGoBack; // the scene was switched from Bakery
        string bakery; // what the scene holds of Bakery's, null when AnyBake reads it all
        AnyBakeStorage[] states = new AnyBakeStorage[0]; // lighting states kept in the active scene
        string stateName = "";
        float scannedTexels; // the texel density tinyEmitters was found for

        void OnEnable()
        {
            titleContent = new GUIContent("AnyBake", AssetDatabase.LoadAssetAtPath<Texture2D>("Packages/com.imryuma.anybake/Editor/AnyBakeIcon.png")); // Unity 6 shows the class name otherwise
            mode = (Mode)EditorPrefs.GetInt("AnyBake.Mode", 0);
            EditorApplication.hierarchyChanged += Rescan;
            EditorSceneManager.activeSceneChangedInEditMode += SceneChanged;
            if (settingsFrom != EditorSceneManager.GetActiveScene().path) LoadSceneSettings();
        }
        void OnDisable()
        {
            EditorApplication.hierarchyChanged -= Rescan;
            EditorSceneManager.activeSceneChangedInEditMode -= SceneChanged;
            TexelView.Hide();
        }
        void OnFocus() { Rescan(); }
        void OnSelectionChange() { Repaint(); }
        void Rescan() { noUv = null; lightmapped = -1; texelsStale = true; Repaint(); }
        void SceneChanged(UnityEngine.SceneManagement.Scene a, UnityEngine.SceneManagement.Scene b) { LoadSceneSettings(); Rescan(); }

        // A baked scene keeps the settings it was baked with: reopen with them.
        void LoadSceneSettings()
        {
            var scene = EditorSceneManager.GetActiveScene();
            settingsFrom = scene.path;
            if (Baker.SettingsStore(scene) || Baker.Stores().Any(x => !string.IsNullOrEmpty(x.settings))) settings = Baker.SettingsOf(scene);
            else settings.bakeryScene = false; // the last scene's
        }

        void Scan()
        {
            scannedTexels = settings.texelsPerUnit;
            noUv = Baker.ModelsWithoutLightmapUVs(out noUvOther);
            tinyEmitters = Baker.TinyEmitters(settings.texelsPerUnit);
            lightmapped = contributors = bakedLights = 0;
            foreach (var r in Baker.Shapes())
                if (r.enabled && r.gameObject.activeInHierarchy && GameObjectUtility.AreStaticEditorFlagsSet(r.gameObject, StaticEditorFlags.ContributeGI)) { contributors++; if (Baker.TakesLightmap(r)) lightmapped++; }
            foreach (var t in Baker.All<Terrain>())
                if (t.enabled && t.gameObject.activeInHierarchy && t.terrainData && GameObjectUtility.AreStaticEditorFlagsSet(t.gameObject, StaticEditorFlags.ContributeGI)) { contributors++; lightmapped++; }
            foreach (var l in Baker.All<Light>())
                if (l.isActiveAndEnabled && Baker.ModeOf(l) != LightmapBakeType.Realtime) bakedLights++;
            realtime = Baker.All<Light>().Where(l => l.isActiveAndEnabled && Baker.ModeOf(l) == LightmapBakeType.Realtime).ToArray();
            hasStorage = Baker.Stores().Length > 0;
            unfinished = Baker.Unfinished;
            bakery = BakeryImport.Needed(settings) ? BakeryImport.Describe() : null;
            canGoBack = BakeryImport.CanGoBack(settings);
            states = Baker.States(EditorSceneManager.GetActiveScene());
        }

        // Things in the scene that stop a good bake, each with its fix when there is one.
        void SceneGUI()
        {
            if ((lightmapped < 0 || scannedTexels != settings.texelsPerUnit && GUIUtility.hotControl == 0) && Event.current.type == EventType.Layout) Scan(); // not while a slider is dragged
            if (lightmapped < 0) return;
            var scene = EditorSceneManager.GetActiveScene();
            GUILayout.Label(string.Format("{0} lightmapped object(s), {1} baked or mixed light(s)", lightmapped, bakedLights), sub);
            if (unfinished != null)
                EditorGUILayout.HelpBox("The editor closed during the last bake, at: " + unfinished + ". If it crashed: update the graphics driver, set the card's overclock back to normal, or turn Hardware Ray Tracing off (Expert). " +
                    "Copy Report above holds this line for a bug report.", MessageType.Warning);
            if (string.IsNullOrEmpty(scene.path))
            {
                EditorGUILayout.HelpBox("Save the scene first: lightmaps are stored next to it.", MessageType.Warning);
                if (GUILayout.Button("Save Scene")) { EditorSceneManager.SaveScene(scene); Rescan(); GUIUtility.ExitGUI(); }
            }
            if (bakery != null && !string.IsNullOrEmpty(scene.path))
            {
                EditorGUILayout.HelpBox("This scene is set up for Bakery: " + bakery + ". AnyBake can take over its lights, sky and settings.", MessageType.Info);
                if (GUILayout.Button("Switch from Bakery") && EditorUtility.DisplayDialog("AnyBake", SwitchText(), "Switch", "Cancel")) { SwitchFromBakery(); GUIUtility.ExitGUI(); }
            }
            if (canGoBack && !string.IsNullOrEmpty(scene.path) && GUILayout.Button(new GUIContent("Go Back to Bakery", "Puts everything Switch from Bakery changed back in place, with Bakery's own lightmaps."), EditorStyles.miniButton)
                && EditorUtility.DisplayDialog("AnyBake", "Go back to Bakery?\n\nBakery's lights, volumes, materials, lightmaps and light probes come back as they were before the switch. Changes made since to those lights and materials are lost; the rest of the scene stays as it is.\n\n"
                    + "The open scenes are kept as they are now, with AnyBake's lighting, in copies named '(AnyBake)'.", "Go Back", "Cancel")) { GoBackToBakery(); GUIUtility.ExitGUI(); }
            if (contributors == 0)
                EditorGUILayout.HelpBox("Nothing to bake: mark the objects that should get lightmaps as Static (Contribute GI), with Receive Global Illumination set to Lightmaps.", MessageType.Warning);
            bool sky = settings.bakeryScene || RenderSettings.ambientMode == AmbientMode.Skybox && RenderSettings.skybox ? true
                : RenderSettings.ambientMode == AmbientMode.Trilight ? RenderSettings.ambientSkyColor.maxColorComponent > 0 || RenderSettings.ambientEquatorColor.maxColorComponent > 0 || RenderSettings.ambientGroundColor.maxColorComponent > 0
                : RenderSettings.ambientLight.maxColorComponent > 0;
            if (lightmapped > 0 && bakedLights == 0 && !sky)
                EditorGUILayout.HelpBox("No light to bake: set lights to Baked or Mixed (Realtime lights are not baked). Emissive materials still bake if their Global Illumination is set to Baked.", MessageType.Info);
            else if (contributors > 0 && bakedLights == 0 && realtime.Length > 0)
            {
                EditorGUILayout.HelpBox(realtime.Length + " light(s) are Realtime and will not be baked: set their Mode to Baked or Mixed.", MessageType.Info);
                if (GUILayout.Button("Select Them")) Selection.objects = realtime.Where(l => l).Select(l => (UnityEngine.Object)l.gameObject).ToArray();
            }
#if UNITY_6000_0_OR_NEWER
            // Unity 6 has no Auto Generate; scenes that had it on bake again when they open.
            if (Baker.BakesOnLoad)
            {
                EditorGUILayout.HelpBox("Unity is set to bake this scene when it opens (Bake On Scene Load), and would replace AnyBake's lightmaps.", MessageType.Warning);
                if (GUILayout.Button("Turn Off Bake On Scene Load")) { Lightmapping.bakeOnSceneLoad = Lightmapping.BakeOnSceneLoadMode.Never; EditorSceneManager.MarkSceneDirty(scene); }
            }
#else
            LightingSettings ls;
            if (Lightmapping.TryGetLightingSettings(out ls) && ls.autoGenerate)
            {
                EditorGUILayout.HelpBox("Unity's Auto Generate lighting is on: Unity will bake on its own and replace AnyBake's lightmaps.", MessageType.Warning);
                if (GUILayout.Button("Turn Off Auto Generate")) { ls.autoGenerate = false; EditorUtility.SetDirty(ls); }
            }
#endif
            if (noUv != null && (noUv.Count > 0 || noUvOther > 0))
            {
                EditorGUILayout.HelpBox(string.Format("Lightmapped meshes without lightmap UVs: {0} model(s){1}. Their texture UVs are used instead, and those usually overlap.",
                    noUv.Count, noUvOther > 0 ? " and " + noUvOther + " other mesh(es), to fix in the tool that made them" : ""), MessageType.Warning);
                if (noUv.Count > 0 && GUILayout.Button("Generate Lightmap UVs (" + noUv.Count + " models)")
                    && EditorUtility.DisplayDialog("AnyBake", "Turn on 'Generate Lightmap UVs' in the import settings of " + noUv.Count + " models and reimport them?", "Generate", "Cancel"))
                {
                    Baker.GenerateLightmapUVs(noUv);
                    int left = Baker.ModelsWithoutLightmapUVs(out noUvOther).Count;
                    // Bakery's "Adjust UV padding" import step throws on models holding empty meshes, and the import is then lost.
                    if (left > 0) EditorUtility.DisplayDialog("AnyBake", left + " model(s) still have no lightmap UVs after the reimport. Check the Console for import errors." +
                        (Type.GetType("ftModelPostProcessor, Assembly-CSharp-Editor") != null ? " Bakery's 'Adjust UV padding' import step is installed and fails on models that contain empty meshes: remove those meshes, or set Bakery's Asset UV processing to 'Don't change'." : ""), "OK");
                    Rescan();
                    GUIUtility.ExitGUI();
                }
            }
            if (tinyEmitters != null && tinyEmitters.Count > 0)
            {
                EditorGUILayout.HelpBox(string.Format("{0} emissive object(s) glow on faces smaller than a lightmap texel: Unity's own bake ignores their light, AnyBake keeps it, " +
                    "so AnyBake's result is brighter near them. To match Unity, set their material's Global Illumination to None; to light the scene with them in Unity too, raise their Scale In Lightmap or fix their lightmap UVs.",
                    tinyEmitters.Count), MessageType.Info);
                if (GUILayout.Button("Select Them (" + tinyEmitters.Count + ")")) Selection.objects = tinyEmitters.Select(r => (UnityEngine.Object)r.gameObject).ToArray();
            }
            var overlaps = Baker.LastOverlaps.Where(o => o).ToArray();
            if (overlaps.Length > 0)
            {
                EditorGUILayout.HelpBox(overlaps.Length + " object(s) of the last bake have overlapping lightmap UVs: light and shadows of one part show on another. Turn on Generate Lightmap UVs on their models, or unwrap them again.", MessageType.Warning);
                if (GUILayout.Button("Select Them (" + overlaps.Length + ")")) Selection.objects = overlaps.Select(o => (UnityEngine.Object)o.gameObject).ToArray();
            }
            string project = SystemCheck.ProjectWarning();
            if (project != null) EditorGUILayout.HelpBox(project, MessageType.Warning);
        }

        string SwitchText()
        {
            return "Switch this scene from Bakery to AnyBake?\n\n" + bakery + "\n\nBakery's lights become Unity lights that give the same light, and its settings are copied. Its own components stay in the scene, switched off." +
                "\n\nThe open scenes are kept as they are now in copies named '(Bakery)'. Materials are shared with those copies" + (bakery.Contains("material(s)") ? ": those that are set to another format change there too." : ".");
        }

        void SwitchFromBakery()
        {
            KeepCopies("Bakery");
            var notes = new List<string>();
            settings = BakeryImport.Switch(settings, notes);
            string text = "The scene is ready for AnyBake: press Bake." + (notes.Count > 0 ? "\n\nNot the same as in Bakery:\n- " + string.Join("\n- ", notes) : "");
            Debug.Log("AnyBake: switched from Bakery. " + text);
            EditorUtility.DisplayDialog("AnyBake", text, "OK");
            Rescan();
        }

        static void KeepCopies(string name)
        {
            foreach (var sc in Baker.OpenScenes())
                if (!string.IsNullOrEmpty(sc.path)) EditorSceneManager.SaveScene(sc, AssetDatabase.GenerateUniqueAssetPath(sc.path.Substring(0, sc.path.Length - ".unity".Length) + " (" + name + ").unity"), true);
        }

        void GoBackToBakery()
        {
            KeepCopies("AnyBake"); // these also keep Clear from throwing AnyBake's lightmaps away
            var notes = new List<string>();
            BakeryImport.GoBack(notes);
            LoadSceneSettings();
            string text = "The scene is Bakery's again." + (notes.Count > 0 ? "\n\nTo know:\n- " + string.Join("\n- ", notes) : "");
            Debug.Log("AnyBake: went back to Bakery. " + text);
            EditorUtility.DisplayDialog("AnyBake", text, "OK");
            Rescan();
        }

        // A scene still set up for Bakery would bake without its lights: ask once more here.
        bool BakeryAnswered()
        {
            if (!BakeryImport.Needed(settings)) return true;
            bakery = BakeryImport.Describe();
            int answer = EditorUtility.DisplayDialogComplex("AnyBake", SwitchText(), "Switch", "Cancel", "Bake As It Is");
            if (answer == 0) SwitchFromBakery();
            return answer != 1;
        }

        // Standard quality and High detail, or what is set where that is less.
        internal static BakeSettings Lighter(BakeSettings s)
        {
            var l = JsonUtility.FromJson<BakeSettings>(JsonUtility.ToJson(s));
            l.samples = Mathf.Min(s.samples, PresetSamples[1]); l.bounces = Mathf.Min(s.bounces, PresetBounces[1]);
            l.texelsPerUnit = Mathf.Min(s.texelsPerUnit, PresetTexels[2]); l.atlasSize = Mathf.Min(s.atlasSize, PresetSizes[2]);
            return l;
        }

        // A bake of 10 minutes or more: say so, with the settings that make it long. Those of a scene switched from Bakery are Bakery's, often heavy.
        bool LongAnswered()
        {
            bool hardware = settings.hardwareRT && SystemCheck.HardwareRT;
            int count;
            double texels = Count(settings, out count), minutes = Baker.Minutes(texels, settings, hardware);
#if UNITY_2022_1_OR_NEWER
            if (!hardware && settings.hardwareRT && RtWorker.Useful(minutes)) { hardware = true; minutes = Baker.Minutes(texels, settings, true); }
#endif
            if (minutes < 10) return true;
            string text = string.Format("This bake is long: very roughly {0:0} min{4}.\n\nAbout {1} lightmap(s). {2}, {3} ray tracing.", minutes, count, Baker.Describe(settings), hardware ? "hardware" : "software", Baker.Speed(hardware) > 0 ? ", going by the last one in this project" : " on an RTX 4060 Ti");
            if (noUv != null && noUv.Count + noUvOther > 0) text += "\n\nSome models have no lightmap UVs and may take far more room than they need: Generate Lightmap UVs first.";
            var light = Lighter(settings);
            if (JsonUtility.ToJson(light) == JsonUtility.ToJson(settings)) return EditorUtility.DisplayDialog("AnyBake", text, "Bake", "Cancel");
            text += string.Format("\n\nLighter: {0}. Very roughly {1:0} min.", Baker.Describe(light), Math.Max(1, Baker.Minutes(Count(light, out count), light, hardware)));
            int answer = EditorUtility.DisplayDialogComplex("AnyBake", text, "Bake", "Cancel", "Bake Lighter");
            if (answer == 2) settings = light;
            return answer != 1;
        }
        static double Count(BakeSettings s, out int lightmaps)
        {
            float share;
            var plan = Baker.Plan(s, out lightmaps, out share);
            foreach (var t in plan) if (t.posed && t.mesh) DestroyImmediate(t.mesh);
            return plan.Sum(t => t.count);
        }

        void QualityGUI()
        {
            int q = Array.FindIndex(PresetSamples, n => n == settings.samples);
            if (q < 0 || PresetBounces[q] != settings.bounces) q = 3;
            int picked = EditorGUILayout.Popup(new GUIContent("Quality", "Preview: 64 samples, 2 bounces. Standard: 256, 3. High: 1024, 4."), q, Qualities);
            if (picked != q && picked < 3) { settings.samples = PresetSamples[picked]; settings.bounces = PresetBounces[picked]; }
        }

        void SimpleGUI()
        {
            QualityGUI();
            int d = Array.IndexOf(PresetTexels, settings.texelsPerUnit);
            if (d < 0) d = 4;
            int picked = EditorGUILayout.Popup(new GUIContent("Lightmap Detail", "Texels per meter. Low: 5, Medium: 10, High: 20, Very High: 40. More detail: sharper shadows, bigger lightmaps, slower bakes."), d, Details);
            if (picked != d && picked < 4)
            {
                settings.texelsPerUnit = PresetTexels[picked];
                // One object fits in one lightmap: at 1024 px a floor of 100 m gets 10 texels per meter, whatever is asked.
                settings.atlasSize = PresetSizes[picked];
                while (settings.atlasSize > 1024 && SystemCheck.MemoryProblem(settings) != null) settings.atlasSize /= 2;
            }
            GUILayout.Label(Baker.Describe(settings) + (d == 4 || Array.FindIndex(PresetSamples, n => n == settings.samples) < 0 ? ". Custom: set in Advanced mode." : ""), sub);
        }

        void AdvancedGUI()
        {
            QualityGUI();
            EditorGUI.indentLevel++;
            settings.samples = Mathf.Max(1, EditorGUILayout.IntField(new GUIContent("Samples", "Paths per texel. More: less noise, slower."), settings.samples));
            settings.bounces = EditorGUILayout.IntSlider(new GUIContent("Bounces", "How many times light bounces off surfaces."), settings.bounces, 0, mode == Mode.Expert ? 16 : 8);
            EditorGUI.indentLevel--;
            settings.texelsPerUnit = EditorGUILayout.Slider(new GUIContent("Texels Per Unit", "Lightmap detail: texels per world unit (meter)."), settings.texelsPerUnit, 0.5f, 128);
            settings.atlasSize = EditorGUILayout.IntPopup(new GUIContent("Lightmap Size", "Size of each lightmap texture."), settings.atlasSize, Array.ConvertAll(SizeNames, n => new GUIContent(n)), Sizes);
            settings.maxLightmaps = Mathf.Max(0, EditorGUILayout.DelayedIntField(new GUIContent("Most Lightmaps", "0: as many as it takes. Else every object loses detail, by the same share, until all fit in this many: a fixed memory and download size, for Quest or mobile."), settings.maxLightmaps));
            if (settings.splitByScene || EditorSceneManager.sceneCount > 1)
                settings.splitByScene = EditorGUILayout.Toggle(new GUIContent("Lightmaps Per Scene", "Several scenes are open: each gets lightmaps of its own, so that a game that loads one does not load the others'. Most Lightmaps then counts for each scene."), settings.splitByScene);
            int c = Mathf.Max(0, Array.IndexOf(Compressions, settings.compression));
            settings.compression = Compressions[EditorGUILayout.Popup(new GUIContent("Compression", "Texture compression of the lightmaps. None keeps full quality but takes far more memory."), c, CompressionNames)];
            int dir = EditorGUILayout.Popup(new GUIContent("Directional", "Shows normal maps in baked light. Dominant Direction: Unity's format, for any shader. MonoSH: sharper relief and shine, " +
                "in Bakery's format, for shaders with a MonoSH option (AnyBake's own, set by the bake; Bakery, Mochie, VRChat Standard Lite: turn it on in the materials). Other shaders still show it, a little less exact. " +
                "Both take one more texture per lightmap. SH: MonoSH with a direction for each color, 3 more textures. RNM: Bakery's older format, 2 more. " +
                "SH and RNM show right only on materials set to them, and a script binds them: not for VRChat worlds."),
                settings.Format, DirectionalNames);
            settings.Format = dir;
            if (dir != 0 && !Baker.Hdrp && GUILayout.Button(new GUIContent("Use AnyBake's Shaders", "Switches this scene's materials from Unity's lit shader to AnyBake's, which adds highlights from baked light and shows every Directional format. Colors, textures and settings stay."), EditorStyles.miniButton, GUILayout.Width(160)))
            {
                var could = LitShaderGUI.CouldTake();
                if (could.Length == 0) EditorUtility.DisplayDialog("AnyBake", "No material of this scene's lightmapped objects uses Unity's lit shader from a file of the project.", "OK");
                else if (EditorUtility.DisplayDialog("AnyBake", "Switch " + could.Length + " material(s) to AnyBake's shader? They keep their colors, textures and settings, and change in every scene that uses them. Edit > Undo takes it back. Bake afterwards.", "Switch", "Cancel"))
                    LitShaderGUI.Take(could);
                GUIUtility.ExitGUI();
            }
            settings.lightProbes = EditorGUILayout.Toggle(new GUIContent("Light Probes", "Also bakes the scene's light probes, which light moving and non-lightmapped objects."), settings.lightProbes);
            settings.denoise = EditorGUILayout.Toggle(new GUIContent("Denoise", "Edge-aware filter on bounced light. Direct light is never blurred."), settings.denoise);
            settings.fixSeams = EditorGUILayout.Toggle(new GUIContent("Fix Seams", "Matches lightmap texels on both sides of UV seams, so smooth surfaces show no line there."), settings.fixSeams);
            settings.indirectIntensity = EditorGUILayout.Slider(new GUIContent("Indirect Intensity", "Brightness of bounced light, as Unity's setting of the same name. 1: physically based."), settings.indirectIntensity, 0, 5);
            settings.albedoBoost = EditorGUILayout.Slider(new GUIContent("Albedo Boost", "Brightens the colors light bounces off, as Unity's setting of the same name. 1: off."), settings.albedoBoost, 1, 10);
            settings.emissionIntensity = EditorGUILayout.Slider(new GUIContent("Emission Intensity", "Brightness of the light that glowing materials give. How they look themselves does not change. 1: as the material says."), settings.emissionIntensity, 0, 5);
            if (settings.bakeryScene)
                settings.shadowlessGlow = EditorGUILayout.Slider(new GUIContent("Shadowless Glow", "This scene was switched from Bakery, where glowing objects with Cast Shadows off, such as neon strips, light nothing. 0: the same here. 1: they light the scene as any other glowing object, for more light and color."), settings.shadowlessGlow, 0, 1);
            GUILayout.Label((settings.bakeryScene ? "Emission Intensity and Shadowless Glow are" : "Emission Intensity is") + " best left as set. Change only if you know what it does to the light of your scene.", sub);
            settings.metalsReflect = EditorGUILayout.Toggle(new GUIContent("Metals Reflect", "Metals and mirrors send on the light they reflect. Off: next to nothing, as Unity's bake."), settings.metalsReflect);
            settings.ambientOcclusion = EditorGUILayout.Toggle(new GUIContent("Ambient Occlusion", "Darkens corners and crevices, as Unity's setting of the same name."), settings.ambientOcclusion);
            using (new EditorGUI.DisabledScope(!settings.ambientOcclusion))
            {
                EditorGUI.indentLevel++;
                settings.aoMaxDistance = Mathf.Max(0.001f, EditorGUILayout.FloatField(new GUIContent("Max Distance", "How far away geometry still darkens a texel, in world units."), settings.aoMaxDistance));
                settings.aoIndirectContribution = EditorGUILayout.Slider(new GUIContent("Indirect Contribution", "Strength of the darkening on bounced light. 1: as measured, 0: none."), settings.aoIndirectContribution, 0, 10);
                settings.aoDirectContribution = EditorGUILayout.Slider(new GUIContent("Direct Contribution", "Strength of the darkening on direct light. 0: none (Unity's default)."), settings.aoDirectContribution, 0, 10);
                EditorGUI.indentLevel--;
            }
        }

        void ExpertGUI()
        {
            AdvancedGUI();
            EditorGUILayout.Space(4);
            GUILayout.Label("Expert", EditorStyles.boldLabel);
            using (new EditorGUI.DisabledScope(!settings.denoise))
                settings.oidn = EditorGUILayout.Toggle(new GUIContent("Open Image Denoise", "Uses the Intel denoiser shipped with the Unity editor. Off, or if it is missing: a simpler built-in filter."), settings.oidn);
            using (new EditorGUI.DisabledScope(!SystemInfo.supportsRayTracing && SystemInfo.graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.Direct3D11))
                settings.hardwareRT = EditorGUILayout.Toggle(new GUIContent("Hardware Ray Tracing", "Used with a ray tracing GPU. On DX11, bakes of a minute or more start a second Unity on DX12, without a window, for it. Off: the software BVH, on any GPU."), settings.hardwareRT);
            using (new EditorGUI.DisabledScope(!settings.lightProbes))
            {
                settings.probeDirections = EditorGUILayout.IntSlider(new GUIContent("Probe Directions", "Directions traced around each light probe."), settings.probeDirections, 16, 1024);
                settings.probeSamples = EditorGUILayout.IntSlider(new GUIContent("Probe Samples", "Paths per probe direction."), settings.probeSamples, 1, 512);
            }
            settings.materialTextureSize = EditorGUILayout.IntPopup(new GUIContent("Material Texture Size", "Material textures are resampled to this size to color bounced light. Bigger: finer color detail, more video memory."),
                settings.materialTextureSize, Array.ConvertAll(TexSizeNames, n => new GUIContent(n)), TexSizes);
            if (GUILayout.Button("Reset All Settings", EditorStyles.miniButton, GUILayout.Width(130))) settings = new BakeSettings { bakeryScene = settings.bakeryScene };
        }

        void OnGUI()
        {
            if (titleStyle == null)
            {
                titleStyle = new GUIStyle(EditorStyles.boldLabel) { fontSize = 16 };
                sub = new GUIStyle(EditorStyles.miniLabel) { wordWrap = true };
                bakeButton = new GUIStyle(GUI.skin.button) { fontSize = 13, fontStyle = FontStyle.Bold };
            }
            EditorGUIUtility.labelWidth = 160;
            scroll = EditorGUILayout.BeginScrollView(scroll);
            using (new EditorGUILayout.VerticalScope(new GUIStyle { padding = new RectOffset(10, 10, 8, 10) }))
            {
                GUILayout.Label("AnyBake", titleStyle);
                GUILayout.Label(SystemInfo.graphicsDeviceName + (!SystemCheck.Done ? "" : SystemCheck.HardwareRT ? "  ·  hardware ray tracing" : "  ·  software ray tracing"), sub);
                EditorGUILayout.Space(6);
                var m = (Mode)GUILayout.Toolbar((int)mode, new[] {
                    new GUIContent("Simple", "Quality and detail only: good defaults for everything else."),
                    new GUIContent("Advanced", "All the lightmap settings."),
                    new GUIContent("Expert", "Also denoiser, ray tracing backend, light probe and material sampling.") });
                if (m != mode) { mode = m; EditorPrefs.SetInt("AnyBake.Mode", (int)m); }
                EditorGUILayout.Space(6);
                CheckGUI();
                EditorGUILayout.Space(4);
                SceneGUI();
                EditorGUILayout.Space(6);

                if (mode == Mode.Simple) SimpleGUI(); else if (mode == Mode.Advanced) AdvancedGUI(); else ExpertGUI();

                string memory = SystemCheck.MemoryProblem(settings);
                if (memory != null) { EditorGUILayout.Space(4); EditorGUILayout.HelpBox(memory, MessageType.Warning); }
                TexelsGUI();
                EditorGUILayout.Space(10);
                if (EditorApplication.isPlayingOrWillChangePlaymode) EditorGUILayout.HelpBox("Leave Play mode to bake.", MessageType.Info);
                bool idle = !EditorApplication.isPlayingOrWillChangePlaymode && !Lightmapping.isRunning;
                bool canBake = idle && contributors != 0 && (!SystemCheck.Done || SystemCheck.Passed); // not checked yet: Bake runs the check first
                using (new EditorGUILayout.HorizontalScope())
                {
                    using (new EditorGUI.DisabledScope(!canBake))
                    if (GUILayout.Button("Bake", bakeButton, GUILayout.Height(32)) && BakeryAnswered() && LongAnswered() && ReplaceShared())
                        RunBake(() => Baker.Bake(settings, false));
                    using (new EditorGUI.DisabledScope(!hasStorage || !idle))
                    if (GUILayout.Button(new GUIContent("Clear", "Removes AnyBake's lightmaps from this scene. The lightmap folder goes to the system trash, unless other scenes use it."), GUILayout.Height(32), GUILayout.Width(70))
                        && EditorUtility.DisplayDialog("AnyBake", "Remove the baked lightmaps from this scene? The lightmap folder goes to the system trash, unless other scenes use it.", "Clear", "Cancel"))
                    {
                        Baker.Clear();
                        Rescan();
                        GUIUtility.ExitGUI();
                    }
                }
                if (mode != Mode.Simple && (hasStorage || states.Length > 0))
                    using (new EditorGUI.DisabledScope(!canBake || !hasStorage)) // greyed while a state shows, so that the buttons below stay in place
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        using (new EditorGUI.DisabledScope(Selection.gameObjects.Length == 0))
                            if (GUILayout.Button(new GUIContent("Selected Only", "Bakes the selected objects again, in the place they have in the lightmaps, and keeps everything else. For an object you moved or repainted: what it changes on its neighbors shows after a full bake."), EditorStyles.miniButton)) RunBake(() => Baker.BakeSelected(settings, Selection.gameObjects));
                        if (GUILayout.Button(new GUIContent("Light Probes Only", "Bakes the light probes and AnyBake Volumes again and keeps the lightmaps. For probes you moved or added; after changing lights or objects, use Bake."), EditorStyles.miniButton)) RunBake(() => Baker.BakeLightProbes(settings));
                        if (GUILayout.Button(new GUIContent("Reflection Probes Only", "Renders the baked reflection probes again and keeps everything else."), EditorStyles.miniButton)) RunBake(Baker.BakeReflectionProbes);
                    }
                if (mode != Mode.Simple && (hasStorage || states.Length > 0)) StatesGUI(idle);
                if (Baker.LastSummary != null)
                {
                    EditorGUILayout.Space(4);
                    EditorGUILayout.HelpBox("Last bake: " + Baker.LastSummary, MessageType.None);
                }
                string folder = Baker.OutputFolder(EditorSceneManager.GetActiveScene());
                if (hasStorage && folder != null && AssetDatabase.IsValidFolder(folder) && GUILayout.Button("Show Lightmaps", EditorStyles.miniButton, GUILayout.Width(110)))
                    EditorGUIUtility.PingObject(AssetDatabase.LoadAssetAtPath<DefaultAsset>(folder));
            }
            EditorGUILayout.EndScrollView();
        }

        // The texel view (see TexelView), and how many lightmaps to expect.
        float texelsFor; int texelsSize, texelsMost; bool texelsStale, texelsSplit; // counting again takes a while on a big scene: not at every change
        void TexelsGUI()
        {
            EditorGUILayout.Space(4);
            bool on = GUILayout.Toggle(TexelView.On, new GUIContent("Show Texels In Scene View", "Before a bake: draws the lightmap texels each object would get. Green: the detail asked. Red: less, blue: more, from Scale In Lightmap or because the object does not fit in one lightmap."), EditorStyles.miniButton, GUILayout.Width(180));
            bool changed = on && TexelView.On && GUIUtility.hotControl == 0 && (texelsFor != settings.texelsPerUnit || texelsSize != settings.atlasSize || texelsMost != settings.maxLightmaps || texelsSplit != settings.splitByScene); // not while a slider is dragged
            if (TexelView.On && texelsStale && GUILayout.Button(new GUIContent("Update", "The scene may have changed since the texels were counted."), EditorStyles.miniButton, GUILayout.Width(180))) changed = true;
            if (on && !TexelView.On || changed) { texelsStale = false; texelsFor = settings.texelsPerUnit; texelsSize = settings.atlasSize; texelsMost = settings.maxLightmaps; texelsSplit = settings.splitByScene; TexelView.Show(settings); }
            else if (!on && TexelView.On) TexelView.Hide();
            if (TexelView.On) GUILayout.Label("About " + TexelView.Lightmaps + " lightmap(s) of " + settings.atlasSize + "px, terrains not counted." + (TexelView.Lightmaps == 0 ? " The objects do not fit in the lightmaps allowed, at any detail." : TexelView.Detail < settings.texelsPerUnit * 0.99f ? string.Format(" To fit, objects get down to {0:0.#} texels per unit.", TexelView.Detail) : "") +
                (TexelView.Short > 0 ? " " + TexelView.Short + " object(s) do not fit in one and get less detail: raise Lightmap Size or split them." : ""), sub);
        }

        // Lighting states: bakes kept under a name, to switch between in the game (AnyBakeStorage.Show).
        void StatesGUI(bool idle)
        {
            EditorGUILayout.Space(6);
            GUILayout.Label(new GUIContent("Lighting States", "Keep a bake under a name (day, night, power off), change the lights and bake again. In the game: AnyBake.AnyBakeStorage.Show(\"Night\"), and Show(\"\") for the last bake."), EditorStyles.boldLabel);
            using (new EditorGUI.DisabledScope(!idle))
            {
                bool shown = states.Any(s => s && s.gameObject.activeSelf);
                if (states.Length > 0)
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        GUILayout.Label("Last bake");
                        using (new EditorGUI.DisabledScope(!shown)) if (GUILayout.Button("Show", EditorStyles.miniButton, GUILayout.Width(60))) RunBake(() => Baker.ShowState(""));
                        GUILayout.Space(64);
                    }
                foreach (var s in states)
                {
                    if (!s) continue;
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        GUILayout.Label(s.stateName);
                        using (new EditorGUI.DisabledScope(s.gameObject.activeSelf)) if (GUILayout.Button("Show", EditorStyles.miniButton, GUILayout.Width(60))) RunBake(() => Baker.ShowState(s.stateName));
                        if (GUILayout.Button("Remove", EditorStyles.miniButton, GUILayout.Width(60)) && EditorUtility.DisplayDialog("AnyBake", "Remove the lighting state '" + s.stateName + "'? Its lightmap folder goes to the system trash.", "Remove", "Cancel")) RunBake(() => Baker.RemoveState(s.stateName));
                    }
                }
                using (new EditorGUILayout.HorizontalScope())
                {
                    stateName = EditorGUILayout.TextField(stateName);
                    using (new EditorGUI.DisabledScope(stateName.Trim().Length == 0 || !hasStorage && !shown))
                        if (GUILayout.Button(new GUIContent("Keep Last Bake", "Keeps the scene's last bake under this name, replacing a state of the same name."), EditorStyles.miniButton, GUILayout.Width(124))) RunBake(() => { Baker.KeepState(stateName); stateName = ""; });
                }
            }
        }

        [MenuItem("GameObject/Light/Save AnyBake Lighting Into Prefab", false, 21)]
        static void SaveToPrefab()
        {
            try { Baker.SaveToPrefab(Selection.activeGameObject); }
            catch (InvalidOperationException e) { EditorUtility.DisplayDialog("AnyBake", e.Message, "OK"); }
        }
        [MenuItem("GameObject/Light/Save AnyBake Lighting Into Prefab", true)]
        static bool CanSaveToPrefab() { return Selection.activeGameObject && PrefabUtility.IsPartOfPrefabInstance(Selection.activeGameObject); }

        void RunBake(Action bake)
        {
            try
            {
                bool edited = Enumerable.Range(0, EditorSceneManager.sceneCount).Any(i => EditorSceneManager.GetSceneAt(i).isDirty);
                bake();
                // The baked files are replaced, but where each object lies in them is stored in the scene.
                if (!edited || EditorUtility.DisplayDialog("AnyBake", "Save the scene? The bake replaced its lighting files: closed without saving, the scene would show wrong lighting.", "Save", "Later"))
                    EditorSceneManager.SaveOpenScenes();
            }
            catch (InvalidOperationException e)
            {
                EditorUtility.DisplayDialog("AnyBake", e.Message, "OK");
            }
            catch (OperationCanceledException e)
            {
                Debug.Log(e.Message);
            }
            Rescan();
            GUIUtility.ExitGUI(); // the bake took long and changed the scene: start a fresh frame
        }

        // Lightmaps that scenes not open now also use would be replaced under them: ask.
        static bool ReplaceShared()
        {
            string dir = Baker.OutputFolder(EditorSceneManager.GetActiveScene());
            var others = dir != null && AssetDatabase.IsValidFolder(dir) ? Baker.OtherUsers(dir, Baker.OpenScenes()) : new string[0];
            return others.Length == 0 || EditorUtility.DisplayDialog("AnyBake", "Other scenes also use this scene's lightmaps, and will show wrong lighting until they are baked again:\n" + string.Join("\n", others.Take(8)) +
                "\n\nTo bake them together, open them too first.", "Bake", "Cancel");
        }

        // Light probes along the selected scenery, or everything that is baked, 2 m apart or more so that there are at most 8000.
        [MenuItem("GameObject/Light/AnyBake Light Probes", false, 20)]
        static void CreateProbes(MenuCommand command)
        {
            if (command.context && command.context != Selection.objects.FirstOrDefault()) return; // once, as below
            try
            {
                float spacing = 2;
                var around = Selection.gameObjects.Where(o => o.GetComponentsInChildren<Component>().Any(c => (c is MeshRenderer || c is SkinnedMeshRenderer || c is Terrain) && GameObjectUtility.AreStaticEditorFlagsSet(c.gameObject, StaticEditorFlags.ContributeGI))).ToArray();
                var places = Baker.ProbePlaces(ref spacing, 8000, around.Length > 0 ? around : null);
                var go = new GameObject("AnyBake Light Probes");
                go.AddComponent<LightProbeGroup>().probePositions = places;
                Undo.RegisterCreatedObjectUndo(go, "Create AnyBake Light Probes");
                Selection.activeObject = go;
                Debug.Log(string.Format("AnyBake: {0} light probes placed, {1:0.0} m apart. Bake to light them.", places.Length, spacing), go);
            }
            catch (InvalidOperationException e) { EditorUtility.DisplayDialog("AnyBake", e.Message, "OK"); }
            catch (OperationCanceledException e) { Debug.Log(e.Message); }
        }

        // A global volume around everything that is baked, one voxel per 2 m (raised so no side exceeds 64 voxels).
        [MenuItem("GameObject/Light/AnyBake Volume", false, 20)]
        static void CreateVolume(MenuCommand command)
        {
            // From the Hierarchy's context menu Unity runs this once per selected object: one volume is enough.
            if (command.context && command.context != Selection.objects.FirstOrDefault()) return;
            var baked = Baker.All<Renderer>().Where(r => r.enabled && GameObjectUtility.AreStaticEditorFlagsSet(r.gameObject, StaticEditorFlags.ContributeGI)).ToArray();
            var b = baked.Length > 0 ? baked[0].bounds : new Bounds(Vector3.zero, new Vector3(10, 5, 10));
            foreach (var r in baked) b.Encapsulate(r.bounds);
            var go = new GameObject("AnyBake Volume");
            GameObjectUtility.SetParentAndAlign(go, command.context as GameObject);
            go.transform.position = b.center;
            var v = go.AddComponent<AnyBakeVolume>();
            v.size = Vector3.Max(b.size, Vector3.one);
            v.voxelsPerUnit = Mathf.Min(0.5f, 64 / Mathf.Max(v.size.x, v.size.y, v.size.z));
            Undo.RegisterCreatedObjectUndo(go, "Create AnyBake Volume");
            Selection.activeObject = go;
        }
    }
}
