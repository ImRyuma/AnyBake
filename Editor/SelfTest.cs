using System;
using System.Linq;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace AnyBake
{
    // Run: Unity -batchmode -projectPath <project> -executeMethod AnyBake.SelfTest.Run -quit  (no -nographics)
    public static class SelfTest
    {
        static int failed;

        // Goes on after a failure: one run shows them all.
        static void Check(bool ok, string what)
        {
            if (!ok) { failed++; Debug.LogError("AnyBake self-test FAILED: " + what); }
            else Debug.Log("AnyBake self-test ok: " + what);
        }

        // HDRP gives a light without its HDAdditionalLightData one when it renders (a probe bake), resetting the intensity
        // to its own default: test lights get it at once, as HDRP's menu items do.
        static Light NewLight(string name)
        {
            var l = new GameObject(name).AddComponent<Light>();
            var hd = Type.GetType("UnityEngine.Rendering.HighDefinition.HDAdditionalLightData, Unity.RenderPipelines.HighDefinition.Runtime");
            if (Baker.Hdrp && hd != null && !l.GetComponent(hd)) l.gameObject.AddComponent(hd);
            return l;
        }

        // The lowest texels of a wall lie right on the floor it stands on: they lost the half of their rays that started below it, or were taken
        // for buried (0.5). Under a white sky, both the row on the edge and the rows above it get the sky and what the white floor sends back (exact: 0.76, 0.83).
        internal static void WallFoot()
        {
            Directory.CreateDirectory("Assets/AnyBakeTest");
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var mode = RenderSettings.ambientMode; var color = RenderSettings.ambientLight;
            var white = new Material(Shader.Find(Baker.Hdrp ? "HDRP/Lit" : UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline ? "Universal Render Pipeline/Lit" : "Standard"));
            var floor = GameObject.CreatePrimitive(PrimitiveType.Cube); floor.transform.position = new Vector3(0, -0.5f, 0); floor.transform.localScale = new Vector3(20, 1, 20);
            var wall = GameObject.CreatePrimitive(PrimitiveType.Quad); wall.transform.position = new Vector3(0, 1, 0); wall.transform.localScale = new Vector3(2, 2, 1);
            foreach (var g in new[] { floor, wall }) { g.GetComponent<MeshRenderer>().sharedMaterial = white; GameObjectUtility.SetStaticEditorFlags(g, StaticEditorFlags.ContributeGI); }
            RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat; RenderSettings.ambientLight = Color.white;
            EditorSceneManager.SaveScene(scene, "Assets/AnyBakeTest/Foot.unity");
            foreach (bool hardware in new[] { true, false })
            {
                var maps = Baker.Bake(new BakeSettings { texelsPerUnit = 10, atlasSize = 512, samples = 256, bounces = 2, denoise = false, hardwareRT = hardware });
                var r = wall.GetComponent<MeshRenderer>(); var m = maps[r.lightmapIndex]; var o = r.lightmapScaleOffset;
                Func<float, float> row = texels => Enumerable.Range(4, 12).Average(i => m.GetPixel((int)((i / 20f * o.x + o.z) * m.width), Mathf.FloorToInt(o.w * m.height + texels)).r);
                Check(Mathf.Abs(row(-0.5f) / row(1.5f) - 1) < 0.15f, "a wall is as bright where it meets the floor as just above (" + row(-0.5f) + ", " + row(1.5f) + ", " + Baker.LastBackend + ")");
            }
            RenderSettings.ambientMode = mode; RenderSettings.ambientLight = color;
        }

        // Where many lamps meet, those that count for little get a ray now and then and go to the denoiser, the others do not. Where a lamp passed from one to the
        // other at once, the denoiser left a ring around it: a step of 11% to 20% in this scene, by a simulation. The sun counts for much of the light here, but the roof keeps it out.
        internal static void LampRings()
        {
            Directory.CreateDirectory("Assets/AnyBakeTest");
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var floor = GameObject.CreatePrimitive(PrimitiveType.Quad); floor.transform.eulerAngles = new Vector3(90, 0, 0); floor.transform.localScale = new Vector3(4, 4, 1);
            var roof = GameObject.CreatePrimitive(PrimitiveType.Cube); roof.transform.position = new Vector3(0, 3, 0); roof.transform.localScale = new Vector3(10, 0.2f, 10); roof.GetComponent<MeshRenderer>().scaleInLightmap = 0.1f;
            foreach (var g in new[] { floor, roof }) GameObjectUtility.SetStaticEditorFlags(g, StaticEditorFlags.ContributeGI);
            Action<LightType, Vector3, float> add = (type, at, power) =>
            {
                var l = NewLight("Lamp"); l.type = type; l.lightmapBakeType = LightmapBakeType.Baked; l.shadows = LightShadows.Hard; l.range = 6; l.color = Color.white; l.transform.position = at; l.transform.eulerAngles = new Vector3(90, 0, 0);
                l.intensity = UnityEngine.Rendering.GraphicsSettings.lightsUseLinearIntensity ? power : Mathf.LinearToGammaSpace(power);
            };
            add(LightType.Directional, Vector3.zero, 2);
            add(LightType.Point, new Vector3(0, 2.2f, 0), 1);
            for (int i = 0; i < 20; i++) add(LightType.Point, new Vector3(-1.8f + i % 5 * 0.9f, 2.2f, -1.8f + i / 5 * 1.2f), 0.02f);
            EditorSceneManager.SaveScene(scene, "Assets/AnyBakeTest/Rings.unity");
            foreach (bool hardware in new[] { true, false })
            {
                var maps = Baker.Bake(new BakeSettings { texelsPerUnit = 20, atlasSize = 512, samples = 256, bounces = 0, hardwareRT = hardware });
                var r = floor.GetComponent<MeshRenderer>(); var m = maps[r.lightmapIndex]; var o = r.lightmapScaleOffset;
                var far = new float[32]; var count = new int[32]; // the average light at each distance from under the lamp, in texels
                for (int i = 0; i < 6400; i++)
                {
                    int d = (int)new Vector2(i % 80 - 39.5f, i / 80 - 39.5f).magnitude;
                    if (d < 32) { far[d] += m.GetPixelBilinear((i % 80 + 0.5f) / 80 * o.x + o.z, (i / 80 + 0.5f) / 80 * o.y + o.w).r; count[d]++; }
                }
                for (int d = 0; d < 32; d++) far[d] /= count[d];
                float kink = Enumerable.Range(3, 28).Max(d => Mathf.Abs(far[d - 1] + far[d + 1] - 2 * far[d]) / far[d]);
                Check(far[0] > 0.05f && far[0] < 0.5f && kink < 0.03f, "a lamp's light fades without a ring (" + far[0] + " under it, steps of " + kink * 100 + "%, " + Baker.LastBackend + ")");
            }
        }

        // AnyBake's own shaders, seen by a camera: a floor in a slanted sun, under every lightmap format, then with a normal map that leans each way.
        // Also what else is drawn or read from a file: IES files, Bakery's Light Filter, the texel view's plan.
        internal static void OwnShaders()
        {
            Directory.CreateDirectory("Assets/AnyBakeTest");
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            bool urp = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline;
            var mode = RenderSettings.ambientMode; var color = RenderSettings.ambientLight; var reflections = RenderSettings.defaultReflectionMode;
            RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat; RenderSettings.ambientLight = Color.black;
            RenderSettings.defaultReflectionMode = UnityEngine.Rendering.DefaultReflectionMode.Custom; // no reflection but the baked highlight
            var floor = GameObject.CreatePrimitive(PrimitiveType.Quad); floor.transform.eulerAngles = new Vector3(90, 0, 0); floor.transform.localScale = new Vector3(4, 4, 1);
            GameObjectUtility.SetStaticEditorFlags(floor, StaticEditorFlags.ContributeGI);
            Func<string, Material> make = name => { var m = new Material(Shader.Find(name)); m.SetColor(urp ? "_BaseColor" : "_Color", Color.white); m.SetFloat(urp ? "_Smoothness" : "_Glossiness", 0); return m; };
            var own = make(urp ? "AnyBake/URP Lit" : "AnyBake/Standard"); LitShaderGUI.SetKeywords(own);
            var plain = make(urp ? "Universal Render Pipeline/Lit" : "Standard");
            var r = floor.GetComponent<MeshRenderer>(); r.sharedMaterial = own;
            // The quad's texture runs along +x and +z on the floor. The sun comes from both, at 55 degrees.
            var sun = NewLight("Sun"); sun.type = LightType.Directional; sun.lightmapBakeType = LightmapBakeType.Baked; sun.shadows = LightShadows.Hard; sun.color = Color.white;
            sun.intensity = 1; sun.transform.rotation = Quaternion.LookRotation(-new Vector3(1, 1, 1));
            var cam = new GameObject("Camera").AddComponent<Camera>(); cam.clearFlags = CameraClearFlags.SolidColor; cam.backgroundColor = Color.black; cam.allowMSAA = false; cam.allowHDR = true;
            cam.transform.position = new Vector3(0, 5, 0); cam.transform.eulerAngles = new Vector3(90, 0, 0); cam.fieldOfView = 10;
            var rt = new RenderTexture(16, 16, 24, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear); var px = new Texture2D(16, 16, TextureFormat.RGBAFloat, false, true);
            Func<Color> see = () => { cam.targetTexture = rt; cam.Render(); cam.Render(); RenderTexture.active = rt; px.ReadPixels(new Rect(0, 0, 16, 16), 0, 0); px.Apply(); RenderTexture.active = null; return px.GetPixel(8, 8); };
            Func<float, float, Texture2D> leaning = (x, y) => { var n = new Vector3(x, y, 1).normalized; var t = new Texture2D(2, 2, TextureFormat.RGBA32, false, true); t.SetPixels(Enumerable.Repeat(new Color(n.x / 2 + 0.5f, n.y / 2 + 0.5f, n.z / 2 + 0.5f, 1), 4).ToArray()); t.Apply(); return t; };
            var maps = new[] { leaning(0.5f, 0), leaning(-0.5f, 0), leaning(0, 0.5f), leaning(0, -0.5f) };
            EditorSceneManager.SaveScene(scene, "Assets/AnyBakeTest/Shaders.unity");
            var s = new BakeSettings { texelsPerUnit = 4, atlasSize = 256, samples = 16, bounces = 0, denoise = false, lightProbes = false };
            float unityFloor = 0; float[] unityLean = null; bool async = ShaderUtil.allowAsyncCompilation; ShaderUtil.allowAsyncCompilation = false;
            // What Unity's shader does to the plain lightmap under each normal map (screen space occlusion may see it) is not the format's doing.
            own.SetFloat("_BakedSpecular", 0);
            foreach (int format in new[] { 0, 1, 2, 3, 4 })
            {
                s.Format = format;
                r.sharedMaterial = own; own.SetTexture("_BumpMap", null); LitShaderGUI.SetKeywords(own);
                Baker.Bake(s);
                if (format == 1 || format == 2) { var kept = LightmapSettings.lightmaps[0].lightmapDir.format; Check(kept == TextureFormat.BC7, "direction maps are stored without bands (" + kept + ")"); }
                float told = own.GetFloat("_BakeryMode"), flat = see().g;
                if (format == 0)
                {
                    r.sharedMaterial = plain; unityFloor = see().g; plain.EnableKeyword("_NORMALMAP");
                    unityLean = maps.Select(m => { plain.SetTexture("_BumpMap", m); return see().g / unityFloor; }).ToArray();
                    plain.SetTexture("_BumpMap", null); plain.DisableKeyword("_NORMALMAP"); r.sharedMaterial = own;
                }
                own.SetFloat("_BicubicLightmap", 1); LitShaderGUI.SetKeywords(own); float smooth = see().g; own.SetFloat("_BicubicLightmap", 0);
                var lean = maps.Select((m, i) => { own.SetTexture("_BumpMap", m); LitShaderGUI.SetKeywords(own); return see().g / unityLean[i]; }).ToArray();
                bool follows = format == 0 ? lean.All(v => Mathf.Abs(v - flat) < 0.02f) : lean[0] > flat * 1.03f && lean[2] > flat * 1.03f && lean[1] < flat * 0.93f && lean[3] < flat * 0.93f;
                Check(told == (format == 3 ? 1 : format == 4 ? 2 : format == 2 ? 3 : 0) && unityFloor > 0.05f && Mathf.Abs(flat / unityFloor - 1) < (format == 2 || format == 3 ? 0.16f : 0.03f) && Mathf.Abs(smooth / flat - 1) < 0.02f && follows,
                    "AnyBake's shader reads format " + format + " (Unity's " + unityFloor + ", own " + flat + ", smooth " + smooth + ", leaning " + string.Join(" ", lean) + ")");
            }
            // Set to a format the floor was not baked in, as when two scenes share a material: Unity's own decoding, not a flat floor.
            s.Format = 1; Baker.Bake(s); own.SetTexture("_BumpMap", maps[0]); LitShaderGUI.SetKeywords(own); float right = see().g;
            own.SetFloat("_BakeryMode", 1); LitShaderGUI.SetKeywords(own); float wrong = see().g;
            Check(Mathf.Abs(wrong / right - 1) < 0.01f, "AnyBake's shader set to SH still reads a directional lightmap (" + right + ", " + wrong + ")");
            // A material keeps what was turned off when it takes AnyBake's shader.
            var moved = new Material(plain) { globalIlluminationFlags = MaterialGlobalIlluminationFlags.BakedEmissive }; moved.SetColor("_EmissionColor", Color.red); moved.SetFloat("_SpecularHighlights", 0); moved.EnableKeyword("_SPECULARHIGHLIGHTS_OFF");
            new LitShaderGUI().AssignNewShaderToMaterial(moved, plain.shader, own.shader);
            Check(moved.shader == own.shader && !moved.IsKeywordEnabled("_EMISSION") && moved.IsKeywordEnabled("_SPECULARHIGHLIGHTS_OFF"), "a material that takes AnyBake's shader keeps its glow and highlights off");
            // All of a scene's at once: only files of the project, and back with one undo.
            var file = new Material(plain); AssetDatabase.CreateAsset(file, "Assets/AnyBakeTest/Taken.mat"); r.sharedMaterials = new[] { file, plain };
            var could = LitShaderGUI.CouldTake(); LitShaderGUI.Take(could); bool took = file.shader == own.shader && plain.shader != own.shader; Undo.PerformUndo();
            Check(could.Length == 1 && took && file.shader == plain.shader, "a scene's materials take AnyBake's shader at once, and give it back");
            r.sharedMaterials = new[] { own }; AssetDatabase.DeleteAsset("Assets/AnyBakeTest/Taken.mat");
            // Baked highlight: a glossy black floor, seen from where the sun mirrors and from elsewhere.
            own.SetTexture("_BumpMap", null); own.SetColor(urp ? "_BaseColor" : "_Color", Color.black); own.SetFloat(urp ? "_Smoothness" : "_Glossiness", 0.8f);
            foreach (int format in new[] { 2, 3 })
            {
                s.Format = format; Baker.Bake(s);
                Func<Vector3, float> from = d => { cam.transform.position = d.normalized * 5; cam.transform.LookAt(Vector3.zero); return see().g; };
                own.SetFloat("_BakedSpecular", 1); LitShaderGUI.SetKeywords(own);
                float mirror = from(new Vector3(-1, 1, -1)), beside = from(new Vector3(1, 1, 1));
                own.SetFloat("_BakedSpecular", 0); LitShaderGUI.SetKeywords(own); float off = from(new Vector3(-1, 1, -1)); own.SetFloat("_BakedSpecular", 1);
                Check(mirror > 0.05f && mirror > beside * 3 && off < mirror * 0.2f, "baked highlights show where the light mirrors, format " + format + " (" + mirror + ", beside " + beside + ", off " + off + ")");
            }
            ShaderUtil.allowAsyncCompilation = async;
            UnityEngine.Object.DestroyImmediate(sun.gameObject);
            Func<Texture2D[], float, float, Color> at = (m, x, z) => { var o = r.lightmapScaleOffset; return m[r.lightmapIndex].GetPixelBilinear((x / 4 + 0.5f) * o.x + o.z, (z / 4 + 0.5f) * o.y + o.w); };
            s.Format = 0; s.samples = 64;

            // The texel view counts what the bake makes.
            int count; float share; var plan = Baker.Plan(s, out count, out share); Baker.Bake(s);
            Check(count == LightmapSettings.lightmaps.Length && plan.Count == 1 && Mathf.Abs(plan[0].detail - 4) < 0.01f && Mathf.Abs(plan[0].scale.x - r.lightmapScaleOffset.x * LightmapSettings.lightmaps[0].lightmapColor.width) < 0.01f, "the texel view shows what a bake gives (" + count + " lightmap, " + (plan.Count > 0 ? plan[0].detail : 0) + " texels per unit)");

            // A limit on the lightmaps lowers the detail until everything fits: two more floors would take a lightmap each.
            {
                var more = new[] { 5f, 10f }.Select(x => { var g = UnityEngine.Object.Instantiate(floor); g.transform.position = new Vector3(x, 0, 0); return g; }).ToArray();
                s.texelsPerUnit = 25; s.atlasSize = 128; Baker.Bake(s); int free = LightmapSettings.lightmaps.Length;
                s.maxLightmaps = 1; Baker.Plan(s, out count, out share); Baker.Bake(s);
                float got = r.lightmapScaleOffset.x * LightmapSettings.lightmaps[0].lightmapColor.width / 4;
                Check(free == 3 && LightmapSettings.lightmaps.Length == 1 && count == 1 && share < 1 && Mathf.Abs(got - 25 * share) < 0.01f && got > 12, "a limit on the lightmaps lowers the detail to fit (" + free + " to " + LightmapSettings.lightmaps.Length + ", " + got + " texels per unit instead of 25)");
                s.maxLightmaps = 0; s.atlasSize = 256; foreach (var g in more) UnityEngine.Object.DestroyImmediate(g);
            }
            s.texelsPerUnit = 20;
            // IES: a lamp that shines within 60 degrees of straight down, on the side of +x (90 degrees around) only, at half strength further than 30 degrees out.
            var lines = "IESNA:LM-63-2002\n[TEST] AnyBake\nTILT=NONE\n1 1000 1 5 5 1 2 0 0 0\n1 1 10\n0 30 31 60 61\n0 90 180 270 360\n";
            var profile = IesCookie.Read(lines + "100 0 0 0 0\n800 800 400 400 0\n100 0 0 0 0\n100 0 0 0 0\n100 0 0 0 0");
            var fold = IesCookie.Read("TILT=INCLUDE\n1\n2\n0 90\n1 1\n1 1000 1 2 2 1 2 0 0 0\n1 1 10\n0 90\n0 90\n10 10\n5 5"); // a quarter of the turn stands for all of it
            string refused = null; try { IesCookie.Read(lines + "100 0"); } catch (FormatException e) { refused = e.Message; }
            Func<float, float, Vector3> dir = (down, around) => new Vector3(Mathf.Sin(down) * Mathf.Sin(around), -Mathf.Cos(down), Mathf.Sin(down) * Mathf.Cos(around));
            float quarter = Mathf.PI / 2;
            Check(Mathf.Abs(profile.At(dir(0.4f, quarter)) - 1) < 0.01f && Mathf.Abs(profile.At(dir(0.8f, quarter)) - 0.5f) < 0.01f && profile.At(dir(0.8f, -quarter)) < 0.01f && profile.At(Vector3.up) == 0
                && Mathf.Abs(fold.At(dir(1, 3 * quarter)) - 0.5f) < 0.01f && Mathf.Abs(fold.At(dir(1, 2 * quarter)) - 1) < 0.01f && refused != null, "IES files are read, half and quarter turns filled in, a cut one refused (" + refused + ")");
            var lamp = NewLight("Lamp"); lamp.type = LightType.Point; lamp.lightmapBakeType = LightmapBakeType.Baked; lamp.range = 10; lamp.color = Color.white; lamp.shadows = LightShadows.None; lamp.transform.position = Vector3.up;
            bool cookies = EditorSettings.enableCookiesInLightmapper;
            try
            {
                EditorSettings.enableCookiesInLightmapper = true;
                var bare = Baker.Bake(s); float near = at(bare, 0.4f, 0).r, far = at(bare, 1, 0).r;
                foreach (bool forward in new[] { false, true })
                {
                    lamp.cookie = IesCookie.Draw(profile, forward); lamp.transform.rotation = forward ? Quaternion.LookRotation(Vector3.down, Vector3.forward) : Quaternion.identity;
                    var shaped = Baker.Bake(s);
                    // Pointed down, the lamp's own left and right are the floor's, and its up is +z.
                    float a = at(shaped, 0.4f, 0).r / near, b = at(shaped, 1, 0).r / far, c = at(shaped, -1, 0).r / far;
                    Check(Mathf.Abs(a - 1) < 0.06f && Mathf.Abs(b - 0.5f) < 0.06f && c < 0.03f, "an IES cookie shapes a baked lamp" + (forward ? " along its axis" : "") + " (" + a + ", " + b + ", other side " + c + ")");
                    UnityEngine.Object.DestroyImmediate(lamp.cookie);
                }
            }
            finally { EditorSettings.enableCookiesInLightmapper = cookies; }

            // Bakery's Light Filter: what goes through takes its picture's color; without one, the same panel blocks the light.
            lamp.cookie = null; lamp.transform.position = Vector3.up * 2; lamp.shadows = LightShadows.Hard;
            var bareMaps = Baker.Bake(s); Color open = at(bareMaps, 0.1f, 0.1f);
            var pane = GameObject.CreatePrimitive(PrimitiveType.Quad); pane.transform.eulerAngles = new Vector3(90, 0, 0); pane.transform.position = Vector3.up; pane.transform.localScale = Vector3.one * 3;
            pane.GetComponent<MeshRenderer>().scaleInLightmap = 0; GameObjectUtility.SetStaticEditorFlags(pane, StaticEditorFlags.ContributeGI); pane.GetComponent<MeshRenderer>().sharedMaterial = plain;
            var red = new Texture2D(1, 1, TextureFormat.RGBA32, false, true); red.SetPixel(0, 0, new Color(1, 0, 0)); red.Apply();
            var filter = BakeryImport.Filter;
            try
            {
                s.bakeryScene = true;
                BakeryImport.Filter = x => null; Color blocked = at(Baker.Bake(s), 0.1f, 0.1f);
                BakeryImport.Filter = x => x.gameObject == pane ? red : null; Color through = at(Baker.Bake(s), 0.1f, 0.1f);
                Check(open.r > 0.01f && blocked.r < 0.001f && Mathf.Abs(through.r / open.r - 1) < 0.1f && through.g < open.g * 0.02f, "Bakery's Light Filter colors the light (" + open + ", blocked " + blocked + ", filtered " + through + ")");
            }
            finally { BakeryImport.Filter = filter; }
            // A neon with Cast Shadows Off: it lights the floor, but not in a scene switched from Bakery, as there.
            UnityEngine.Object.DestroyImmediate(pane); lamp.enabled = false; s.bounces = 1;
            var neon = GameObject.CreatePrimitive(PrimitiveType.Cube); neon.transform.position = Vector3.up; var tube = neon.GetComponent<MeshRenderer>(); tube.scaleInLightmap = 0; GameObjectUtility.SetStaticEditorFlags(neon, StaticEditorFlags.ContributeGI);
            tube.sharedMaterial = new Material(plain) { globalIlluminationFlags = MaterialGlobalIlluminationFlags.BakedEmissive }; tube.sharedMaterial.EnableKeyword("_EMISSION"); tube.sharedMaterial.SetColor("_EmissionColor", Color.white);
            Color casts = at(Baker.Bake(s), 0.1f, 0.1f); tube.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; Color none = at(Baker.Bake(s), 0.1f, 0.1f);
            s.shadowlessGlow = 0.5f; Color half = at(Baker.Bake(s), 0.1f, 0.1f); s.emissionIntensity = 4; Color twice = at(Baker.Bake(s), 0.1f, 0.1f); s.emissionIntensity = 1; s.shadowlessGlow = 0; s.bakeryScene = false; Color plainScene = at(Baker.Bake(s), 0.1f, 0.1f);
            Check(casts.g > 0.05f && none.g < 0.001f && Mathf.Abs(plainScene.g / casts.g - 1) < 0.1f, "a glowing object without shadows lights nothing in a scene switched from Bakery only (" + casts.g + ", " + none.g + ", " + plainScene.g + ")");
            Check(Mathf.Abs(half.g / casts.g - 0.5f) < 0.05f && Mathf.Abs(twice.g / casts.g - 2) < 0.2f, "Shadowless Glow and Emission Intensity scale the light of glowing objects (" + half.g / casts.g + ", " + twice.g / casts.g + ")");
            UnityEngine.Object.DestroyImmediate(tube.sharedMaterial); UnityEngine.Object.DestroyImmediate(neon);
            Baker.Clear();
            RenderSettings.ambientMode = mode; RenderSettings.ambientLight = color; RenderSettings.defaultReflectionMode = reflections;
            cam.targetTexture = null; rt.Release(); UnityEngine.Object.DestroyImmediate(px);
        }

        // Hardware ray tracing for an editor on DirectX 11.
        internal static void SecondUnity()
        {
#if UNITY_2022_1_OR_NEWER
            if (SystemInfo.graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.Direct3D11 || RtWorker.Refused != null && RtWorker.Refused.StartsWith("no hardware")) return;
            if (SystemInfo.graphicsDeviceName == "Microsoft Basic Render Driver") { Debug.Log("AnyBake self-test: the second Unity is not tested without a graphics card (the ray tracing shader is too big for it)"); return; }
            Directory.CreateDirectory("Assets/AnyBakeTest");
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single); bool urp = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline;
            var mode = RenderSettings.ambientMode; var color = RenderSettings.ambientLight; RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat; RenderSettings.ambientLight = new Color(0.1f, 0.2f, 0.4f);
            Func<Vector3, Vector3, Material, MeshRenderer> box = (at, size, m) => { var g = GameObject.CreatePrimitive(PrimitiveType.Cube); g.transform.position = at; g.transform.localScale = size; GameObjectUtility.SetStaticEditorFlags(g, StaticEditorFlags.ContributeGI); var mr = g.GetComponent<MeshRenderer>(); mr.sharedMaterial = m; return mr; };
            Func<Color, Material> paint = c => { var m = new Material(Shader.Find(urp ? "Universal Render Pipeline/Lit" : "Standard")); m.SetColor(urp ? "_BaseColor" : "_Color", c); return m; };
            // A red wall, a glowing box and a screen full of holes: colors, light from surfaces and the any-hit shader all go through the second Unity.
            var floor = box(Vector3.zero, new Vector3(4, 0.1f, 4), paint(Color.white)); box(new Vector3(-2, 1, 0), new Vector3(0.1f, 2, 4), paint(Color.red));
            var glow = paint(Color.black); glow.EnableKeyword("_EMISSION"); glow.globalIlluminationFlags = MaterialGlobalIlluminationFlags.BakedEmissive; glow.SetColor("_EmissionColor", Color.green * 2); box(new Vector3(1.5f, 0.5f, -1.5f), Vector3.one * 0.4f, glow);
            var holes = new Texture2D(8, 8, TextureFormat.RGBA32, false); holes.SetPixels(Enumerable.Range(0, 64).Select(i => new Color(1, 1, 1, (i % 8 / 4 + i / 32) % 2)).ToArray()); holes.Apply();
            var screen = paint(Color.white); screen.SetTexture(urp ? "_BaseMap" : "_MainTex", holes); screen.EnableKeyword("_ALPHATEST_ON"); screen.SetFloat(urp ? "_AlphaClip" : "_Mode", 1); screen.SetFloat("_Cutoff", 0.5f); screen.SetOverrideTag("RenderType", "TransparentCutout"); screen.renderQueue = 2450;
            box(new Vector3(0.5f, 1, 1), new Vector3(1.5f, 0.05f, 1.5f), screen);
            var sun = NewLight("Sun"); sun.type = LightType.Directional; sun.lightmapBakeType = LightmapBakeType.Baked; sun.shadows = LightShadows.Soft; sun.color = Color.white; sun.intensity = 1; sun.transform.rotation = Quaternion.Euler(60, 30, 0);
            var probes = new GameObject("Probes").AddComponent<LightProbeGroup>(); probes.transform.position = Vector3.up; EditorSceneManager.SaveScene(scene, "Assets/AnyBakeTest/Second.unity");
            var s = new BakeSettings { texelsPerUnit = 16, atlasSize = 256, samples = 64, bounces = 2, denoise = false, monoSH = true, ambientOcclusion = true };
            try
            {
                RtWorker.Force = false; var soft = Baker.Bake(s)[0].GetPixels(); var probe = LightmapSettings.lightProbes.bakedProbes; string was = Baker.LastBackend;
                RtWorker.Force = true; var clock = System.Diagnostics.Stopwatch.StartNew(); var hard = Baker.Bake(s)[0].GetPixels(); var probe2 = LightmapSettings.lightProbes.bakedProbes;
                double all = 0, off = 0, tint = 0; for (int i = 0; i < soft.Length; i++) { Color d = hard[i] - soft[i]; all += soft[i].r + soft[i].g + soft[i].b; off += Mathf.Abs(d.r) + Mathf.Abs(d.g) + Mathf.Abs(d.b); tint += d.r + d.g + d.b; }
                float worst = 0; for (int i = 0; i < probe.Length; i++) for (int c = 0; c < 3; c++) worst = Mathf.Max(worst, Mathf.Abs(probe[i][c, 0] - probe2[i][c, 0]) / Mathf.Max(0.05f, Mathf.Abs(probe[i][c, 0])));
                Check(was == "software BVH" && Baker.LastBackend.Contains("DirectX 12") && all > 100 && off / all < 0.05 && Math.Abs(tint / all) < 0.01 && worst < 0.05f,
                    "on DirectX 11 a second Unity traces with the card's ray tracing, to the same light (" + Baker.LastBackend + ", texels off by " + off / all * 100 + "%, in all " + tint / all * 100 + "%, probes " + worst * 100 + "%, " + clock.Elapsed.TotalSeconds + " s)");
            }
            finally { RtWorker.Force = null; }
            Baker.Clear(); RenderSettings.ambientMode = mode; RenderSettings.ambientLight = color;
#endif
        }

        // A tube of ten sides with smooth normals: sunlight fades out around it as on a round one, instead of ending in steps where its flat sides turn away.
        internal static void RoundShapes()
        {
            Directory.CreateDirectory("Assets/AnyBakeTest");
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            const int sides = 10;
            var around = Enumerable.Range(0, sides + 1).Select(i => new Vector3(Mathf.Cos(i * 2 * Mathf.PI / sides), 0, Mathf.Sin(i * 2 * Mathf.PI / sides))).ToArray();
            var mesh = new Mesh { vertices = around.SelectMany(d => new[] { d, d + Vector3.up }).ToArray(), normals = around.SelectMany(d => new[] { d, d }).ToArray() };
            mesh.uv = mesh.uv2 = Enumerable.Range(0, sides + 1).SelectMany(i => new[] { new Vector2(i / (float)sides, 0), new Vector2(i / (float)sides, 1) }).ToArray();
            mesh.triangles = Enumerable.Range(0, sides).SelectMany(i => new[] { i * 2, i * 2 + 1, i * 2 + 2, i * 2 + 2, i * 2 + 1, i * 2 + 3 }).ToArray();
            var tube = new GameObject("Tube", typeof(MeshFilter), typeof(MeshRenderer)); tube.GetComponent<MeshFilter>().sharedMesh = mesh;
            GameObjectUtility.SetStaticEditorFlags(tube, StaticEditorFlags.ContributeGI);
            var r = tube.GetComponent<MeshRenderer>(); r.sharedMaterial = new Material(Shader.Find(UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline ? "Universal Render Pipeline/Lit" : "Standard"));
            var sun = NewLight("Sun"); sun.type = LightType.Directional; sun.lightmapBakeType = LightmapBakeType.Baked; sun.shadows = LightShadows.Hard; sun.color = Color.white; sun.intensity = 1;
            var to = new Vector3(Mathf.Cos(0.2f), 0, Mathf.Sin(0.2f)); sun.transform.rotation = Quaternion.LookRotation(-to);
            var mode = RenderSettings.ambientMode; var color = RenderSettings.ambientLight; RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat; RenderSettings.ambientLight = Color.black;
            EditorSceneManager.SaveScene(scene, "Assets/AnyBakeTest/Round.unity");
            foreach (bool hardware in new[] { true, false })
            {
                var maps = Baker.Bake(new BakeSettings { texelsPerUnit = 20, atlasSize = 256, samples = 16, bounces = 0, denoise = false, lightProbes = false, hardwareRT = hardware });
                float worst = 0; int at = 0; var o = r.lightmapScaleOffset;
                for (int i = 0; i < 200; i++)
                {
                    float x = (i + 0.5f) / 200 * sides; int side = (int)x;
                    var n = Vector3.Lerp(around[side], around[side + 1], x - side).normalized; // as the sides are shaded
                    float off = Mathf.Abs(maps[r.lightmapIndex].GetPixelBilinear(x / sides * o.x + o.z, 0.5f * o.y + o.w).r - Mathf.Max(0, Vector3.Dot(n, to)));
                    if (off > worst) { worst = off; at = i; }
                }
                Check(worst < 0.1f, "light fades around a tube of ten sides as on a round one (off by " + worst + " at most, at " + at + ", " + Baker.LastBackend + ")");
            }
            RenderSettings.ambientMode = mode; RenderSettings.ambientLight = color;
        }

        // A skinned mesh whose bone holds it 3 m from its rest pose: its shadow, its lightmap and its texels are those of the pose.
        internal static void Skins()
        {
            Directory.CreateDirectory("Assets/AnyBakeTest");
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var mode = RenderSettings.ambientMode; var color = RenderSettings.ambientLight; RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat; RenderSettings.ambientLight = Color.black;
            var floor = GameObject.CreatePrimitive(PrimitiveType.Quad); floor.transform.eulerAngles = new Vector3(90, 0, 0); floor.transform.localScale = Vector3.one * 10;
            GameObjectUtility.SetStaticEditorFlags(floor, StaticEditorFlags.ContributeGI);
            var quad = UnityEngine.Object.Instantiate(floor.GetComponent<MeshFilter>().sharedMesh); quad.uv2 = quad.uv;
            quad.bindposes = new[] { Matrix4x4.identity }; quad.boneWeights = Enumerable.Repeat(new BoneWeight { weight0 = 1 }, quad.vertexCount).ToArray();
            var body = new GameObject("Skin"); body.transform.position = Vector3.up; body.transform.eulerAngles = new Vector3(90, 0, 0); body.transform.localScale = Vector3.one * 2;
            var bone = new GameObject("Bone").transform; bone.SetParent(body.transform, false); bone.localPosition = new Vector3(1.5f, 0, 0);
            var skin = body.AddComponent<SkinnedMeshRenderer>(); skin.sharedMesh = quad; skin.bones = new[] { bone }; skin.rootBone = bone; skin.sharedMaterial = floor.GetComponent<MeshRenderer>().sharedMaterial;
            var sun = NewLight("Sun"); sun.type = LightType.Directional; sun.lightmapBakeType = LightmapBakeType.Baked; sun.shadows = LightShadows.Hard; sun.color = Color.white; sun.intensity = 1; sun.transform.eulerAngles = new Vector3(90, 0, 0);
            EditorSceneManager.SaveScene(scene, "Assets/AnyBakeTest/Skins.unity");
            var s = new BakeSettings { texelsPerUnit = 8, atlasSize = 256, samples = 1, bounces = 0, denoise = false, lightProbes = false };
            Func<Texture2D[], Renderer, float, float> read = (maps, r, x) => { var o = r.lightmapScaleOffset; return maps[r.lightmapIndex].GetPixelBilinear(x * o.x + o.z, 0.5f * o.y + o.w).r; };
            var ground = floor.GetComponent<MeshRenderer>();
            var moving = Baker.Bake(s);
            float full = read(moving, ground, 0.8f); // 1, in HDRP in its own unit
            bool left = skin.lightmapIndex < 0 && full > 0.1f; // not marked static: as any object that moves
            GameObjectUtility.SetStaticEditorFlags(body, StaticEditorFlags.ContributeGI);
            var still = Baker.Bake(s);
            float under = read(still, ground, 0.8f) / full, rest = read(still, ground, 0.5f) / full, top = read(still, skin, 0.5f) / full;
            Check(left && under < 0.02f && rest > 0.9f && top > 0.9f, "a skinned mesh marked Contribute GI is baked in its pose (shadow " + under + ", at its rest pose " + rest + ", its own lightmap " + top + ", moving one left out " + left + ")");
            // The same shape without bones, from a mesh scripts cannot read (as models are by default); then one an animation moves.
            var closed = UnityEngine.Object.Instantiate(quad); closed.bindposes = new Matrix4x4[0]; closed.boneWeights = new BoneWeight[0]; closed.UploadMeshData(true);
            skin.sharedMesh = closed; skin.bones = new Transform[0]; skin.rootBone = null; skin.localBounds = new Bounds(Vector3.zero, Vector3.one * 2);
            var loose = Baker.Bake(s); float right = read(loose, ground, 0.8f) / full, below = read(loose, ground, 0.5f) / full;
            Check(right > 0.9f && below < 0.02f && skin.lightmapIndex >= 0, "a skinned mesh without bones, not readable, is baked where it is drawn (" + right + ", " + below + ")");
            var moves = body.AddComponent<Animation>(); moves.clip = new AnimationClip { legacy = true };
            var animated = Baker.Bake(s);
            Check(skin.lightmapIndex < 0 && read(animated, ground, 0.5f) > full * 0.9f, "a skinned mesh that an animation moves is left out, static or not");
            UnityEngine.Object.DestroyImmediate(moves); skin.sharedMesh = quad; skin.bones = new[] { bone }; skin.rootBone = bone;
            int count; float share; var plan = Baker.Plan(s, out count, out share);
            Check(plan.Count == 2 && count == 1 && plan.Any(t => t.posed && Mathf.Abs(t.detail - 8) < 0.5f), "the texel view counts a skinned mesh");
            foreach (var t in plan) if (t.posed) UnityEngine.Object.DestroyImmediate(t.mesh);
            RenderSettings.ambientMode = mode; RenderSettings.ambientLight = color;
        }

        // Glowing frames and dark tiles, all of one lightmap: the tiles go in the holes of the frames, and keep their own light there.
        internal static void Shapes()
        {
            Directory.CreateDirectory("Assets/AnyBakeTest");
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var mode = RenderSettings.ambientMode; var color = RenderSettings.ambientLight; RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat; RenderSettings.ambientLight = Color.black;
            var sun = NewLight("Sun"); sun.type = LightType.Directional; sun.lightmapBakeType = LightmapBakeType.Baked; sun.color = Color.white; sun.intensity = 1; sun.transform.eulerAngles = new Vector3(90, 0, 0);
            Func<string, float, float, MeshRenderer> make = (name, side, hole) =>
            {
                // A square ring facing up, its lightmap UVs laid out as it is. Without a hole: a tile, facing down, in the dark.
                var corners = new[] { new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(0, 1) };
                var uv = corners.Concat(corners.Select(c => (c - Vector2.one * 0.5f) * hole + Vector2.one * 0.5f)).ToArray();
                var tris = new System.Collections.Generic.List<int>();
                for (int i = 0; i < 4; i++) { int n = (i + 1) % 4; tris.AddRange(new[] { i, i + 4, n, n, i + 4, n + 4 }); }
                var mesh = new Mesh { vertices = uv.Select(c => new Vector3((c.x - 0.5f) * side, 0, (c.y - 0.5f) * side)).ToArray(), uv = uv, uv2 = uv, triangles = hole > 0 ? tris.ToArray() : new[] { 0, 1, 2, 0, 2, 3 } };
                mesh.RecalculateNormals();
                var g = new GameObject(name, typeof(MeshFilter), typeof(MeshRenderer)); g.GetComponent<MeshFilter>().sharedMesh = mesh;
                var r = g.GetComponent<MeshRenderer>(); r.sharedMaterial = AssetDatabase.GetBuiltinExtraResource<Material>("Default-Diffuse.mat");
                GameObjectUtility.SetStaticEditorFlags(g, StaticEditorFlags.ContributeGI); return r;
            };
            var frames = Enumerable.Range(0, 2).Select(i => { var r = make("Frame", 12, 0.8f); r.transform.position = new Vector3(i * 40, 0, 0); return r; }).ToArray();
            var tiles = Enumerable.Range(0, 18).Select(i => { var r = make("Tile", 2, 0); r.transform.position = new Vector3(i * 40, 0, 40); return r; }).ToArray();
            EditorSceneManager.SaveScene(scene, "Assets/AnyBakeTest/Shapes.unity");
            var s = new BakeSettings { texelsPerUnit = 10, atlasSize = 256, samples = 16, bounces = 1, lightProbes = false };
            foreach (bool again in new[] { false, true })
            {
                // Then one frame alone, in the dark now: the tiles in its hole and the other frame keep their light.
                if (again) { frames[0].transform.eulerAngles = new Vector3(180, 0, 0); Baker.BakeSelected(s, new[] { frames[0].gameObject }); }
                else Baker.Bake(s);
                var maps = LightmapSettings.lightmaps.Select(m => m.lightmapColor).ToArray();
                Func<MeshRenderer, float, float, float> at = (r, u, v) =>
                {
                    var o = r.lightmapScaleOffset; var m = maps[r.lightmapIndex]; var target = RenderTexture.GetTemporary(m.width, m.height, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
                    Graphics.Blit(m, target); RenderTexture.active = target; var read = new Texture2D(m.width, m.height, TextureFormat.RGBAFloat, false, true); read.ReadPixels(new Rect(0, 0, m.width, m.height), 0, 0); RenderTexture.active = null; RenderTexture.ReleaseTemporary(target);
                    float light = read.GetPixelBilinear(u * o.x + o.z, v * o.y + o.w).r; UnityEngine.Object.DestroyImmediate(read); return light;
                };
                var edge = new[] { 0f, 0.05f, 0.5f, 0.95f, 1f };
                float dark = tiles.Max(r => edge.Max(u => edge.Max(v => at(r, u, v)))), lit = frames.Skip(again ? 1 : 0).Min(r => edge.Min(u => Mathf.Min(at(r, u, 0), at(r, u, 1)))), turned = at(frames[0], 0.5f, 0.05f);
                // As rectangles, the frames alone take 124 x 124 texels each, the tiles 24 x 24: more than 256 x 128 together.
                Check(maps.Length == 1 && maps[0].width == 256 && maps[0].height == 128 && dark < lit * 0.05f && lit > 0.2f && (!again || turned < lit * 0.05f),
                    (again ? "Selected Only leaves the objects in the holes of another alone" : "small objects go in the holes of bigger ones and keep their own light, in a lightmap half as high as wide")
                    + " (" + maps.Length + " of " + maps[0].width + " x " + maps[0].height + ", dark " + dark + ", lit " + lit + ", turned " + turned + ")");
            }
            RenderSettings.ambientMode = mode; RenderSettings.ambientLight = color;
        }

        // Four floors, two of them in groups of one name: these share a lightmap of the size asked, alone, and are lit as the others.
        internal static void Groups()
        {
            Directory.CreateDirectory("Assets/AnyBakeTest");
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var mode = RenderSettings.ambientMode; var color = RenderSettings.ambientLight; RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat; RenderSettings.ambientLight = Color.white * 0.5f;
            var floors = Enumerable.Range(0, 4).Select(i =>
            {
                var room = new GameObject("Room"); var g = GameObject.CreatePrimitive(PrimitiveType.Quad); g.transform.SetParent(room.transform, false);
                room.transform.position = new Vector3(i * 9, 0, 0); g.transform.eulerAngles = new Vector3(90, 0, 0); g.transform.localScale = Vector3.one * 4;
                GameObjectUtility.SetStaticEditorFlags(g, StaticEditorFlags.ContributeGI); return g.GetComponent<MeshRenderer>();
            }).ToArray();
            var sun = NewLight("Sun"); sun.type = LightType.Directional; sun.lightmapBakeType = LightmapBakeType.Baked; sun.color = Color.white; sun.intensity = 1; sun.transform.eulerAngles = new Vector3(60, 0, 0);
            EditorSceneManager.SaveScene(scene, "Assets/AnyBakeTest/Groups.unity");
            var s = new BakeSettings { texelsPerUnit = 16, atlasSize = 256, samples = 16, bounces = 1, denoise = false, lightProbes = false };
            Baker.Bake(s);
            bool together = floors.All(r => r.lightmapIndex == floors[0].lightmapIndex);
            foreach (int i in new[] { 1, 3 }) { var g = floors[i].transform.parent.gameObject.AddComponent<AnyBakeLightmapGroup>(); g.group = "Upstairs"; g.lightmapSize = AnyBakeLightmapGroup.Size._64; g.mostLightmaps = 1; }
            var maps = Baker.Bake(s);
            bool apart = floors[0].lightmapIndex == floors[2].lightmapIndex && floors[1].lightmapIndex == floors[3].lightmapIndex && floors[0].lightmapIndex != floors[1].lightmapIndex && maps.Length == 2;
            var light = floors.Select(r => { var o = r.lightmapScaleOffset; return maps[r.lightmapIndex].GetPixelBilinear(0.5f * o.x + o.z, 0.5f * o.y + o.w).r; }).ToArray();
            int size = maps[floors[1].lightmapIndex].width;
            int count; float share; Baker.Plan(s, out count, out share);
            Check(together && apart && size == 64 && light.Max() - light.Min() < light.Max() * 0.03f && light[0] > 0.1f && count == 2 && share < 0.6f, "a lightmap group gets lightmaps of its own, of its size (" + together + ", " + apart + ", " + size + "px, light " + string.Join(" ", light) + ", planned " + count + ", detail " + share + ")");
            foreach (int i in new[] { 1, 3 }) floors[i].GetComponentInParent<AnyBakeLightmapGroup>().group = "";
            maps = Baker.Bake(s);
            Check(maps.Length == 3 && floors[1].lightmapIndex != floors[3].lightmapIndex, "lightmap groups without a name share with nobody");
            var ran = floors[1].lightmapScaleOffset; Baker.BakeSelected(s, new[] { floors[1].gameObject });
            Check(floors[1].lightmapScaleOffset == ran && maps.Length == 3, "an object of a group bakes again in its place");
            RenderSettings.ambientMode = mode; RenderSettings.ambientLight = color;
        }

        // A volume turned by 30 degrees reads, everywhere in it, like one along the axes; only what is in its turned box is inside.
        internal static void TurnedVolume()
        {
            Directory.CreateDirectory("Assets/AnyBakeTest");
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var mode = RenderSettings.ambientMode; var color = RenderSettings.ambientLight; RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat; RenderSettings.ambientLight = Color.black;
            var floor = GameObject.CreatePrimitive(PrimitiveType.Quad); floor.transform.eulerAngles = new Vector3(90, 0, 0); floor.transform.localScale = Vector3.one * 12; GameObjectUtility.SetStaticEditorFlags(floor, StaticEditorFlags.ContributeGI);
            var lamp = NewLight("Lamp"); lamp.type = LightType.Point; lamp.lightmapBakeType = LightmapBakeType.Baked; lamp.range = 12; lamp.color = Color.white; lamp.intensity = 4; lamp.shadows = LightShadows.None; lamp.transform.position = new Vector3(3, 4, 2);
            var v = new GameObject("Volume").AddComponent<AnyBakeVolume>(); v.transform.position = new Vector3(0.5f, 1, 0.3f); v.size = new Vector3(8, 2, 3); v.voxelsPerUnit = 3;
            EditorSceneManager.SaveScene(scene, "Assets/AnyBakeTest/Turned.unity");
            var mat = new Material(Shader.Find("Hidden/AnyBake/VolumeProbe")); var held = new Material(Shader.Find("Hidden/AnyBake/VolumeProbeMaterial"));
            var one = new RenderTexture(1, 1, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear); var px = new Texture2D(1, 1, TextureFormat.RGBAFloat, false, true);
            Func<Material, float[]> read = m => new[] { -3f, -1.5f, 0, 1.5f, 3f }.SelectMany(along => new[] { -0.8f, 0.8f }.SelectMany(across => new[] { Vector3.up, Vector3.right, Vector3.back }.Select(n =>
            {
                m.SetVector("_Pos", new Vector3(0.5f, 1.2f, 0.3f) + Quaternion.Euler(0, 30, 0) * new Vector3(along, 0, across)); m.SetVector("_Nrm", n);
                Graphics.Blit(null, one, m); RenderTexture.active = one; px.ReadPixels(new Rect(0, 0, 1, 1), 0, 0); px.Apply(); RenderTexture.active = null;
                return px.GetPixel(0, 0).r;
            }))).ToArray();
            var s = new BakeSettings { texelsPerUnit = 2, atlasSize = 256, samples = 64, bounces = 0, denoise = false, lightProbes = false };
            v.size = new Vector3(8, 2, 8); Baker.Bake(s); var straight = read(mat);
            v.size = new Vector3(8, 2, 3); v.transform.eulerAngles = new Vector3(0, 30, 0); v.rotateAroundY = true; Baker.Bake(s); var turned = read(mat);
            var holder = GameObject.CreatePrimitive(PrimitiveType.Cube); holder.transform.position = v.transform.position; holder.GetComponent<MeshRenderer>().sharedMaterial = held;
            Baker.AssignVolumeToMaterials(v, false); Shader.SetGlobalTexture("_Volume0", null); Shader.SetGlobalVector("_GlobalVolumeInvSize", Vector4.zero); var own = read(held);
            float worst = Enumerable.Range(0, straight.Length).Max(i => Mathf.Abs(straight[i] - turned[i])), most = straight.Max(), apart = Enumerable.Range(0, own.Length).Max(i => Mathf.Abs(own[i] - turned[i]));
            var end = v.transform.position + Quaternion.Euler(0, 30, 0) * new Vector3(3.8f, 0, 0);
            Check(most > 0.01f && worst < most * 0.05f && apart < most * 0.001f, "a turned volume reads like one along the axes (off by " + worst + " at most, of " + most + ", from a material " + apart + ")");
            Check(v.Contains(end) && !v.Contains(v.transform.position + new Vector3(3.8f, 0, 0)), "only what is in a turned volume's own box is inside");
            foreach (var o in new UnityEngine.Object[] { mat, held, px }) UnityEngine.Object.DestroyImmediate(o); one.Release();
            RenderSettings.ambientMode = mode; RenderSettings.ambientLight = color;
        }

        // Light probes moved and added after a bake: placed without Unity's bake, they light every place as those it places.
        internal static void MovedProbes()
        {
            Directory.CreateDirectory("Assets/AnyBakeTest");
            var random = new System.Random(3); Func<float> r = () => (float)random.NextDouble();
            var flat = Enumerable.Range(0, 30).Select(i => new Vector3(i % 5 * 2, 0, i / 5 * 2)); // its open cells have parallel sides
            var wanted = flat.Concat(Enumerable.Range(0, 25).Select(i => new Vector3(r() * 8, 1 + r() * 3, r() * 10))).ToArray();
            var spots = Enumerable.Range(0, 1000).Select(i => new Vector3(4, 2, 5) + Vector3.Scale(new Vector3(8, 4, 10), new Vector3(r() - 0.5f, r() - 0.5f, r() - 0.5f)) * (i % 3 == 0 ? 2 : 1)).ToArray();
            Func<LightProbes, float[]> read = set =>
            {
                set.bakedProbes = set.positions.Select(q => { var one = new UnityEngine.Rendering.SphericalHarmonicsL2(); one.AddAmbientLight(Color.white * (3 + Mathf.Sin(q.x) + Mathf.Cos(q.y + q.z))); return one; }).ToArray();
                return spots.Select(q => { UnityEngine.Rendering.SphericalHarmonicsL2 there; LightProbes.GetInterpolatedProbe(q, null, out there); return there[0, 0]; }).ToArray();
            };
            Func<Vector3[], LightProbeGroup> start = places =>
            {
                var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                var cube = GameObject.CreatePrimitive(PrimitiveType.Cube); cube.transform.position = Vector3.down * 3; GameObjectUtility.SetStaticEditorFlags(cube, StaticEditorFlags.ContributeGI);
                var group = new GameObject("Probes").AddComponent<LightProbeGroup>(); group.probePositions = places;
                EditorSceneManager.SaveScene(scene, "Assets/AnyBakeTest/Moved.unity"); AssetDatabase.DeleteAsset("Assets/AnyBakeTest/Moved");
                return group;
            };
            var s = new BakeSettings { texelsPerUnit = 1, atlasSize = 256, samples = 1, bounces = 0, probeDirections = 16 };
            start(wanted);
            // Unity's first bake, for the probes alone, does not see the objects, and they come out of it as they were.
            var source = GameObject.CreatePrimitive(PrimitiveType.Cube); GameObjectUtility.SetStaticEditorFlags(source, StaticEditorFlags.ContributeGI);
            var mirror = new GameObject("Mirror").AddComponent<ReflectionProbe>(); mirror.resolution = 16; mirror.transform.parent = source.transform;
            var prefab = PrefabUtility.SaveAsPrefabAsset(source, "Assets/AnyBakeTest/Moved.prefab"); source.GetComponent<Renderer>().enabled = false;
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab); instance.transform.position = Vector3.down * 6;
            int unityMaps = -1; Action look = () => unityMaps = LightmapSettings.lightmaps.Length; Lightmapping.bakeCompleted += look;
            try { Baker.Bake(s); } finally { Lightmapping.bakeCompleted -= look; }
            EditorSceneManager.SaveScene(EditorSceneManager.GetActiveScene());
            bool overridden = PrefabUtility.GetPropertyModifications(instance).Any(m => m.propertyPath == "m_Enabled");
            if (!UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline || LightmapSettings.lightProbes && LightmapSettings.lightProbes.count > 0)
                Check(unityMaps == 0 && instance.GetComponent<Renderer>().enabled && instance.GetComponentInChildren<ReflectionProbe>().enabled && !overridden && !source.GetComponent<Renderer>().enabled && GameObject.Find("Cube").GetComponent<Renderer>().lightmapIndex >= 0,
                    "light probes are placed without the scene's objects, which stay as they were (" + unityMaps + " lightmaps by Unity, " + overridden + ")");
            if (UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline && (!LightmapSettings.lightProbes || LightmapSettings.lightProbes.count == 0)) return; // the project uses Adaptive Probe Volumes
            var byUnity = LightmapSettings.lightProbes; var placed = byUnity.positions; int cells = byUnity.cellCount; var right = read(byUnity);
            bool again = Baker.ProbesMoved(placed, wanted);
            var moved = start(new[] { 0, 1, 2, 3, 4, 5, 6, 7 }.Select(i => new Vector3(i & 1, i >> 1 & 1, i >> 2) * 3).ToArray());
            var more = new GameObject("More").AddComponent<LightProbeGroup>(); more.probePositions = new[] { Vector3.one * 5 }; Baker.Bake(s); // Unity keeps each group's probes apart
            int bakes = 0; Action count = () => bakes++; Lightmapping.bakeCompleted += count;
            moved.probePositions = placed.Take(20).ToArray(); more.probePositions = placed.Skip(20).ToArray(); Baker.Bake(s); Lightmapping.bakeCompleted -= count;
            var ours = LightmapSettings.lightProbes; int made = ours.cellCount; var light = read(ours);
            EditorSceneManager.SaveScene(EditorSceneManager.GetActiveScene()); EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single); EditorUtility.UnloadUnusedAssetsImmediate(true);
            EditorSceneManager.OpenScene("Assets/AnyBakeTest/Moved.unity"); var kept = LightmapSettings.lightProbes;
            var off = right.Zip(light, (a, b) => Mathf.Abs(a - b)).OrderBy(x => x).ToArray();
            Check(bakes == 0 && made == cells && off[990] < 0.001f && kept && kept.count == placed.Length && kept.cellCount == cells, "moved and added light probes are placed without Unity's bake, as it places them (" + bakes + " bakes, " + made + " cells of " + cells + ", off by " + off[990] + ", reopened " + (kept ? kept.cellCount : 0) + ")");
            UnityEngine.Object.DestroyImmediate(GameObject.Find("More"));
            // Moved, then canceled: the last bake stays on show. And a copy of the scene, which uses the same lighting data, leaves it alone.
            var cube2 = GameObject.Find("Cube").GetComponent<Renderer>(); Func<string> shown = () => cube2.lightmapIndex < 0 ? "none" : AssetDatabase.GetAssetPath(LightmapSettings.lightmaps[cube2.lightmapIndex].lightmapColor) + cube2.lightmapScaleOffset;
            var was = shown(); var probes = UnityEngine.Object.FindObjectOfType<LightProbeGroup>(); probes.probePositions = flat.Concat(new[] { Vector3.up * 2, Vector3.up * 2 }).ToArray();
            Baker.CancelNow = true; try { Baker.Bake(s); } catch (OperationCanceledException) { } finally { Baker.CancelNow = false; }
            int placedNow = LightmapSettings.lightProbes.count; Lightmapping.bakeCompleted += count; Baker.Bake(s); Lightmapping.bakeCompleted -= count;
            Check(was != "none" && was == shown() && placedNow == 31 && bakes == 0, "a canceled bake that placed light probes leaves the last lightmaps on show (" + was + ", " + shown() + ", " + placedNow + " probes)");
            EditorSceneManager.SaveScene(EditorSceneManager.GetActiveScene()); AssetDatabase.CopyAsset("Assets/AnyBakeTest/Moved.unity", "Assets/AnyBakeTest/MovedCopy.unity");
            EditorSceneManager.OpenScene("Assets/AnyBakeTest/MovedCopy.unity"); UnityEngine.Object.FindObjectOfType<LightProbeGroup>().probePositions = placed; Baker.Bake(s); int copied = LightmapSettings.lightProbes.count;
            EditorSceneManager.SaveScene(EditorSceneManager.GetActiveScene()); EditorSceneManager.OpenScene("Assets/AnyBakeTest/Moved.unity");
            Check(copied == placed.Length && LightmapSettings.lightProbes.count == 31, "moving the light probes of a copied scene leaves the first one's alone (" + copied + ", " + LightmapSettings.lightProbes.count + ")");
            var both = EditorSceneManager.OpenScene("Assets/AnyBakeTest/MovedCopy.unity", OpenSceneMode.Additive); LightProbes.Tetrahedralize(); int together = LightmapSettings.lightProbes.count;
            EditorSceneManager.CloseScene(both, true); LightProbes.Tetrahedralize(); int alone = LightmapSettings.lightProbes.count;
            Check(together > 31 && alone == 31, "placed light probes join those of a scene opened beside, and part from them (" + together + ", " + alone + ")");
            Check(!again, "light probes Unity shifts a little when it places them do not count as moved");
        }

        // Two pieces of floor side by side, one turned: along the edge they share, the lightmap and the direction map must read the same through both.
        internal static void Joints()
        {
            Directory.CreateDirectory("Assets/AnyBakeTest");
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var mode = RenderSettings.ambientMode; var color = RenderSettings.ambientLight; RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat; RenderSettings.ambientLight = Color.white * 0.5f;
            var pieces = new[] { 0f, 1f }.Select(x =>
            {
                var g = GameObject.CreatePrimitive(PrimitiveType.Quad); g.transform.position = new Vector3(x, 0, 0); g.transform.eulerAngles = new Vector3(90, x * 90, 0);
                GameObjectUtility.SetStaticEditorFlags(g, StaticEditorFlags.ContributeGI); return g.GetComponent<MeshRenderer>();
            }).ToArray();
            var lamp = NewLight("Lamp"); lamp.type = LightType.Point; lamp.lightmapBakeType = LightmapBakeType.Baked; lamp.range = 5; lamp.color = Color.white; lamp.shadows = LightShadows.None; lamp.transform.position = new Vector3(0.6f, 0.4f, 0.1f);
            EditorSceneManager.SaveScene(scene, "Assets/AnyBakeTest/Joints.unity");
            var s = new BakeSettings { texelsPerUnit = 8, atlasSize = 256, samples = 64, bounces = 1, denoise = false, lightProbes = false }; s.Format = 2;
            Func<Vector2> gaps = () =>
            {
                var light = Baker.Bake(s)[0]; var dir = new Texture2D(2, 2, TextureFormat.RGBA32, false, true); dir.LoadImage(File.ReadAllBytes(Baker.OutputFolder(scene) + "/Lightmap-0_dir.png"));
                var sum = Vector2.zero;
                for (float z = -0.45f; z < 0.46f; z += 0.05f)
                {
                    var seen = pieces.Select(r =>
                    {
                        Vector2 at = (Vector2)r.transform.InverseTransformPoint(new Vector3(0.5f, 0, z)) + Vector2.one / 2; var o = r.lightmapScaleOffset;
                        at = new Vector2(at.x * o.x + o.z, at.y * o.y + o.w) - Vector2.one * 0.5f / light.width; // read like the GPU
                        return new[] { light.GetPixelBilinear(at.x, at.y), dir.GetPixelBilinear(at.x, at.y) };
                    }).ToArray();
                    sum += new Vector2(Mathf.Abs(seen[0][0].r - seen[1][0].r), Mathf.Abs(seen[0][1].r - seen[1][1].r));
                }
                UnityEngine.Object.DestroyImmediate(dir); return sum;
            };
            s.fixSeams = false; var off = gaps(); s.fixSeams = true; var on = gaps();
            Check(on.x < off.x * 0.3f && on.y < off.y * 0.4f, "two objects side by side read the same light and direction where they meet (light " + off.x + " -> " + on.x + ", direction " + off.y + " -> " + on.y + ")");
            RenderSettings.ambientMode = mode; RenderSettings.ambientLight = color;
        }

        public static void Run()
        {
            try
            {
                failed = 0;
                if (!Baker.Hdrp) { WallFoot(); LampRings(); RoundShapes(); Joints(); OwnShaders(); SecondUnity(); } // HDRP has no flat sky, and other units
                Skins(); Groups(); Shapes(); TurnedVolume(); MovedProbes();
                var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                Directory.CreateDirectory("Assets/AnyBakeTest");

                // Shadowmask channels: five overlapping suns take 0-3 then none; two far apart points share one.
                {
                    Func<LightType, Vector3, Light> mixed = (t, p) =>
                    {
                        var l = NewLight("Mixed");
                        l.type = t; l.transform.position = p; l.range = 5; l.shadows = LightShadows.Hard; l.lightmapBakeType = LightmapBakeType.Mixed;
                        return l;
                    };
                    var ls = new System.Collections.Generic.List<Light>();
                    for (int i = 0; i < 5; i++) ls.Add(mixed(LightType.Directional, Vector3.zero));
                    var ch = Baker.ShadowmaskChannels(ls, MixedLightingMode.Shadowmask);
                    Check(ch[ls[0]] == 0 && ch[ls[3]] == 3 && ch[ls[4]] == -1, "shadowmask channels for overlapping lights");
                    foreach (var l in ls) UnityEngine.Object.DestroyImmediate(l.gameObject);
                    ls = new System.Collections.Generic.List<Light> { mixed(LightType.Point, Vector3.zero), mixed(LightType.Point, new Vector3(100, 0, 0)) };
                    ch = Baker.ShadowmaskChannels(ls, MixedLightingMode.Shadowmask);
                    Check(ch[ls[0]] == 0 && ch[ls[1]] == 0, "far apart lights share a shadowmask channel");
                    foreach (var l in ls) UnityEngine.Object.DestroyImmediate(l.gameObject);
                    // As measured on Unity's bake: spots 4 m apart pointing down share a channel (their range spheres overlap,
                    // their cones do not), spots facing each other do not; area lights reach their whole range sphere.
                    Func<LightType, Vector3, Vector3, Light> aimed = (t, p, e) => { var l = mixed(t, p); l.transform.eulerAngles = e; l.spotAngle = 30; return l; };
                    Vector3 down = new Vector3(90, 0, 0), toX = new Vector3(0, 90, 0), toMinusX = new Vector3(0, -90, 0);
                    foreach (var c in new[] { (LightType.Spot, down, down, 4f, true), (LightType.Spot, toX, toMinusX, 4f, false),
                        (LightType.Rectangle, toMinusX, toX, 2f, false), (LightType.Rectangle, down, down, 20f, true), (LightType.Rectangle, down, down, 13.5f, true) })
                    {
                        if (c.Item1 == LightType.Rectangle && UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline && !Baker.Hdrp) continue; // URP bakes area lights fully
                        ls = new System.Collections.Generic.List<Light> { aimed(c.Item1, new Vector3(-c.Item4 / 2, 3, 0), c.Item2), aimed(c.Item1, new Vector3(c.Item4 / 2, 3, 0), c.Item3) };
                        if (c.Item1 == LightType.Rectangle) foreach (var l in ls) l.areaSize = Vector2.one * 2; // reach 5 + 1.41 each
                        ch = Baker.ShadowmaskChannels(ls, MixedLightingMode.Shadowmask);
                        Check((ch[ls[1]] == ch[ls[0]]) == c.Item5, "shadowmask channels follow Unity's light bounds (" + c.Item1 + " " + c.Item4 + " m: " + ch[ls[0]] + ", " + ch[ls[1]] + ")");
                        foreach (var l in ls) UnityEngine.Object.DestroyImmediate(l.gameObject);
                    }
                }

                // An object flattened to nothing along an axis keeps valid normals (they baked as NaN), others get the usual ones.
                {
                    Vector3 flat = Baker.NormalMatrix(Matrix4x4.TRS(Vector3.one, Quaternion.Euler(90, 0, 0), new Vector3(4, 4, 0))).MultiplyVector(Vector3.back).normalized;
                    var skewed = Matrix4x4.TRS(Vector3.one, Quaternion.Euler(20, 30, 0), new Vector3(1, 2, -3));
                    Check((flat - Vector3.up).magnitude < 1e-4f && (Baker.NormalMatrix(skewed).GetColumn(1) - skewed.inverse.transpose.GetColumn(1)).magnitude < 1e-5f, "a flattened object keeps its normals (" + flat + ")");
                }

                {
                    var t = new Texture2D(256, 256, TextureFormat.BC7, true);
                    Check(Mathf.Abs((float)Baker.TextureBytes(t) - 87408) < 100, "texture memory counts blocks and mipmaps (" + Baker.TextureBytes(t) + ")");
                    UnityEngine.Object.DestroyImmediate(t);
                }

                // Triangle tree: 4096 clusters of triangles that shrink towards a corner used to make it deeper than the path tracer's stack.
                {
                    var soup = new System.Collections.Generic.List<Vector3>();
                    for (int c = 0; c < 4096; c++) for (int i = 0; i < 40; i++) { float z = Mathf.Pow(0.11f, i); for (int k = 0; k < 3; k++) soup.Add(new Vector3(c * 3 + (k == 1 ? z : 0), k == 2 ? z : 0, z)); }
                    int[] slots; var tree = Bvh.Build(soup, out slots);
                    var depth = new int[tree.Length]; int held = 0;
                    var todo = new System.Collections.Generic.Stack<int>(); todo.Push(0);
                    while (todo.Count > 0)
                    {
                        int i = todo.Pop();
                        for (int k = 0; k < 4; k++)
                        {
                            int child = tree[i].child[k];
                            if (child < 0) held += (~child & 3) + 1;
                            else if (child > 0) { depth[child] = depth[i] + 1; todo.Push(child); }
                        }
                    }
                    Check((depth.Max() + 1) * 3 <= 64 && held == soup.Count / 3 && slots.Distinct().Count() == held, "the triangle tree fits the path tracer's stack and holds every triangle (" + depth.Max() + " levels of 4, " + held + " triangles)");
                }
                {
                    // Denoiser: two rooms on one chart, one 75 times brighter, a wall in between. Neither may change the other's light.
                    var rooms = new float[128 * 128 * 4];
                    var dice = new System.Random(1);
                    for (int i = 0; i < 128 * 128; i++)
                    {
                        int x = i % 128;
                        for (int c = 0; c < 3; c++) rooms[i * 4 + c] = x >= 60 && x < 68 ? 0 : (x < 60 ? 75 : 1) * (float)(0.5 + dice.NextDouble());
                        rooms[i * 4 + 3] = x >= 60 && x < 68 ? -1 : 1;
                    }
                    string unusable;
                    if (Oidn.Denoise(rooms, 128, 128, out unusable))
                    {
                        float worst = 0;
                        for (int i = 0; i < 128 * 128; i++)
                            if (rooms[i * 4 + 3] > 0) worst = Mathf.Max(worst, Mathf.Abs(rooms[i * 4 + 1] / (i % 128 < 60 ? 75 : 1) - 1));
                        Check(worst < 0.2f, "denoiser keeps a dark room next to a bright one clean (off by " + worst + " at most)");
                    }
                    // Extra samples: 32 x 32 texels of noise, as many smooth ones, some as good as black, the rest empty.
                    var sums = new Vector4[256 * 256];
                    for (int i = 0; i < 32 * 112; i++)
                    {
                        int x = i % 112;
                        if (x >= 64 && x < 80) continue;
                        float lit = x >= 64 ? 1e-5f * (x % 2) : x >= 32 ? 1 : 2 * (x % 2);
                        sums[i / 112 * 256 + x] = new Vector4(lit * 64, lit * 64, lit * 64, 64);
                    }
                    for (int i = 0; i < 16 * 16; i++) // a dark noisy surface and a bright smooth one in the same block
                    {
                        int x = i % 16;
                        float lit = x < 6 ? 0.1f * (x % 2) : 50;
                        if (x != 6 && x != 7) sums[(i / 16 + 128) * 256 + x] = new Vector4(lit * 64, lit * 64, lit * 64, 64);
                    }
                    double spare = 1000;
                    int most;
                    var quota = Baker.Quota(sums, 256, 64, ref spare, out most);
                    Check(most >= 64 * 8 && quota.Count(q => q == most) == 5 && quota[0] == most && quota[128] == most && quota.Count(q => q == 64) == quota.Length - 5 && spare < 1000, "extra samples go to noise only, even next to a bright surface, not to empty or black parts (" + most + ", " + spare + " spare)");
                    double one = Baker.Spare(new[] { 4096 }, 256), fine = Baker.Spare(new[] { 4096 }, 1024), many = Baker.Spare(Enumerable.Repeat(2048, 27).ToArray(), 256);
                    Check(one == 16384 && fine == 4096 && many == 65536, "the reserve of extra samples goes with the size of the bake (" + one + ", " + fine + ", " + many + ")");
                    float android = Baker.EncodingLimit(BuildTarget.Android);
                    Check(android > 4 && (android < 5 || android > 34), "the brightest value the lightmap encoding keeps on Android is known (" + android + ")");
                }

                // Vertex colors in a shader's META pass: times the color, times its linear value, or not used.
                foreach (var c in new[] { ("i.color.rgb", 1f), ("pow(i.color.rgb, 2.2)", 2.2f), ("0.7", 0f) })
                {
                    var shader = ShaderUtil.CreateShaderAsset("Shader \"Hidden/AnyBakeTest\" { SubShader { Pass { Tags { \"LightMode\" = \"Meta\" } Cull Off CGPROGRAM\n#pragma vertex vert\n#pragma fragment frag\n#include \"UnityCG.cginc\"\n"
                        + "struct v2f { float4 pos : SV_POSITION; float4 color : COLOR; }; v2f vert(float4 v : POSITION, float4 color : COLOR) { v2f o; o.pos = mul(UNITY_MATRIX_VP, float4(v.xyz, 1)); o.color = color; return o; }\n"
                        + "float4 frag(v2f i) : SV_Target { return float4((float3)(" + c.Item1 + "), 1); }\nENDCG } } }", false);
                    var mat = new Material(shader);
                    float power = Baker.VertexColorPower(mat);
                    Check(power == c.Item2, "vertex colors of a META pass are found (" + c.Item1 + ": " + power + ")");
                    UnityEngine.Object.DestroyImmediate(mat); UnityEngine.Object.DestroyImmediate(shader);
                }

                // Light grid: far from the origin, every point finds each light whose range reaches it, directional ones always.
                {
                    var rnd = new System.Random(1); Func<float, float> r = m => (float)rnd.NextDouble() * m;
                    var data = new System.Collections.Generic.List<Vector4>();
                    for (int i = 0; i < 60; i++)
                    {
                        var v = new Vector4[7];
                        v[0] = i == 5 ? new Vector4(0, 1, 0, 0) : new Vector4(3000 + r(40), r(6), -20 + r(40), i % 5 == 0 ? 3 : 1);
                        v[1].w = i == 7 ? 500 : 0.5f + r(12); // light 7 reaches everything
                        data.AddRange(v);
                    }
                    int[] cells; uint[] ids;
                    var g = Baker.LightGrid(data, out cells, out ids);
                    int missed = 0, listed = 0, tries = 2000;
                    for (int k = 0; k < tries; k++)
                    {
                        var p = new Vector3(3000 + r(40), r(6), -20 + r(40));
                        var c = Vector3Int.FloorToInt(p * g.x);
                        var found = new System.Collections.Generic.HashSet<uint>(ids.Skip(1).Take((int)ids[0]));
                        for (int s = 0; s < cells.Length; s += 4) // the hash is checked by the bakes below
                            if (cells[s + 3] != 0 && cells[s] == c.x && cells[s + 1] == c.y && cells[s + 2] == c.z) found.UnionWith(ids.Skip(cells[s + 3] + 1).Take((int)ids[cells[s + 3]]));
                        listed += found.Count;
                        for (int i = 0; i < 60; i++) if ((data[i * 7].w == 0 || ((Vector3)data[i * 7] - p).magnitude <= data[i * 7 + 1].w) && !found.Contains((uint)i)) missed++;
                    }
                    Check(g.x > 0 && missed == 0 && listed < tries * 30, "the light grid finds every light in range (" + missed + " missed, " + listed / (float)tries + " of 60 looked at)");
                }

                // Emitters: a 1x1 glowing cube is found by nobody; the same cube with its UVs squeezed into a sliver is.
                {
                    var glow = new Material(Shader.Find("Standard"));
                    glow.SetColor("_EmissionColor", Color.white); glow.EnableKeyword("_EMISSION"); glow.globalIlluminationFlags = MaterialGlobalIlluminationFlags.BakedEmissive;
                    var big = GameObject.CreatePrimitive(PrimitiveType.Cube); var thin = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    var squeezed = UnityEngine.Object.Instantiate(thin.GetComponent<MeshFilter>().sharedMesh);
                    squeezed.uv2 = null; squeezed.uv = squeezed.uv.Select(t => new Vector2(t.x, t.y * 0.0001f)).ToArray();
                    thin.GetComponent<MeshFilter>().sharedMesh = squeezed;
                    foreach (var g in new[] { big, thin }) { g.GetComponent<MeshRenderer>().sharedMaterial = glow; GameObjectUtility.SetStaticEditorFlags(g, StaticEditorFlags.ContributeGI); }
                    var tiny = Baker.TinyEmitters(10);
                    Check(tiny.Contains(thin.GetComponent<MeshRenderer>()) && !tiny.Contains(big.GetComponent<MeshRenderer>()), "emitters thinner than a lightmap texel are flagged");
                    UnityEngine.Object.DestroyImmediate(big); UnityEngine.Object.DestroyImmediate(thin);
                }

                // 10x10 floor with a known mapping: u = x/10 + 0.5, v = z/10 + 0.5.
                var uv = new[] { new Vector2(0, 0), new Vector2(0, 1), new Vector2(1, 1), new Vector2(1, 0) };
                var mesh = new Mesh
                {
                    vertices = new[] { new Vector3(-5, 0, -5), new Vector3(-5, 0, 5), new Vector3(5, 0, 5), new Vector3(5, 0, -5) },
                    normals = new[] { Vector3.up, Vector3.up, Vector3.up, Vector3.up },
                    uv = uv, uv2 = uv, triangles = new[] { 0, 1, 2, 0, 2, 3 }
                };
                var white = new Material(Shader.Find("Standard")) { color = Color.white };
                var floor = new GameObject("Floor", typeof(MeshFilter), typeof(MeshRenderer));
                floor.GetComponent<MeshFilter>().sharedMesh = mesh;
                var floorR = floor.GetComponent<MeshRenderer>();
                floorR.sharedMaterial = white;
                var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
                cube.transform.position = new Vector3(3, 0.5f, 2);
                cube.GetComponent<MeshRenderer>().sharedMaterial = white;
                // Two quads side by side (shared edge at x = 22) whose lightmap charts are apart and turned: a UV seam.
                var seamMesh = new Mesh
                {
                    vertices = new[] { new Vector3(20, 0, 0), new Vector3(20, 0, 2), new Vector3(22, 0, 2), new Vector3(22, 0, 0),
                                       new Vector3(22, 0, 0), new Vector3(22, 0, 2), new Vector3(24, 0, 2), new Vector3(24, 0, 0) },
                    normals = new[] { Vector3.up, Vector3.up, Vector3.up, Vector3.up, Vector3.up, Vector3.up, Vector3.up, Vector3.up },
                    uv2 = new[] { new Vector2(0, 0), new Vector2(0, 1), new Vector2(0.45f, 1), new Vector2(0.45f, 0),
                                  new Vector2(0.55f, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(0.55f, 1) },
                    triangles = new[] { 0, 1, 2, 0, 2, 3, 4, 5, 6, 4, 6, 7 }
                };
                seamMesh.uv = seamMesh.uv2;
                var seam = new GameObject("Seam", typeof(MeshFilter), typeof(MeshRenderer));
                seam.GetComponent<MeshFilter>().sharedMesh = seamMesh;
                var seamR = seam.GetComponent<MeshRenderer>();
                seamR.sharedMaterial = white;
                foreach (var go in new[] { floor, cube, seam })
                    GameObjectUtility.SetStaticEditorFlags(go, StaticEditorFlags.ContributeGI);

                // Light probes: one in the open, 1 above the floor (the others only give the set a volume).
                var group = new GameObject("Probes").AddComponent<LightProbeGroup>();
                group.dering = false; // the checks below read the probes' exact light; Remove Ringing has its own check
                group.probePositions = new[] { new Vector3(-3, 1, -2), new Vector3(-4, 1, -4), new Vector3(-1, 1, -4), new Vector3(-3, 1, 0), new Vector3(-3, 3, -2), new Vector3(3, 0.5f, 2), new Vector3(-2.5f, 1, -2) }; // (3, 0.5, 2) is inside the cube
                Func<Vector3, float> probe = dir =>
                {
                    var set = LightmapSettings.lightProbes;
                    if (!set || set.count == 0) return -1;
                    int best = 0;
                    for (int i = 0; i < set.count; i++)
                        if ((set.positions[i] - new Vector3(-3, 1, -2)).sqrMagnitude < (set.positions[best] - new Vector3(-3, 1, -2)).sqrMagnitude) best = i;
                    var result = new Color[1];
                    set.bakedProbes[best].Evaluate(new[] { dir }, result);
                    return result[0].r;
                };

                var light = NewLight("Sun");
                light.type = LightType.Directional; light.shadows = LightShadows.Soft;
                light.transform.rotation = Quaternion.Euler(90, 0, 0); // straight down
                // HDRP hands Unity's bake its punctual lights' intensity divided by pi (physical units): pi gives the same 1 as elsewhere.
                float unit = Baker.Hdrp ? Mathf.PI : 1;
                light.color = Color.white; light.intensity = unit;
                light.lightmapBakeType = LightmapBakeType.Baked;
                RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat; RenderSettings.ambientLight = Color.black;
                var refl = new GameObject("Reflection").AddComponent<ReflectionProbe>();
                refl.mode = UnityEngine.Rendering.ReflectionProbeMode.Baked; refl.transform.position = Vector3.up;
                // HDRP drives the probe through its own component (added by its menu item, not by AddComponent<ReflectionProbe>).
                var hdProbeType = Type.GetType("UnityEngine.Rendering.HighDefinition.HDAdditionalReflectionData, Unity.RenderPipelines.HighDefinition.Runtime");
                Component hdProbe = Baker.Hdrp && hdProbeType != null ? refl.gameObject.GetComponent(hdProbeType) ?? refl.gameObject.AddComponent(hdProbeType) : null;
                // At 1, its default, Unity draws the metals of a reflection black whatever they reflect, except with URP on Unity 6.
#if UNITY_6000_0_OR_NEWER
                if (!UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline)
#endif
                RenderSettings.reflectionBounces = 2;
                // For the probe alone: a metal ball before it, and something bright behind it, which the ball reflects.
                var reflBall = GameObject.CreatePrimitive(PrimitiveType.Sphere); reflBall.transform.position = new Vector3(0, 1, 2.5f);
                var reflMetal = new Material(reflBall.GetComponent<MeshRenderer>().sharedMaterial);
                foreach (var slider in new[] { "_Metallic", "_Glossiness", "_Smoothness" }) reflMetal.SetFloat(slider, 1);
                reflBall.GetComponent<MeshRenderer>().sharedMaterial = reflMetal;
                var reflBox = GameObject.CreatePrimitive(PrimitiveType.Cube); reflBox.transform.position = new Vector3(0, 1, -3); reflBox.transform.localScale = Vector3.one * 4;
                reflBox.GetComponent<MeshRenderer>().sharedMaterial = new Material(Shader.Find("Unlit/Color")) { color = Color.white };
                foreach (var g in new[] { reflBall, reflBox }) GameObjectUtility.SetStaticEditorFlags(g, StaticEditorFlags.ReflectionProbeStatic);
                EditorSceneManager.SaveScene(scene, "Assets/AnyBakeTest/Test.unity");

                // Software BVH always; hardware ray tracing too when the editor runs on a capable API (-force-d3d12).
                foreach (bool hw in SystemInfo.supportsRayTracing ? new[] { false, true } : new[] { false })
                {
                    light.transform.rotation = Quaternion.Euler(90, 0, 0);
                    var s = new BakeSettings { texelsPerUnit = 10, atlasSize = 256, samples = 16, bounces = 0, hardwareRT = hw };
                    var bakeStart = DateTime.Now.AddSeconds(-1);
                    var raw = Baker.Bake(s);
                    if (reflBall) { UnityEngine.Object.DestroyImmediate(reflBall); UnityEngine.Object.DestroyImmediate(reflBox); }
                    Check((Baker.LastBackend == "hardware ray tracing") == hw, "backend is " + Baker.LastBackend);
                    if (!Baker.Hdrp) Check(refl.bakedTexture && AssetDatabase.GetAssetPath(refl.bakedTexture).Contains("/ReflectionProbe-0") && refl.bakedTexture.width == refl.resolution, "baked reflection probe is rendered with the new lightmaps, in its own size");
                    else
                    {
                        var hdBaked = hdProbe ? (Texture)hdProbe.GetType().GetProperty("bakedTexture").GetValue(hdProbe) : null;
                        string path = hdBaked ? AssetDatabase.GetAssetPath(hdBaked) : "";
                        Check(hdBaked && File.Exists(path) && File.GetLastWriteTime(path) > bakeStart, "HDRP baked reflection probe is rendered by HDRP after the lightmaps (" + path + ")");
                    }
                    if (!Baker.Hdrp && !hw)
                    {
                        var seenFront = new Texture2D(refl.bakedTexture.width, refl.bakedTexture.width, refl.bakedTexture.graphicsFormat, UnityEngine.Experimental.Rendering.TextureCreationFlags.None);
                        Graphics.CopyTexture(refl.bakedTexture, (int)CubemapFace.PositiveZ, 0, seenFront, 0, 0);
                        float onBall = Baker.Small(seenFront)[32 * 64 + 32].r;
                        Check(onBall > 0.2f, "a metal seen in a reflection shows one of its own from the first bake on, not black (" + onBall + ")");
                        // A re-bake overwrites the probe's texture (same GUID) and removes one no probe uses any more.
                        string reflPath = AssetDatabase.GetAssetPath(refl.bakedTexture), stalePath = reflPath.Replace("ReflectionProbe-0", "ReflectionProbe-7");
                        string guid = AssetDatabase.AssetPathToGUID(reflPath);
                        AssetDatabase.CopyAsset(reflPath, stalePath);
                        Baker.Bake(s);
                        Check(AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(refl.bakedTexture)) == guid && !File.Exists(stalePath),
                            "a re-bake keeps the reflection probe texture's GUID and removes stale ones");
                    }
                    Func<Texture2D[], float, float, float> at = (maps, x, z) => // where the last bake put the floor: Unity 7 moves it
                        maps[floorR.lightmapIndex].GetPixelBilinear((x / 10 + 0.5f) * floorR.lightmapScaleOffset.x + floorR.lightmapScaleOffset.z, (z / 10 + 0.5f) * floorR.lightmapScaleOffset.y + floorR.lightmapScaleOffset.w).r;
                    Check(Mathf.Abs(at(raw, -3, -2) - 1) < 0.01f, "open floor gets full sun (" + at(raw, -3, -2) + ")");
                    Check(at(raw, 3, 1.6f) > 0.99f, "texels under the cube are dropped, also with 0 bounces (" + at(raw, 3, 1.6f) + ")");
                    Check(at(raw, 3, -2) > 0.99f && at(raw, -3, 2) > 0.99f, "lightmap is not mirrored");
                    // With Adaptive Probe Volumes on (Unity 6 pipelines), Unity places no legacy light probes: their checks are skipped.
                    bool legacyProbes = LightmapSettings.lightProbes && LightmapSettings.lightProbes.count > 0;
                    if (!legacyProbes) Debug.Log("AnyBake self-test: legacy light probe checks skipped (this project uses Adaptive Probe Volumes)");
#if ANYBAKE_APV
                    {
                        float[] validity; // the same open and buried places as the light probes below
                        var apv = ApvBaker.Light(s, new[] { new Vector3(-3, 1, -2), new Vector3(3, 0.5f, 2) }, out validity);
                        var seen = new Color[2]; apv[0].Evaluate(new[] { Vector3.up, Vector3.down }, seen);
                        Check(seen[0].r > 0.4f && seen[0].r < 1.15f && seen[0].r > 5 * seen[1].r && validity[0] < 0.25f && validity[1] > 0.25f,
                            "Adaptive Probe Volumes get the sun from above only, and know a buried probe (up " + seen[0].r + ", down " + seen[1].r + ", validity " + validity[0] + ", " + validity[1] + ")");
                    }
#endif
                    if (legacyProbes) Check(probe(Vector3.up) > 0.9f && probe(Vector3.up) < 1.15f && probe(Vector3.down) < 0.15f,
                        "light probe gets the sun from above only (up " + probe(Vector3.up) + ", down " + probe(Vector3.down) + ")");
                    if (legacyProbes)
                    {
                        // Probes alone: a stronger sun reaches them, a light the lightmaps do not have does not, and the lightmap stays.
                        string map = AssetDatabase.GetAssetPath(LightmapSettings.lightmaps[0].lightmapColor); var written = File.GetLastWriteTimeUtc(map);
                        float was = probe(Vector3.up);
                        light.intensity = unit * 2;
                        var added = NewLight("Added"); added.type = LightType.Directional; added.lightmapBakeType = LightmapBakeType.Baked; added.intensity = unit * 50; added.transform.rotation = light.transform.rotation;
                        Baker.BakeLightProbes(s);
                        float now = probe(Vector3.up);
                        Check(now > was * 1.8f && now < was * 6 && File.GetLastWriteTimeUtc(map) == written && floorR.lightmapIndex == 0 && !added.bakingOutput.isBaked,
                            "light probes bake alone and keep the lightmaps (" + was + " -> " + now + ")");
                        UnityEngine.Object.DestroyImmediate(added.gameObject);
                        light.intensity = unit;
                        Baker.BakeLightProbes(s); // the checks below read this sun's probes
                        if (!Baker.Hdrp)
                        {
                            string reflFile = AssetDatabase.GetAssetPath(refl.bakedTexture); var rendered = File.GetLastWriteTimeUtc(reflFile);
                            Baker.BakeReflectionProbes();
                            Check(File.GetLastWriteTimeUtc(reflFile) > rendered && File.GetLastWriteTimeUtc(map) == written && refl.bakedTexture, "reflection probes render alone and keep the lightmaps");
                        }
                    }
                    if (legacyProbes)
                    {
                        // Remove Ringing (on by default in Unity) only takes away light below zero, evenly over the directions of a band.
                        var plain = LightmapSettings.lightProbes.bakedProbes[0];
                        group.dering = true;
                        Baker.Bake(s);
                        var softened = LightmapSettings.lightProbes.bakedProbes[0];
                        group.dering = false;
                        Baker.Bake(s);
                        float b0 = softened[0, 0] / plain[0, 0], b1 = softened[0, 1] / plain[0, 1], b2 = softened[0, 6] / plain[0, 6];
                        var around = Enumerable.Range(0, 200).Select(i => UnityEngine.Random.onUnitSphere).ToArray(); var seen = new Color[200]; softened.Evaluate(around, seen);
                        Check(Mathf.Abs(b0 - 1) < 0.01f && b1 > 0.7f && b1 < 1.01f && b2 > 0.4f && b2 < 1.01f && seen.Min(c => c.r) > -0.02f * softened[0, 0],
                            "Remove Ringing leaves no light below zero and keeps the contrast (bands x" + b0 + ", x" + b1 + ", x" + b2 + ", least " + seen.Min(c => c.r) + ")");
                        var even = new UnityEngine.Rendering.SphericalHarmonicsL2(); even.AddAmbientLight(Color.gray); even[0, 1] = even[0, 0] * 0.3f;
                        Check(Mathf.Abs(Baker.RemoveRinging(default, even)[0, 1] - even[0, 1]) < 1e-4f, "Remove Ringing leaves soft bounced light alone");
                    }
                    if (legacyProbes)
                    {
                        var set = LightmapSettings.lightProbes; var inside = new Color[1];
                        int k = Array.FindIndex(set.positions, q => (q - new Vector3(3, 0.5f, 2)).sqrMagnitude < 1e-4f);
                        set.bakedProbes[k].Evaluate(new[] { Vector3.up }, inside);
                        Check(inside[0].r > 0.8f, "probe inside geometry takes its open neighbours' light instead of black (" + inside[0].r + ")");
                        if (!hw)
                        {
                            // Unity keeps probe positions a little off far from the origin: that is no move (HordeVR, 3 km out).
                            Check(!Baker.ProbesMoved(new[] { new Vector3(3121.82f, 5.4f, -2.64f), new Vector3(0, 0, 0) }, new[] { new Vector3(0, 0, 0.004f), new Vector3(3121.82f, 5.4f, -2.65f) })
                                && Baker.ProbesMoved(new[] { new Vector3(0, 0, 0) }, new[] { new Vector3(0, 0, 0.05f) }), "placed probes match their groups within float precision, a real move is caught");
                            var placed = group.probePositions;
                            group.probePositions = placed.Concat(new[] { new Vector3(-2, 2, -3) }).ToArray();
                            Baker.Bake(s);
                            Check(Array.Exists(LightmapSettings.lightProbes.positions, q => (q - new Vector3(-2, 2, -3)).sqrMagnitude < 1e-4f), "a probe added after the first bake is placed and baked");
                            group.probePositions = placed;
                        }
                    }
                    // Baked last time, Realtime now: a re-bake must let the light shine again. Two storages can share lightmaps.
                    if (!hw)
                    {
                        light.lightmapBakeType = LightmapBakeType.Realtime;
                        Baker.Bake(s);
                        Check(!light.bakingOutput.isBaked, "a light made Realtime since the last bake is no longer marked baked");
                        light.lightmapBakeType = LightmapBakeType.Baked;
                        Baker.Bake(s);
                        var twin = UnityEngine.Object.Instantiate(UnityEngine.Object.FindObjectOfType<AnyBakeStorage>());
                        UnityEngine.Object.DestroyImmediate(twin.gameObject);
                        Check(LightmapSettings.lightmaps.Length == 1 && LightmapSettings.lightmaps[0].lightmapColor, "unloading a copy of a scene leaves the lightmaps the other copy uses");
                    }
                    // Soft shadows: a 20 degree shadow angle must blur the edge of the cube's shadow (hard, this spot is fully lit).
                    light.shadowAngle = 20; s.samples = 256;
                    float edge = at(Baker.Bake(s), 2.4f, 2);
                    light.shadowAngle = 0; s.samples = 16;
                    Check(edge > 0.5f && edge < 0.95f, "shadow angle softens the shadow edge (" + edge + ")");
                    // Ambient occlusion on direct light: next to the cube part of the surroundings is blocked within 1 m, less
                    // and less going away from it; open floor keeps its light. (Unity's own values: checked by AOCompare.)
                    s.ambientOcclusion = true; s.aoDirectContribution = 1; s.samples = 256;
                    var aoRaw = Baker.Bake(s);
                    float near = at(aoRaw, 2.25f, 2), mid = at(aoRaw, 1.9f, 2), far = at(aoRaw, 1.3f, 2), aoOpen = at(aoRaw, -3, -2);
                    s.ambientOcclusion = false; s.aoDirectContribution = 0; s.samples = 16;
                    Check(near < 0.85f && near < mid && mid < far && aoOpen > 0.97f,
                        "ambient occlusion darkens the floor next to the cube, less further away (" + near + ", " + mid + ", " + far + ", open " + aoOpen + ")");
                    // Alpha cutout: a sheet above the floor, see-through on its x < -3 half, must only shade the other half.
                    var holes = new Texture2D(2, 1, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
                    holes.SetPixels(new[] { new Color(1, 1, 1, 0), Color.white }); holes.Apply();
                    var cutMat = new Material(Shader.Find("Standard")) { mainTexture = holes };
                    cutMat.SetFloat("_Mode", 1); cutMat.EnableKeyword("_ALPHATEST_ON"); cutMat.SetFloat("_Cutoff", 0.5f);
                    var sheet = new GameObject("Sheet", typeof(MeshFilter), typeof(MeshRenderer));
                    sheet.GetComponent<MeshFilter>().sharedMesh = mesh; // the 10x10 floor mesh, scaled down to 2x2
                    sheet.transform.position = new Vector3(-3, 2, -2); sheet.transform.localScale = Vector3.one * 0.2f;
                    sheet.GetComponent<MeshRenderer>().sharedMaterial = cutMat;
                    sheet.GetComponent<MeshRenderer>().receiveGI = ReceiveGI.LightProbes;
                    GameObjectUtility.SetStaticEditorFlags(sheet, StaticEditorFlags.ContributeGI);
                    var cutRaw = Baker.Bake(s);
                    // Shadowmask: the probe under the sheet's solid half sees no sun, an open one all of it (Unity's probe occlusion).
                    {
                        var lighting = new LightingSettings { mixedBakeMode = MixedLightingMode.Shadowmask };
                        Lightmapping.lightingSettings = lighting;
                        light.lightmapBakeType = LightmapBakeType.Mixed;
                        Baker.Bake(s);
                        var occ = new Vector4[2];
                        LightProbes.CalculateInterpolatedLightAndOcclusionProbes(new[] { new Vector3(-2.5f, 1, -2), new Vector3(-4, 1, -4) }, new UnityEngine.Rendering.SphericalHarmonicsL2[2], occ);
                        if (legacyProbes) Check(light.bakingOutput.probeOcclusionLightIndex == 0 && light.bakingOutput.occlusionMaskChannel == 0 && occ[0].x < 0.01f && occ[1].x > 0.99f,
                            "Shadowmask light probes store the sun's occlusion (under the sheet " + occ[0].x + ", open " + occ[1].x + ")");
                        // Subtractive: the sun stays realtime on moving objects, so probes must hold none of its light.
                        lighting.mixedBakeMode = MixedLightingMode.Subtractive;
                        if (legacyProbes && !Baker.Hdrp)
                        {
                            Baker.Bake(s);
                            Check(Mathf.Abs(probe(Vector3.up)) < 0.02f && light.bakingOutput.probeOcclusionLightIndex == 0, "Subtractive: probes leave the sun's own light out (" + probe(Vector3.up) + ")");
                        }
                        // A spot's shadowmask stops at its cone.
                        lighting.mixedBakeMode = MixedLightingMode.Shadowmask;
                        if (!Baker.Hdrp)
                        {
                            light.enabled = false;
                            var spot = NewLight("Spot"); spot.type = LightType.Spot; spot.spotAngle = 60; spot.range = 10; spot.shadows = LightShadows.Hard; spot.lightmapBakeType = LightmapBakeType.Mixed;
                            spot.transform.position = new Vector3(-3, 3, 2); spot.transform.eulerAngles = new Vector3(90, 0, 0);
                            Baker.Bake(s);
                            var png = new Texture2D(2, 2); png.LoadImage(File.ReadAllBytes("Assets/AnyBakeTest/Test_AnyBake/Shadowmask-0.png"));
                            float inCone = at(new[] { png }, -3, 2), outCone = at(new[] { png }, -3, -1);
                            Check(inCone > 0.99f && outCone < 0.01f, "a spot's shadowmask stops at its cone (" + inCone + ", " + outCone + ")");
                            UnityEngine.Object.DestroyImmediate(spot.gameObject);
                            light.enabled = true;
                        }
                        light.lightmapBakeType = LightmapBakeType.Baked;
                        lighting.mixedBakeMode = MixedLightingMode.IndirectOnly;
                    }
                    UnityEngine.Object.DestroyImmediate(sheet);
                    // Glass: a transparent pane of alpha 0.3 lets 0.7 through each of its two faces (Unity's bake: 0.49, uncolored).
                    {
                        var glassMat = new Material(Shader.Find("Standard")) { color = new Color(1, 0.5f, 0.2f, 0.3f) };
                        glassMat.SetFloat("_Mode", 3); glassMat.SetOverrideTag("RenderType", "Transparent"); glassMat.EnableKeyword("_ALPHAPREMULTIPLY_ON"); glassMat.renderQueue = 3000;
                        var pane = GameObject.CreatePrimitive(PrimitiveType.Cube); pane.transform.position = new Vector3(-3, 2, -2); pane.transform.localScale = new Vector3(2, 0.02f, 2);
                        pane.GetComponent<MeshRenderer>().sharedMaterial = glassMat; pane.GetComponent<MeshRenderer>().receiveGI = ReceiveGI.LightProbes;
                        GameObjectUtility.SetStaticEditorFlags(pane, StaticEditorFlags.ContributeGI);
                        var glassRaw = Baker.Bake(new BakeSettings { texelsPerUnit = 10, atlasSize = 256, samples = 256, bounces = 0, hardwareRT = hw });
                        float through = 0;
                        for (int dx = -3; dx <= 3; dx++) for (int dz = -3; dz <= 3; dz++) through += at(glassRaw, -3 + dx * 0.1f, -2 + dz * 0.1f) / 49; // one texel alone is noisy (+-0.1)
                        Check(Mathf.Abs(through - 0.49f) < 0.05f, "transparent glass lets 1 - alpha through each face (" + through + ")");
                        UnityEngine.Object.DestroyImmediate(pane);
                    }
                    // Colored glass (_TransparencyLM): each face multiplies the light by its color, and the alpha does not count.
                    {
                        var stained = ShaderUtil.CreateShaderAsset("Shader \"Hidden/AnyBakeGlassTest\" { Properties { _Color (\"\", Color) = (0,0,0,1) _TransparencyLM (\"\", 2D) = \"white\" {} } SubShader { Tags { \"RenderType\" = \"Transparent\" } Pass { Tags { \"LightMode\" = \"Meta\" } Cull Off CGPROGRAM\n#pragma vertex vert\n#pragma fragment frag\n#include \"UnityCG.cginc\"\n"
                            + "float4 vert(float4 v : POSITION) : SV_POSITION { return mul(UNITY_MATRIX_VP, float4(v.xyz, 1)); }\nfloat4 frag() : SV_Target { return float4(0, 0, 0, 1); }\nENDCG } } }", false);
                        var color = new Texture2D(1, 1, TextureFormat.RGBA32, false, true); color.SetPixel(0, 0, new Color(0.5f, 1, 0)); color.Apply();
                        var pane = GameObject.CreatePrimitive(PrimitiveType.Cube); pane.transform.position = new Vector3(-3, 2, -2); pane.transform.localScale = new Vector3(2, 0.02f, 2);
                        var paneMat = new Material(stained); paneMat.SetTexture("_TransparencyLM", color);
                        pane.GetComponent<MeshRenderer>().sharedMaterial = paneMat; pane.GetComponent<MeshRenderer>().receiveGI = ReceiveGI.LightProbes;
                        GameObjectUtility.SetStaticEditorFlags(pane, StaticEditorFlags.ContributeGI);
                        Check(Baker.MetaPass(paneMat) == 0, "a META pass without a name is found by its tag");
                        var set = new BakeSettings { texelsPerUnit = 10, atlasSize = 256, samples = 256, bounces = 0, hardwareRT = hw };
                        var stainedRaw = Baker.Bake(set);
                        Color sun = Color.clear;
                        for (int dx = -3; dx <= 3; dx++) for (int dz = -3; dz <= 3; dz++) sun += stainedRaw[floorR.lightmapIndex].GetPixelBilinear(((-3 + dx * 0.1f) / 10 + 0.5f) * floorR.lightmapScaleOffset.x + floorR.lightmapScaleOffset.z, ((-2 + dz * 0.1f) / 10 + 0.5f) * floorR.lightmapScaleOffset.y + floorR.lightmapScaleOffset.w) / 49;
                        Check(Mathf.Abs(sun.r - 0.25f) < 0.05f && sun.g > 0.99f && sun.b < 0.01f, "colored glass gives its color to the light (" + sun + ")");
                        // Clear glass must change nothing, bounces included: against the software backend without it.
                        paneMat.SetTexture("_TransparencyLM", Texture2D.whiteTexture);
                        set.bounces = 2; set.samples = 1024;
                        float behind = Baker.Bake(set)[floorR.lightmapIndex].GetPixels().Average(c => c.r);
                        UnityEngine.Object.DestroyImmediate(pane);
                        set.hardwareRT = false;
                        float open = Baker.Bake(set)[floorR.lightmapIndex].GetPixels().Average(c => c.r);
                        Check(Mathf.Abs(behind / open - 1) < 0.01f, "clear glass changes nothing (" + behind + ", " + open + ")");
                        UnityEngine.Object.DestroyImmediate(paneMat); UnityEngine.Object.DestroyImmediate(color); UnityEngine.Object.DestroyImmediate(stained);
                    }
                    // What Unity's bake lets the sun through: Cast Shadows Off, a submesh without a material, and any caster where the
                    // surface itself has Receive Shadows off.
                    {
                        var roof = GameObject.CreatePrimitive(PrimitiveType.Cube); roof.transform.position = new Vector3(-3, 2, -2); roof.transform.localScale = new Vector3(2, 0.02f, 2);
                        var roofR = roof.GetComponent<MeshRenderer>(); roofR.sharedMaterial = white; roofR.receiveGI = ReceiveGI.LightProbes;
                        GameObjectUtility.SetStaticEditorFlags(roof, StaticEditorFlags.ContributeGI);
                        float shaded = at(Baker.Bake(s), -3, -2);
                        roofR.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                        float castOff = at(Baker.Bake(s), -3, -2);
                        roofR.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On; roofR.sharedMaterials = new Material[0];
                        float noMaterial = at(Baker.Bake(s), -3, -2);
                        roofR.sharedMaterial = white; floorR.receiveShadows = false;
                        float receiveOff = at(Baker.Bake(s), -3, -2);
                        floorR.receiveShadows = true;
                        Check(shaded < 0.01f && castOff > 0.99f && noMaterial > 0.99f && receiveOff > 0.99f, "Cast Shadows Off, a submesh without a material and Receive Shadows off let the sun through ("
                            + shaded + ", " + castOff + ", " + noMaterial + ", " + receiveOff + ")");
                        // A mesh of quads blocks like any other. A lower LOD is not shaded by its own group's LOD 0 around it.
                        var quads = new Mesh { vertices = mesh.vertices, normals = mesh.normals, uv = mesh.uv }; quads.SetIndices(new[] { 0, 1, 2, 3 }, MeshTopology.Quads, 0);
                        roof.GetComponent<MeshFilter>().sharedMesh = quads; roof.transform.localScale = Vector3.one * 0.2f;
                        float quadShade = at(Baker.Bake(s), -3, -2);
                        Check(quadShade < 0.01f, "a mesh of quads casts its shadow (" + quadShade + ")");
                        roof.GetComponent<MeshFilter>().sharedMesh = mesh; roof.transform.localScale = Vector3.one; roof.transform.position = new Vector3(0, 2, 0);
                        var lodGo = new GameObject("LOD"); var lods = lodGo.AddComponent<LODGroup>();
                        float under0 = at(Baker.Bake(s), -3, -2);
                        lods.SetLODs(new[] { new LOD(0.5f, new Renderer[] { roofR }), new LOD(0.1f, new Renderer[] { floorR }) });
                        float underOwn = at(Baker.Bake(s), -3, -2);
                        Check(under0 < 0.01f && underOwn > 0.99f, "a lower LOD's lightmap ignores its own LOD 0 (" + under0 + " -> " + underOwn + ")");
                        UnityEngine.Object.DestroyImmediate(lodGo);
                        UnityEngine.Object.DestroyImmediate(roof);
                        // Missing or zero normals: lit as its triangles face, not NaN.
                        var bare = UnityEngine.Object.Instantiate(mesh); bare.normals = null;
                        var zero = UnityEngine.Object.Instantiate(mesh); zero.normals = new Vector3[mesh.vertexCount];
                        floor.GetComponent<MeshFilter>().sharedMesh = bare; float bareLit = at(Baker.Bake(s), -3, -2);
                        floor.GetComponent<MeshFilter>().sharedMesh = zero; float zeroLit = at(Baker.Bake(s), -3, -2);
                        floor.GetComponent<MeshFilter>().sharedMesh = mesh;
                        Check(bareLit > 0.99f && zeroLit > 0.99f, "meshes without normals, or with zero ones, are lit (" + bareLit + ", " + zeroLit + ")");
                        UnityEngine.Object.DestroyImmediate(bare); UnityEngine.Object.DestroyImmediate(zero);
                    }
#if UNITY_2023_1_OR_NEWER
                    // HDRP's spot shapes, alone (sun off): a 1 x 1 m box over (-3, -2), a 60 degree pyramid of aspect 2 over (-3, 2),
                    // both 2 m up, pointing down, intensity pi (1 after HDRP's division by pi).
                    var hdLight = Type.GetType("UnityEngine.Rendering.HighDefinition.HDAdditionalLightData, Unity.RenderPipelines.HighDefinition.Runtime");
                    if (Baker.Hdrp && hdLight != null)
                    {
                        light.enabled = false;
                        Func<string, LightType, Vector3, Light> shaped = (name, type, pos) =>
                        {
                            var l = new GameObject(name).AddComponent<Light>(); var hd = l.gameObject.AddComponent(hdLight);
                            l.type = type; l.lightmapBakeType = LightmapBakeType.Baked; l.intensity = Mathf.PI; l.range = 10; l.shadows = LightShadows.None;
                            l.transform.position = pos; l.transform.rotation = Quaternion.Euler(90, 0, 0);
                            if (type == LightType.Box) { hdLight.GetProperty("shapeWidth").SetValue(hd, 1f); hdLight.GetProperty("shapeHeight").SetValue(hd, 1f); }
                            else { l.spotAngle = 60; hdLight.GetProperty("aspectRatio").SetValue(hd, 2f); }
                            return l;
                        };
                        var boxL = shaped("Box", LightType.Box, new Vector3(-3, 2, -2));
                        var pyrL = shaped("Pyramid", LightType.Pyramid, new Vector3(-3, 2, 2));
                        var shapeRaw = Baker.Bake(new BakeSettings { texelsPerUnit = 10, atlasSize = 256, samples = 64, bounces = 0, hardwareRT = hw });
                        float boxIn = at(shapeRaw, -3, -2), boxOut = at(shapeRaw, -2, -2), pyrIn = at(shapeRaw, -3, 2), pyrWide = at(shapeRaw, -1.2f, 2), pyrOut = at(shapeRaw, -3, 3.6f);
                        // Pyramid: inverse square from 2 m (0.25) under it; 1.8 m aside still inside along x (half width 2.31 m), not 1.6 m along z (1.15 m).
                        Check(Mathf.Abs(boxIn - 1) < 0.02f && boxOut < 0.01f && Mathf.Abs(pyrIn - 0.25f) < 0.01f && pyrWide > 0.05f && pyrOut < 0.01f,
                            "HDRP box and pyramid lights light their own shape (box " + boxIn + ", " + boxOut + "; pyramid " + pyrIn + ", " + pyrWide + ", " + pyrOut + ")");
                        UnityEngine.Object.DestroyImmediate(boxL.gameObject); UnityEngine.Object.DestroyImmediate(pyrL.gameObject);
                        light.enabled = true;
                        Baker.Bake(s); // the checks below read the scene as the sun's bake leaves it
                    }
#endif
                    Check(at(cutRaw, -3.5f, -2) > 0.99f && at(cutRaw, -2.5f, -2) < 0.01f,
                        "alpha cutout lets light through the holes only (" + at(cutRaw, -3.5f, -2) + ", " + at(cutRaw, -2.5f, -2) + ")");
                    Check(light.bakingOutput.isBaked && floorR.lightmapIndex == 0 && LightmapSettings.lightmaps.Length == 1, "scene is bound to the lightmap");
                    // A build has no Unity lighting data to tell it the light is baked: the storage must say so, or players draw it twice.
                    var bakedAs = light.bakingOutput;
                    light.bakingOutput = new LightBakingOutput();
                    UnityEngine.Object.FindObjectOfType<AnyBakeStorage>().Apply();
                    Check(light.bakingOutput.isBaked && light.bakingOutput.lightmapBakeType == bakedAs.lightmapBakeType
                        && light.bakingOutput.occlusionMaskChannel == bakedAs.occlusionMaskChannel, "the storage marks baked lights as baked on load (builds)");

                    // Bounce: light reflected by the lit cube sides must reach the floor next to it, and stay finite.
                    s.bounces = 2; s.samples = 256;
                    light.transform.rotation = Quaternion.Euler(45, 0, 0);
                    var raw2 = Baker.Bake(s);
                    float probeWith = probe(Vector3.down);
                    s.bounces = 0;
                    var raw3 = Baker.Bake(s);
                    Check(at(raw3, 3, 3) < 0.01f, "floor behind the cube is in shadow (" + at(raw3, 3, 3) + ")");
                    // Directional: the direction map must point at the sun (45 degrees) and Unity must be put in directional mode.
                    s.directional = true;
                    Baker.Bake(s);
                    s.directional = false;
                    var dirMap = new Texture2D(2, 2, TextureFormat.RGBA32, false, true);
                    dirMap.LoadImage(File.ReadAllBytes("Assets/AnyBakeTest/Test_AnyBake/Lightmap-0_dir.png"));
                    Color dc = dirMap.GetPixelBilinear((-3 / 10f + 0.5f) * floorR.lightmapScaleOffset.x + floorR.lightmapScaleOffset.z, (-2 / 10f + 0.5f) * floorR.lightmapScaleOffset.y + floorR.lightmapScaleOffset.w);
                    Vector3 toSun = -light.transform.forward, baked = new Vector3(dc.r, dc.g, dc.b) * 2 - Vector3.one;
                    Check((baked - toSun).magnitude < 0.03f && Mathf.Abs(dc.a - (toSun.y * 0.5f + 0.5f)) < 0.02f && LightmapSettings.lightmapsMode == LightmapsMode.CombinedDirectional,
                        "direction map points at the sun (" + baked + ", a " + dc.a + ")");
                    // MonoSH: a quarter of the sun in the color, its direction whole; read Unity's way, a floor close to the cosine.
                    s.directional = s.monoSH = true;
                    var sh = Baker.Bake(s);
                    s.directional = s.monoSH = false;
                    dirMap.LoadImage(File.ReadAllBytes("Assets/AnyBakeTest/Test_AnyBake/Lightmap-0_dir.png"));
                    dc = dirMap.GetPixelBilinear((-3 / 10f + 0.5f) * floorR.lightmapScaleOffset.x + floorR.lightmapScaleOffset.z, (-2 / 10f + 0.5f) * floorR.lightmapScaleOffset.y + floorR.lightmapScaleOffset.w);
                    baked = new Vector3(dc.r, dc.g, dc.b) * 2 - Vector3.one;
                    float l0 = at(sh, -3, -2), readByUnity = l0 * (baked.y * 0.5f + 0.5f) / dc.a;
                    Check(Mathf.Abs(l0 - 0.25f) < 0.01f && (baked - toSun).magnitude < 0.03f && Mathf.Abs(readByUnity - 0.62f) < 0.03f, "MonoSH holds the sun's average light and direction (" + l0 + ", " + baked + ", as Unity reads it " + readByUnity + ")");
                    // SH: the same average light, and the sun's direction in each color. RNM: the share of the sun's light on the floor that the first of the three
                    // directions takes, which leans along the tangent. Both reach the shaders through the renderer.
                    var bound = new MaterialPropertyBlock();
                    Func<string> boundMaps = () =>
                    {
                        floor.GetComponent<MeshRenderer>().GetPropertyBlock(bound);
                        return bound.GetFloat("bakeryLightmapMode") + string.Join("", Enumerable.Range(0, 3).Select(i => bound.GetTexture("_RNM" + i)).Select(t => t ? " " + t.name : " none").ToArray());
                    };
                    s.Format = 3;
                    sh = Baker.Bake(s);
                    var axis = new Vector3();
                    float gray = 0;
                    for (int i = 0; i < 3; i++)
                    {
                        dirMap.LoadImage(File.ReadAllBytes("Assets/AnyBakeTest/Test_AnyBake/Lightmap-0_L1" + "xyz"[i] + ".png"));
                        dc = dirMap.GetPixelBilinear((-3 / 10f + 0.5f) * floorR.lightmapScaleOffset.x + floorR.lightmapScaleOffset.z, (-2 / 10f + 0.5f) * floorR.lightmapScaleOffset.y + floorR.lightmapScaleOffset.w);
                        axis[i] = dc.g * 2 - 1; gray = Mathf.Max(gray, Mathf.Abs(dc.r - dc.b));
                    }
                    l0 = at(sh, -3, -2);
                    string names = boundMaps();
                    Check(Mathf.Abs(l0 - 0.25f) < 0.01f && (axis - toSun).magnitude < 0.03f && gray < 0.01f && names == "3 Lightmap-0_L1x Lightmap-0_L1y Lightmap-0_L1z", "SH holds the sun's average light and direction (" + l0 + ", " + axis + "), bound: " + names);
                    s.Format = 4;
                    var rnm = Baker.Bake(s);
                    names = boundMaps();
                    Vector3 along = Vector3.Cross(floor.transform.up, Vector3.forward); // this mesh has no tangents: Unity's terrain shaders make this one
                    Vector3 across = -Vector3.Cross(floor.transform.up, along);
                    Func<float, float, float> look = (x, y) => Mathf.Max(0, Vector3.Dot(along * x + across * y + floor.transform.up * 0.5774f, toSun));
                    float wanted = look(0.8165f, 0) * toSun.y / (0.5774f * (look(0.8165f, 0) + look(-0.4082f, 0.7071f) + look(-0.4082f, -0.7071f))), rnm0 = at(rnm, -3, -2);
                    Check(Mathf.Abs(rnm0 - wanted) < 0.02f && names == "2 Lightmap-0 Lightmap-0_RNM1 Lightmap-0_RNM2" && !File.Exists("Assets/AnyBakeTest/Test_AnyBake/Lightmap-0_L1x.png"), "RNM holds the sun along its first direction (" + rnm0 + " for " + wanted + "), bound: " + names);
                    s.Format = 0;
                    Baker.Bake(s);
                    Check(boundMaps().StartsWith("0"), "a plain bake turns SH and RNM off on the renderers");
                    // The floor takes the 45 degree sun with its cosine (0.71), so does what it bounces up to the probe: about 0.6
                    // (0.85 when the cosine at the floor was left out).
                    if (legacyProbes) Check(probeWith > 0.5f && probeWith < 0.7f && probe(Vector3.down) < 0.15f, "light probe gets the floor's bounced light from below (" + probe(Vector3.down) + " -> " + probeWith + ")");
                    float with = at(raw2, 3, 1.2f), without = at(raw3, 3, 1.2f);
                    Check(with > without + 0.01f && with < 4, "bounce adds light near the cube (" + without + " -> " + with + ")");

                    // Exact answers, with no other baker to trust. A closed glowing box whose walls reflect half the light: each bounce adds half of the
                    // last one's light, 1 + 1/2 + 1/4... = 2. And two lamps give the sum of what each gives alone.
                    if (!Baker.Hdrp)
                    {
                        var room = GameObject.CreatePrimitive(PrimitiveType.Cube); room.transform.position = new Vector3(90, 3, 0); room.transform.localScale = Vector3.one * 3;
                        var inside = UnityEngine.Object.Instantiate(room.GetComponent<MeshFilter>().sharedMesh);
                        inside.triangles = inside.triangles.Reverse().ToArray(); inside.normals = inside.normals.Select(n => -n).ToArray();
                        room.GetComponent<MeshFilter>().sharedMesh = inside; GameObjectUtility.SetStaticEditorFlags(room, StaticEditorFlags.ContributeGI);
                        var roomMat = new Material(white) { color = new Color(0.5f / 0.96f, 0.5f / 0.96f, 0.5f / 0.96f).gamma };
                        roomMat.SetFloat("_Metallic", 0); roomMat.SetFloat("_Glossiness", 1); roomMat.SetFloat("_Smoothness", 1); // its bounce color is then 0.96 x the color
                        roomMat.EnableKeyword("_EMISSION"); roomMat.SetColor("_EmissionColor", Color.white); roomMat.globalIlluminationFlags = MaterialGlobalIlluminationFlags.BakedEmissive;
                        var roomR = room.GetComponent<MeshRenderer>(); roomR.sharedMaterial = roomMat;
                        var bs = new BakeSettings { texelsPerUnit = 4, atlasSize = 256, samples = 256, denoise = false, fixSeams = false, hardwareRT = hw };
                        Func<int, float> glow = b =>
                        {
                            bs.bounces = b;
                            var maps = Baker.Bake(bs); var ro = roomR.lightmapScaleOffset;
                            var luv = inside.uv2; var tri = inside.triangles;
                            return Enumerable.Range(0, tri.Length / 3 * 36).Average(i => // points spread inside every triangle
                            {
                                int t = i / 36 * 3; float a = 0.1f + i % 6 * 0.12f, b1 = 0.1f + i / 6 % 6 * 0.12f;
                                if (a + b1 > 0.9f) { a = 0.8f - a + 0.1f; b1 = 0.8f - b1 + 0.1f; }
                                Vector2 at2 = luv[tri[t]] * (1 - a - b1) + luv[tri[t + 1]] * a + luv[tri[t + 2]] * b1;
                                return maps[roomR.lightmapIndex].GetPixelBilinear(at2.x * ro.x + ro.z, at2.y * ro.y + ro.w).r;
                            });
                        };
                        float once = glow(1), twice = glow(2), many = glow(16);
                        Check(Mathf.Abs(once - 1) < 0.01f && Mathf.Abs(twice - 1.5f) < 0.015f && Mathf.Abs(many - 2) < 0.02f, "a closed glowing box keeps exactly its light (" + once + ", " + twice + ", " + many + " for 1, 1.5, 2)");
                        roomR.sharedMaterial = new Material(roomMat); roomR.sharedMaterial.DisableKeyword("_EMISSION"); roomR.sharedMaterial.SetColor("_EmissionColor", Color.black); roomR.sharedMaterial.globalIlluminationFlags = MaterialGlobalIlluminationFlags.EmissiveIsBlack;
                        Func<Vector3, LightType, Light> lampAt = (p, t) => { var l = NewLight("Exact"); l.type = t; l.lightmapBakeType = LightmapBakeType.Baked; l.shadows = LightShadows.Hard; l.range = 8; l.intensity = unit; l.color = Color.white; l.spotAngle = 80; l.transform.position = room.transform.position + p; return l; };
                        Light one = lampAt(new Vector3(-0.8f, 0.5f, 0.3f), LightType.Point), two = lampAt(new Vector3(0.7f, -0.2f, -1), LightType.Spot);
                        two.enabled = false; float first = glow(4); two.enabled = true; one.enabled = false; float other = glow(4); one.enabled = true; float both = glow(4);
                        Check(first > 0.01f && other > 0.01f && Mathf.Abs(both - first - other) < 0.01f * both, "two lamps give the sum of each alone (" + first + " + " + other + " = " + both + ")");
                        float again = glow(4);
                        Check(again == both, "two bakes of a scene come out the same, however long the card takes (" + both + ", " + again + ")");
                        UnityEngine.Object.DestroyImmediate(one.gameObject); UnityEngine.Object.DestroyImmediate(two.gameObject);
                        // 160 lamps, where only some are looked at for each point: as much light as 10 bakes of 16, where all are.
                        var spots = new System.Random(3); Func<float, float> off = m => ((float)spots.NextDouble() * 2 - 1) * m;
                        var lamps = Enumerable.Range(0, 160).Select(i => { var l = lampAt(new Vector3(off(1), off(1), off(1)), i % 3 == 0 ? LightType.Spot : LightType.Point); l.intensity *= 0.01f + 0.1f * (i % 7); l.transform.eulerAngles = new Vector3(off(180), off(180), 0); return l; }).ToArray();
                        float crowd = glow(2), parts = 0;
                        for (int g = 0; g < 10; g++) { for (int i = 0; i < 160; i++) lamps[i].enabled = i % 10 == g; parts += glow(2); }
                        Check(parts > 0.01f && Mathf.Abs(crowd / parts - 1) < 0.015f, "160 lamps give the sum of 10 groups of 16 (" + crowd + ", " + parts + ")");
                        foreach (var l in lamps) UnityEngine.Object.DestroyImmediate(l.gameObject);
                        UnityEngine.Object.DestroyImmediate(room);
                    }

                    // Three kilometers from the origin, a panel 2 cm in front of a surface hides what is behind it, and no darkness leaks out past its edge.
                    if (!Baker.Hdrp)
                    {
                        var behind = new GameObject("Under", typeof(MeshFilter), typeof(MeshRenderer)); behind.GetComponent<MeshFilter>().sharedMesh = mesh; behind.transform.position = new Vector3(3200, 0, 0); behind.transform.localScale = Vector3.one * 0.4f;
                        var cover = UnityEngine.Object.Instantiate(behind); cover.transform.position = new Vector3(3199, 0.02f, 0); cover.transform.localScale = new Vector3(0.2f, 1, 0.4f);
                        foreach (var g in new[] { behind, cover }) { g.GetComponent<MeshRenderer>().sharedMaterial = white; GameObjectUtility.SetStaticEditorFlags(g, StaticEditorFlags.ContributeGI); }
                        var mode = RenderSettings.ambientMode; var ambient = RenderSettings.ambientLight; RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat; RenderSettings.ambientLight = Color.white; light.enabled = false;
                        var maps = Baker.Bake(new BakeSettings { texelsPerUnit = 10, atlasSize = 256, samples = 256, bounces = 2, denoise = false, hardwareRT = hw });
                        var ur = behind.GetComponent<MeshRenderer>(); var uo = ur.lightmapScaleOffset;
                        // GetPixelBilinear is half a texel (5 cm) off: this reads 2 cm past the edge.
                        float beside = Enumerable.Range(0, 20).Average(i => maps[ur.lightmapIndex].GetPixelBilinear((0.5f - 0.03f / 4) * uo.x + uo.z, (0.3f + i * 0.02f) * uo.y + uo.w).r);
                        light.enabled = true; RenderSettings.ambientMode = mode; RenderSettings.ambientLight = ambient;
                        Check(beside > 0.95f, "no darkness leaks out from behind a panel, far from the origin (" + beside + ")");
                        UnityEngine.Object.DestroyImmediate(behind); UnityEngine.Object.DestroyImmediate(cover);
                    }

                    // As in Unity's bake: a wide sun is as bright as a sharp one on open ground, a rounded glass object takes as much direct
                    // light as a solid one, and a rounded glowing object does not light itself.
                    {
                        var bs = new BakeSettings { texelsPerUnit = 10, atlasSize = 256, samples = 256, bounces = 0, denoise = false, hardwareRT = hw };
                        var kind = light.shadows; float angle = light.shadowAngle;
                        light.shadows = LightShadows.Hard; float sharp = at(Baker.Bake(bs), -3, -2);
                        light.shadows = LightShadows.Soft; light.shadowAngle = 40; float wide = at(Baker.Bake(bs), -3, -2);
                        light.shadows = kind; light.shadowAngle = angle;
                        Check(Mathf.Abs(wide - sharp) < 0.01f, "a wide sun is as bright as a sharp one (" + sharp + ", " + wide + ")");

                        var ball = GameObject.CreatePrimitive(PrimitiveType.Sphere); ball.transform.position = new Vector3(60, 3, 0); ball.transform.localScale = new Vector3(2, 2, 1);
                        GameObjectUtility.SetStaticEditorFlags(ball, StaticEditorFlags.ContributeGI);
                        var ballR = ball.GetComponent<MeshRenderer>(); var ballMat = new Material(white); ballR.sharedMaterial = ballMat;
                        Func<float[]> texels = () =>
                        {
                            var maps = Baker.Bake(bs); var bo = ballR.lightmapScaleOffset;
                            return Enumerable.Range(0, 400).Select(i => maps[ballR.lightmapIndex].GetPixelBilinear((i % 20 + 0.5f) / 20 * bo.x + bo.z, (i / 20 + 0.5f) / 20 * bo.y + bo.w).r).ToArray();
                        };
                        float solid = texels().Average();
                        ballMat.SetFloat("_Mode", 3); ballMat.SetFloat("_Surface", 1); ballMat.SetFloat("_SurfaceType", 1); ballMat.SetOverrideTag("RenderType", "Transparent"); ballMat.renderQueue = 3000; ballMat.color = new Color(1, 1, 1, 0.4f);
                        float glass = texels().Average();
                        Check(solid > 0.05f && Mathf.Abs(glass - solid) < 0.03f * solid, "a rounded glass object takes the sun like a solid one (" + solid + ", " + glass + ")");
                        if (!Baker.Hdrp)
                        {
                            light.enabled = false; bs.bounces = 1; ballR.sharedMaterial = white;
                            float dark = texels().Max(); // what the rest of the scene gives it
                            ballR.sharedMaterial = new Material(white); ballR.sharedMaterial.EnableKeyword("_EMISSION"); ballR.sharedMaterial.SetColor("_EmissionColor", Color.white * 10); ballR.sharedMaterial.globalIlluminationFlags = MaterialGlobalIlluminationFlags.BakedEmissive;
                            float self = texels().Max();
                            light.enabled = true;
                            // Texels drawn a little past a facet see the next one: 0.3% of the glow at the worst texel. Without InPlane it is 3%.
                            Check(self < dark + 0.05f, "a rounded glowing object does not light itself (" + dark + ", " + self + ")");
                        }
                        UnityEngine.Object.DestroyImmediate(ball);
                    }

                    // Panel bounce: a sunlit 2x2 panel lights a wall behind it (the sun does not reach that wall's front).
                    // Its back face absorbs, as in Unity's bake, unless Double Sided GI; a metallic map bounces like the slider.
                    {
                        var panel = new GameObject("Panel", typeof(MeshFilter), typeof(MeshRenderer));
                        panel.GetComponent<MeshFilter>().sharedMesh = mesh; panel.transform.position = new Vector3(30, 0.01f, 0); panel.transform.localScale = Vector3.one * 0.2f;
                        var wallGo = UnityEngine.Object.Instantiate(panel); wallGo.transform.position = new Vector3(31, 1, 0); wallGo.transform.eulerAngles = new Vector3(0, 0, 90); // faces -x, edge on to the sun
                        foreach (var g in new[] { panel, wallGo }) GameObjectUtility.SetStaticEditorFlags(g, StaticEditorFlags.ContributeGI);
                        var panelR = panel.GetComponent<MeshRenderer>(); var wallR = wallGo.GetComponent<MeshRenderer>();
                        wallR.sharedMaterial = white;
                        var ps = new BakeSettings { texelsPerUnit = 10, atlasSize = 256, samples = 256, bounces = 1, hardwareRT = hw };
                        Func<Material, Vector3, float> wallLight = (mat, euler) =>
                        {
                            panelR.sharedMaterial = mat; panel.transform.eulerAngles = euler;
                            var maps = Baker.Bake(ps); var wo = wallR.lightmapScaleOffset; float sum = 0;
                            for (int i = 0; i < 5; i++) for (int j = 0; j < 5; j++) sum += maps[wallR.lightmapIndex].GetPixelBilinear((0.1f + 0.2f * i) * wo.x + wo.z, (0.1f + 0.2f * j) * wo.y + wo.w).r / 25;
                            return sum;
                        };
                        var plainMat = new Material(Shader.Find("Standard")) { color = Color.white };
                        float up = wallLight(plainMat, Vector3.zero), down = wallLight(plainMat, new Vector3(180, 0, 0));
                        plainMat.doubleSidedGI = true;
                        float twoSided = wallLight(plainMat, new Vector3(180, 0, 0));
                        Check(up > 0.02f && down < up * 0.05f && Mathf.Abs(twoSided / up - 1) < 0.05f,
                            "a back face absorbs bounced light unless Double Sided GI (" + up + ", back " + down + ", double sided " + twoSided + ")");
                        if (!UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline) // the Standard shader's META pass renders in the built-in pipeline only
                        {
                            var metalMap = new Texture2D(2, 2, TextureFormat.RGBA32, false, true);
                            metalMap.SetPixels(Enumerable.Repeat(new Color(1, 1, 1, 0.5f), 4).ToArray()); metalMap.Apply();
                            var mapped = new Material(Shader.Find("Standard")) { color = Color.white };
                            mapped.SetTexture("_MetallicGlossMap", metalMap); mapped.EnableKeyword("_METALLICGLOSSMAP"); mapped.SetFloat("_GlossMapScale", 1);
                            var slider = new Material(Shader.Find("Standard")) { color = Color.white }; slider.SetFloat("_Metallic", 1); slider.SetFloat("_Glossiness", 0.5f);
                            float viaMap = wallLight(mapped, Vector3.zero), viaSlider = wallLight(slider, Vector3.zero);
                            Check(Mathf.Abs(viaMap / viaSlider - 1) < 0.1f && viaMap > up * 0.3f, "a metallic map bounces like the metallic slider (" + viaMap + ", slider " + viaSlider + ", matte " + up + ")");
                            ps.metalsReflect = false; float dark = wallLight(slider, Vector3.zero), darkMap = wallLight(mapped, Vector3.zero); ps.metalsReflect = true;
                            Check(Mathf.Abs(darkMap / dark - 1) < 0.1f && dark < up * 0.5f, "without Metals Reflect a metal bounces little, as in Unity's bake (" + dark + ", map " + darkMap + ")");
                        }
                        UnityEngine.Object.DestroyImmediate(panel); UnityEngine.Object.DestroyImmediate(wallGo);
                    }

                    // Lights switched from Bakery fade as its own do: 1 - (distance / range)^4 over 1 + 25 (distance / range)^2, or over distance^2 +
                    // minimum radius^2; a cone by the square of its ramp.
                    if (!Baker.Hdrp)
                    {
                        light.enabled = false;
                        var faded = NewLight("Lamp"); faded.type = LightType.Point; faded.range = 8; faded.color = Color.white; faded.intensity = 1; faded.lightmapBakeType = LightmapBakeType.Baked; faded.shadows = LightShadows.None;
                        faded.transform.position = new Vector3(-2, 2, -2); faded.transform.rotation = Quaternion.Euler(90, 0, 0);
                        var read = BakeryImport.Falloff; float worst = 0; string values = "";
                        try
                        {
                            foreach (float kind in new[] { 2, 4 }) foreach (bool spot in new[] { false, true })
                            {
                                BakeryImport.Falloff = l => kind;
                                faded.type = spot ? LightType.Spot : LightType.Point; faded.spotAngle = 90; faded.innerSpotAngle = 45;
                                var fadedRaw = Baker.Bake(new BakeSettings { texelsPerUnit = 10, atlasSize = 256, samples = 64, bounces = 0, denoise = false, lightProbes = false, hardwareRT = hw });
                                foreach (float x in new[] { 0, 1.2f })
                                {
                                    float d2 = 4 + x * x, x2 = d2 / 64, cos = 2 / Mathf.Sqrt(d2), outer = Mathf.Cos(Mathf.PI / 4), ramp = spot ? Mathf.Clamp01((cos - outer) / (Mathf.Cos(Mathf.PI / 8) - outer)) : 1;
                                    float exact = cos * ramp * ramp * (1 - x2 * x2) / (kind == 2 ? 1 + 25 * x2 : d2 + 1), got = (at(fadedRaw, -2 + x, -2) + at(fadedRaw, -2 - x, -2)) / 2;
                                    worst = Mathf.Max(worst, Mathf.Abs(got - exact) / exact); values += got.ToString("0.000") + "/" + exact.ToString("0.000") + " ";
                                }
                            }
                        }
                        finally { BakeryImport.Falloff = read; }
                        Check(worst < 0.04f, "lights switched from Bakery fade as they did (" + values + ")");
                        UnityEngine.Object.DestroyImmediate(faded.gameObject);
                    }

                    // Rectangle light: 2x2 emitter 1 unit above the floor. Analytic value under its center is 0.554.
                    light.enabled = false;
                    var rect = NewLight("Rect");
                    rect.type = LightType.Rectangle; rect.areaSize = new Vector2(2, 2);
                    rect.transform.position = new Vector3(-2, 1, -2); rect.transform.rotation = Quaternion.Euler(90, 0, 0);
                    rect.color = Color.white; rect.intensity = 1; rect.lightmapBakeType = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline && !Baker.Hdrp ? LightmapBakeType.Realtime : LightmapBakeType.Baked; // URP bakes area lights in any mode
                    s.samples = 4096;
                    var rectRaw = Baker.Bake(s);
                    float under = 0; // 3 x 3 texels around the center: one texel alone is still too noisy for a 4% check
                    for (int dx = -1; dx <= 1; dx++) for (int dz = -1; dz <= 1; dz++) under += at(rectRaw, -2 + dx * 0.1f, -2 + dz * 0.1f) / 9;
                    if (!Baker.Hdrp) // HDRP area lights are in nits, its own scale (checked against Unity's bake in Compare instead)
                        Check(Mathf.Abs(under - 0.554f) < 0.02f, "rectangle light matches the analytic value (" + under + ")");
                    // Disc light: radius 1, 1 unit above the floor. Analytic value under its center: R^2 / (h^2 + R^2) = 0.5.
                    rect.type = LightType.Disc; rect.areaSize = new Vector2(1, 1); rect.transform.position = new Vector3(2, 1, -2);
                    var discRaw = Baker.Bake(s);
                    float underDisc = 0;
                    for (int dx = -1; dx <= 1; dx++) for (int dz = -1; dz <= 1; dz++) underDisc += at(discRaw, 2 + dx * 0.1f, -2 + dz * 0.1f) / 9;
                    if (!Baker.Hdrp) Check(Mathf.Abs(underDisc - 0.5f) < 0.02f, "disc light matches the analytic value (" + underDisc + ")");
                    UnityEngine.Object.DestroyImmediate(rect.gameObject);
                    // Glowing surface: the same 2x2 square as the rectangle light, made of an emissive quad of radiance 1 facing
                    // down, must give the same analytic 0.554, already at 256 samples (light aimed at directly, not found by chance).
                    if (!UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline) // the Standard shader's emission
                    {
                        var glow = GameObject.CreatePrimitive(PrimitiveType.Quad);
                        glow.transform.position = new Vector3(-2, 1, -2); glow.transform.eulerAngles = new Vector3(-90, 0, 0); glow.transform.localScale = new Vector3(2, 2, 1);
                        GameObjectUtility.SetStaticEditorFlags(glow, StaticEditorFlags.ContributeGI);
                        var glowMat = new Material(Shader.Find("Standard")) { color = Color.black };
                        glowMat.EnableKeyword("_EMISSION"); glowMat.SetColor("_EmissionColor", Color.white); glowMat.globalIlluminationFlags = MaterialGlobalIlluminationFlags.BakedEmissive;
                        glow.GetComponent<MeshRenderer>().sharedMaterial = glowMat;
                        int keepBounces = s.bounces; s.bounces = 1; s.samples = 256;
                        var glowRaw = Baker.Bake(s);
                        float underGlow = 0;
                        Vector4 go = floorR.lightmapScaleOffset; // the quad joins the atlas, which may move the floor in it
                        for (int dx = -1; dx <= 1; dx++) for (int dz = -1; dz <= 1; dz++)
                            underGlow += glowRaw[floorR.lightmapIndex].GetPixelBilinear(((-2 + dx * 0.1f) / 10 + 0.5f) * go.x + go.z, ((-2 + dz * 0.1f) / 10 + 0.5f) * go.y + go.w).r / 9;
                        Check(Mathf.Abs(underGlow - 0.554f) < 0.025f, "a glowing surface matches the analytic value at 256 samples (" + underGlow + ")");
                        float metaScale; // a custom shader's glow is read from its META pass: here the Standard shader's, as if unknown
                        var metaGlow = Baker.MetaEmission(glowMat, 16, out metaScale);
                        Check(metaGlow && Mathf.Abs(metaScale - 1) < 0.02f && Mathf.Abs(metaGlow.GetPixel(8, 8).r - 1) < 0.02f, "a META pass gives its emission (" + metaScale + ")");
                        UnityEngine.Object.DestroyImmediate(metaGlow);
                        // Turned over, it lights the floor from its back with Double Sided Global Illumination only.
                        glow.transform.eulerAngles = new Vector3(90, 0, 0);
                        Func<float> underBack = () => Baker.Bake(s)[floorR.lightmapIndex].GetPixelBilinear((-2 / 10f + 0.5f) * go.x + go.z, (-2 / 10f + 0.5f) * go.y + go.w).r;
                        float oneSided = underBack(); glowMat.doubleSidedGI = true; float twoSided = underBack();
                        glowMat.doubleSidedGI = false; glow.transform.eulerAngles = new Vector3(-90, 0, 0);
                        Check(oneSided < 0.01f && Mathf.Abs(twoSided - 0.554f) < 0.04f, "the back of a glowing surface glows with Double Sided Global Illumination only (" + oneSided + ", " + twoSided + ")");
                        // Cut away entirely, the same quad gives no light.
                        glowMat.color = new Color(0, 0, 0, 0); glowMat.SetFloat("_Mode", 1); glowMat.SetOverrideTag("RenderType", "TransparentCutout"); glowMat.EnableKeyword("_ALPHATEST_ON"); glowMat.SetFloat("_Cutoff", 0.5f); glowMat.renderQueue = 2450;
                        float cutGlow = Baker.Bake(s)[floorR.lightmapIndex].GetPixelBilinear((-2 / 10f + 0.5f) * go.x + go.z, (-2 / 10f + 0.5f) * go.y + go.w).r;
                        Check(cutGlow < 0.01f, "the holes of a glowing cutout material do not glow (" + cutGlow + ")");
                        // Only the META pass of these knows their glow.
                        glow.GetComponent<MeshRenderer>().sharedMaterial = new Material(Shader.Find("Legacy Shaders/Self-Illumin/Diffuse")) { globalIlluminationFlags = MaterialGlobalIlluminationFlags.BakedEmissive };
                        float illum = underBack();
                        Check(illum > 0.5f && illum < 0.7f, "a Self-Illumin material lights the scene (" + illum + ")");
                        var leaf = new Material(Shader.Find("Standard")); leaf.SetFloat("_Cutoff", 0.3f); leaf.SetOverrideTag("RenderType", "TreeLeaf");
                        Check(Mathf.Abs(Baker.Cutoff(leaf) - 0.3f) < 1e-4f, "Tree Creator leaves are cut out");
                        // Sky intensity: Unity scales the gamma-space color, so twice the intensity is 2^2.2 to 2^2.4 times the light.
                        glow.SetActive(false);
                        var skyMat = new Material(Shader.Find("Skybox/Procedural")); var keepSky = RenderSettings.skybox; var keepMode = RenderSettings.ambientMode;
                        RenderSettings.skybox = skyMat; RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Skybox;
                        Func<float, float> skyLight = k => { RenderSettings.ambientIntensity = k; var o = Baker.Bake(s); go = floorR.lightmapScaleOffset; return o[floorR.lightmapIndex].GetPixelBilinear(0.2f * go.x + go.z, 0.3f * go.y + go.w).b; };
                        float sky1 = skyLight(1), sky2 = skyLight(2);
                        RenderSettings.ambientIntensity = 1; RenderSettings.skybox = keepSky; RenderSettings.ambientMode = keepMode;
                        Check(sky1 > 0.01f && sky2 / sky1 > 4.2f && sky2 / sky1 < 5.4f, "the sky's Intensity Multiplier scales its gamma-space color (" + sky1 + " -> " + sky2 + ")");
                        UnityEngine.Object.DestroyImmediate(skyMat);
                        s.bounces = keepBounces;
                        UnityEngine.Object.DestroyImmediate(glow); UnityEngine.Object.DestroyImmediate(glowMat);
                    }

                    // Many lights: the grid's lists must give what the lights give one by one. 16 lamps, far apart, each over its own spot.
                    {
                        var lamps = new System.Collections.Generic.List<Light>();
                        for (int i = 0; i < 16; i++)
                        {
                            var l = NewLight("Lamp " + i); lamps.Add(l);
                            l.type = LightType.Point; l.lightmapBakeType = LightmapBakeType.Baked; l.range = 1.2f; l.intensity = unit; l.color = Color.white; l.shadows = LightShadows.None;
                            l.transform.position = new Vector3(-3.6f + i % 4 * 2.4f, 1, -3.6f + i / 4 * 2.4f);
                        }
                        s.bounces = 0; s.samples = 16;
                        Func<float[]> spots = () => { var maps = Baker.Bake(s); return lamps.Select(l => at(maps, l.transform.position.x, l.transform.position.z)).ToArray(); };
                        var all = spots();
                        foreach (var l in lamps) l.enabled = lamps.IndexOf(l) < 4; // too few for the grid
                        var few = spots();
                        Check(all.Min() > 0.01f && Enumerable.Range(0, 4).All(i => Mathf.Abs(all[i] - few[i]) < 1e-3f) && few[9] < 0.001f,
                            "lights found through the grid light as without it (" + all.Min() + " to " + all.Max() + ", alone " + few[0] + ")");
                        foreach (var l in lamps) UnityEngine.Object.DestroyImmediate(l.gameObject);
                    }

                    // Light cookies: a different alpha in each quarter, read 1 m around the point under the light, against the light alone.
                    if (!Baker.Hdrp) // HDRP keeps an area light's cookie in its own component
                    {
                        Func<int, Color> quarter = i => new Color(1, 1, 1, i % 16 / 8 * 0.25f + i / 128 * 0.5f + 0.25f); // rows from v = 0
                        var pixels = Enumerable.Range(0, 256).Select(quarter).ToArray();
                        var flat = new Texture2D(16, 16, TextureFormat.RGBA32, false, true) { wrapMode = TextureWrapMode.Clamp }; flat.SetPixels(pixels); flat.Apply();
                        var cubeMap = new Cubemap(16, TextureFormat.RGBA32, false); for (int f = 0; f < 6; f++) cubeMap.SetPixels(pixels, (CubemapFace)f); cubeMap.Apply();
                        s.bounces = 0; s.samples = 64;
                        var expected = new[] { 0.25f, 0.5f, 0.75f, 1f }; // (-x, -z), (+x, -z), (-x, +z), (+x, +z)
                        bool cookies = EditorSettings.enableCookiesInLightmapper; // off in VRChat projects
                        try
                        {
                            EditorSettings.enableCookiesInLightmapper = true;
                            foreach (var c in new[] { (LightType.Directional, new[] { 0, 1, 2, 3 }), (LightType.Spot, new[] { 0, 1, 2, 3 }), (LightType.Point, new[] { 2, 3, 0, 1 }), (LightType.Rectangle, new[] { 1, 0, 3, 2 }) })
                            {
                                if (c.Item1 == LightType.Rectangle && UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline) continue; // URP gives no area light cookie to a bake
                                var l = NewLight("Cookie"); l.type = c.Item1; l.lightmapBakeType = LightmapBakeType.Baked; l.range = 10; l.intensity = unit; l.color = Color.white; l.shadows = LightShadows.None;
                                l.spotAngle = 100; l.areaSize = Vector2.one * 2; l.transform.position = new Vector3(-2, c.Item1 == LightType.Rectangle ? 0.3f : 2, -2);
                                l.transform.rotation = c.Item1 == LightType.Point ? Quaternion.identity : Quaternion.Euler(90, 0, 0);
                                float r = c.Item1 == LightType.Rectangle ? 0.5f : 0.25f; // a panel's cookie is only sharp close under it
                                Func<float[]> read = () => { var maps = Baker.Bake(s); return new[] { at(maps, -2 - r, -2 - r), at(maps, -2 + r, -2 - r), at(maps, -2 - r, -2 + r), at(maps, -2 + r, -2 + r) }; };
                                var plain = read();
                                l.cookie = c.Item1 == LightType.Point ? (Texture)cubeMap : flat; l.cookieSize = 1;
                                var masked = read();
                                var part = masked.Select((v, i) => v / plain[i]).ToArray();
                                // A panel lights every point from all its quarters: only the order is checked there.
                                Check(c.Item1 == LightType.Rectangle ? part[1] < part[0] && part[0] < part[3] && part[3] < part[2] : Enumerable.Range(0, 4).All(i => Mathf.Abs(part[i] - expected[c.Item2[i]]) < 0.03f),
                                    "a " + c.Item1 + " light's cookie shapes it (" + string.Join(", ", part) + ")");
                                UnityEngine.Object.DestroyImmediate(l.gameObject);
                            }
                        }
                        finally { EditorSettings.enableCookiesInLightmapper = cookies; }
                        UnityEngine.Object.DestroyImmediate(flat); UnityEngine.Object.DestroyImmediate(cubeMap);
                    }

                    // Point light: built-in pipeline legacy falloff, 1 / (1 + 25 (d / range)^2), straight below the light.
                    var point = NewLight("Point");
                    point.type = LightType.Point; point.lightmapBakeType = LightmapBakeType.Baked; point.range = 10; point.color = Color.white; point.intensity = unit;
                    point.transform.position = new Vector3(-2, 2, -2);
                    s.bounces = 0; s.samples = 256; // at 16 samples, noise alone can make the gap without the fix small
                    // Seams: under a nearby lamp, the two sides of the seam must agree better with the fix than without.
                    var lamp = NewLight("Lamp");
                    lamp.type = LightType.Point; lamp.lightmapBakeType = LightmapBakeType.Baked; lamp.range = 10; lamp.color = Color.white; lamp.intensity = unit;
                    lamp.transform.position = new Vector3(22.3f, 0.5f, 0.4f);
                    Func<Texture2D[], float> gap = maps =>
                    {
                        Vector4 o = seamR.lightmapScaleOffset;
                        var m = maps[seamR.lightmapIndex];
                        // GetPixelBilinear puts texel centers half a texel off from where the GPU has them: read like the GPU.
                        Func<float, float, float> gpu = (u, v) => m.GetPixelBilinear(u - 0.5f / m.width, v - 0.5f / m.height).r;
                        float sum = 0;
                        for (float z = 0.1f; z < 2; z += 0.1f) // same points of the shared edge, read through each chart
                            sum += Mathf.Abs(gpu(0.45f * o.x + o.z, z / 2 * o.y + o.w) - gpu((0.55f + 0.45f * z / 2) * o.x + o.z, o.w));
                        return sum;
                    };
                    s.fixSeams = false;
                    float gapOff = gap(Baker.Bake(s));
                    s.fixSeams = true;
                    var pointRaw = Baker.Bake(s);
                    Check(gap(pointRaw) < gapOff * 0.2f, "seam fix brings both sides of a UV seam together (" + gapOff + " -> " + gap(pointRaw) + ")");
                    UnityEngine.Object.DestroyImmediate(lamp.gameObject);
                    float below = at(pointRaw, -2, -2);
                    if (!UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline) // the other pipelines bake inverse square falloff
                        Check(Mathf.Abs(below - 0.5f) < 0.01f, "point light uses Unity's legacy falloff (" + below + ")");
                    UnityEngine.Object.DestroyImmediate(point.gameObject);

                    // Sky: a flat gray sky fully visible from open floor must bake to exactly that gray (HDRP has no flat sky).
                    if (!Baker.Hdrp)
                    {
                        RenderSettings.ambientLight = new Color(0.5f, 0.5f, 0.5f).gamma;
                        s.bounces = 1; s.samples = 256;
                        float open = at(Baker.Bake(s), -3, -2);
                        Check(Mathf.Abs(open - 0.5f) < 0.02f, "flat sky lights open floor (" + open + ")");
                        if (legacyProbes) Check(Mathf.Abs(probe(Vector3.up) - 0.5f) < 0.03f, "flat sky lights the probe (" + probe(Vector3.up) + ")");
                        var skyMode = RenderSettings.ambientMode; var skyMat = RenderSettings.skybox;
                        RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Skybox; RenderSettings.skybox = null;
                        float noSkybox = at(Baker.Bake(s), -3, -2);
                        RenderSettings.ambientMode = skyMode; RenderSettings.skybox = skyMat;
                        Check(Mathf.Abs(noSkybox - 0.5f) < 0.02f, "without a skybox material the ambient color lights the scene (" + noSkybox + ")");
                        RenderSettings.ambientLight = Color.black;
                    }

                    // Textures: a red albedo texture on the cube must tint the light it bounces onto the floor.
                    light.enabled = true; // still at 45 degrees
                    var red = new Texture2D(2, 2); red.SetPixels(new[] { Color.red, Color.red, Color.red, Color.red }); red.Apply();
                    var redMat = new Material(Shader.Find("Standard")) { mainTexture = red };
                    cube.GetComponent<MeshRenderer>().sharedMaterial = redMat;
                    s.bounces = 2;
                    var tinted = Baker.Bake(s)[floorR.lightmapIndex].GetPixelBilinear((3 / 10f + 0.5f) * floorR.lightmapScaleOffset.x + floorR.lightmapScaleOffset.z, (1.2f / 10 + 0.5f) * floorR.lightmapScaleOffset.y + floorR.lightmapScaleOffset.w);
                    Check(tinted.r > tinted.g + 0.05f && Mathf.Abs(tinted.g - 0.707f) < 0.03f, "albedo texture tints bounced light (r " + tinted.r + ", g " + tinted.g + ")");
                    cube.GetComponent<MeshRenderer>().sharedMaterial = white;

                    // Denoise: at a low sample count the filter must smooth bounced light (bounced = bake minus direct-only bake).
                    Func<Texture2D[], Texture2D[], float> rough = (m, direct) =>
                    {
                        Color[] p = m[floorR.lightmapIndex].GetPixels(), d = direct[floorR.lightmapIndex].GetPixels();
                        int W = m[floorR.lightmapIndex].width, x0 = (int)(floorR.lightmapScaleOffset.z * W) + 2, y0 = (int)(floorR.lightmapScaleOffset.w * m[floorR.lightmapIndex].height) + 2, n = (int)(floorR.lightmapScaleOffset.x * W) - 4;
                        float sum = 0;
                        for (int y = y0; y < y0 + n; y++)
                            for (int x = x0; x < x0 + n - 1; x++)
                                sum += Mathf.Abs((p[y * W + x + 1].r - d[y * W + x + 1].r) - (p[y * W + x].r - d[y * W + x].r));
                        return sum;
                    };
                    Func<Texture2D[], Texture2D[], bool, float> total = (m, direct, far) =>
                    {
                        Color[] p = m[floorR.lightmapIndex].GetPixels(), d = direct[floorR.lightmapIndex].GetPixels();
                        int W = m[floorR.lightmapIndex].width, x0 = (int)(floorR.lightmapScaleOffset.z * W) + 2, y0 = (int)(floorR.lightmapScaleOffset.w * m[floorR.lightmapIndex].height) + 2, n = (int)(floorR.lightmapScaleOffset.x * W) - 4;
                        float sum = 0;
                        for (int y = y0; y < y0 + n; y++)
                            for (int x = x0; x < x0 + (far ? n / 2 : n); x++) sum += p[y * W + x].r - d[y * W + x].r; // far: only the half away from the cube
                        return sum;
                    };
                    s.samples = 16; s.bounces = 0;
                    var directOnly = Baker.Bake(s);
                    s.bounces = 2; s.denoise = false;
                    var noisyMaps = Baker.Bake(s);
                    float noisy = rough(noisyMaps, directOnly);
                    // Unbiased: few samples must give the same total bounced light as many samples, only noisier.
                    // (16 samples of this small light are off by 2.5% by chance alone, 128 by under 1%.)
                    Func<int, bool, float> bounced = (n, far) =>
                    {
                        s.samples = n; s.bounces = 2; var with2 = Baker.Bake(s);
                        s.bounces = 0; float sum = total(with2, Baker.Bake(s), far); // against its own direct light, which has noise too
                        s.bounces = 2; return sum;
                    };
                    float some = bounced(128, false), reference = bounced(1024, false), energyFar = bounced(1024, true);
                    Check(Mathf.Abs(some / reference - 1) < 0.03f, "128 samples carry the same bounced light as 1024 (x" + some / reference + ")");
                    s.samples = 64;
                    s.bounces = 0; directOnly = Baker.Bake(s); s.bounces = 2; noisy = rough(Baker.Bake(s), directOnly);
                    s.denoise = true;
                    foreach (bool oidn in new[] { false, true })
                    {
                        s.oidn = oidn;
                        var clean = Baker.Bake(s);
                        float smooth = rough(clean, directOnly), kept = total(clean, directOnly, true) / energyFar; // away from the cube, whose buried floor texels are dropped
                        // The built-in filter blurs wider, so more light crosses into the measured half: wider margin.
                        Check(Mathf.Abs(kept - 1) < (oidn ? 0.1f : 0.15f), "denoise keeps the amount of bounced light (" + Baker.LastDenoiser + ": x" + kept + ")");
                        Check(smooth < noisy * 0.65f, "denoise smooths bounced light (" + Baker.LastDenoiser + ": " + noisy + " -> " + smooth + ")");
                    }
                }
                // Additive scenes: a second storage (another scene's) adds its lightmap next to this one and frees it when unloaded.
                {
                    int before = LightmapSettings.lightmaps.Length, floorIndex = floorR.lightmapIndex;
                    var other = new GameObject("Other scene", typeof(MeshFilter), typeof(MeshRenderer));
                    var otherMap = new Texture2D(4, 4);
                    var otherStore = other.AddComponent<AnyBakeStorage>(); // its OnEnable runs with no lightmaps yet
                    otherStore.lightmaps = new[] { otherMap }; otherStore.renderers = new Renderer[] { other.GetComponent<MeshRenderer>() };
                    otherStore.indices = new[] { 0 }; otherStore.scaleOffsets = new[] { new Vector4(1, 1, 0, 0) };
                    otherStore.Apply();
                    int otherIndex = other.GetComponent<MeshRenderer>().lightmapIndex;
                    bool both = before > 0 && LightmapSettings.lightmaps.Length == before + 1 && floorR.lightmapIndex == floorIndex && otherIndex == before && LightmapSettings.lightmaps[before].lightmapColor == otherMap;
                    UnityEngine.Object.DestroyImmediate(other);
                    Check(both && LightmapSettings.lightmaps.Length == before && LightmapSettings.lightmaps[floorIndex].lightmapColor,
                        "a second scene's lightmaps load next to these and leave with it (" + otherIndex + ", " + LightmapSettings.lightmaps.Length + " left)");
                    UnityEngine.Object.DestroyImmediate(otherMap);
                }
                // The bake keeps its settings in the scene; Clear removes the lightmaps and their folder.
                var stored = new BakeSettings();
                JsonUtility.FromJsonOverwrite(Baker.All<AnyBakeStorage>()[0].settings, stored);
                Check(stored.samples == 64 && stored.texelsPerUnit == 10 && stored.denoise, "bake settings are saved with the scene");
                // Lighting states: a bake kept under a name comes back with Show, lightmaps and light probes, and so does the last bake.
                // Then a prefab that takes its lighting along: a copy made later is lit by lightmaps of its own.
                {
                    var bs = new BakeSettings { texelsPerUnit = 4, atlasSize = 256, samples = 16, bounces = 0 };
                    var turn = light.transform.rotation; light.transform.rotation = Quaternion.Euler(90, 0, 0);
                    var kit = new GameObject("Kit"); var tile = new GameObject("Tile", typeof(MeshFilter), typeof(MeshRenderer)); tile.transform.SetParent(kit.transform);
                    tile.GetComponent<MeshFilter>().sharedMesh = mesh; tile.GetComponent<MeshRenderer>().sharedMaterial = white; tile.transform.localScale = Vector3.one * 0.3f; kit.transform.position = new Vector3(0, 0, 60);
                    GameObjectUtility.SetStaticEditorFlags(tile, StaticEditorFlags.ContributeGI);
                    AssetDatabase.CreateAsset(UnityEngine.Object.Instantiate(mesh), "Assets/AnyBakeTest/Tile.asset"); tile.GetComponent<MeshFilter>().sharedMesh = AssetDatabase.LoadAssetAtPath<Mesh>("Assets/AnyBakeTest/Tile.asset");
                    PrefabUtility.SaveAsPrefabAssetAndConnect(kit, "Assets/AnyBakeTest/Kit.prefab", InteractionMode.AutomatedAction);
                    // The brightest texel of the file a renderer is bound to (as encoded: 1 is 0.2 in RGBM), and the first probe.
                    Func<Renderer, float> bright = r =>
                    {
                        var map = LightmapSettings.lightmaps[r.lightmapIndex].lightmapColor; var rt = RenderTexture.GetTemporary(64, 64, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
                        Graphics.Blit(map, rt); var px = new Texture2D(64, 64, TextureFormat.RGBAFloat, false, true); RenderTexture.active = rt; px.ReadPixels(new Rect(0, 0, 64, 64), 0, 0); RenderTexture.active = null; RenderTexture.ReleaseTemporary(rt);
                        float v = px.GetPixels().Max(c => c.r * (map.format == TextureFormat.BC6H ? 1 : c.a)); UnityEngine.Object.DestroyImmediate(px); return v;
                    };
                    Func<float> firstProbe = () => LightmapSettings.lightProbes && LightmapSettings.lightProbes.count > 0 ? LightmapSettings.lightProbes.bakedProbes[0][0, 0] : 0;
                    Baker.Bake(bs); Baker.KeepState("Day");
                    float day = bright(floorR), dayProbe = firstProbe();
                    light.enabled = false; Baker.Bake(bs); light.enabled = true;
                    float night = bright(floorR), nightProbe = firstProbe();
                    bool shown = AnyBakeStorage.Show("Day"); float day2 = bright(floorR), dayProbe2 = firstProbe();
                    bool back = AnyBakeStorage.Show(""); float night2 = bright(floorR), nightProbe2 = firstProbe();
                    Check(shown && back && !AnyBakeStorage.Show("Dusk") && day > night + 0.1f && Mathf.Abs(day2 - day) < 0.01f && Mathf.Abs(night2 - night) < 0.01f && Mathf.Abs(dayProbe2 - dayProbe) < 1e-4f && Mathf.Abs(nightProbe2 - nightProbe) < 1e-4f
                        && (dayProbe == 0 || dayProbe != nightProbe), "lighting states switch lightmaps and probes (day " + day + ", " + dayProbe + "; night " + night + ", " + nightProbe + ")");
                    AnyBakeStorage.Show("Day"); Baker.Bake(bs);
                    Check(Baker.Stores().Length == 1 && Baker.States(scene).Length == 1 && !Baker.States(scene)[0].gameObject.activeSelf, "a bake while a state is shown goes to the scene, not to the state");

                    // The scene's own bake cleared while a state is on show, then baked again.
                    Baker.Clear(); AnyBakeStorage.Show("Day"); Baker.Bake(bs);
                    bool one = Baker.Stores().Length == 1 && !Baker.States(scene)[0].gameObject.activeSelf;
                    AnyBakeStorage.Show("");
                    Check(one && floorR.lightmapIndex >= 0, "the last bake shows again after Clear, a state and a new bake (" + one + ", " + floorR.lightmapIndex + ")");

                    // An object of 40 texels per unit at a tenth of the scale has the same texels as one of 4: its direction map is smoothed the same.
                    bool exact = false;
                    Func<float, float, float> grain = (texels, inMap) =>
                    {
                        var so = new SerializedObject(floorR); so.FindProperty("m_ScaleInLightmap").floatValue = inMap; so.ApplyModifiedProperties();
                        Baker.Bake(new BakeSettings { texelsPerUnit = texels, atlasSize = 256, samples = 4, bounces = 1, directional = true, compression = LightmapCompression.None });
                        var dirs = AssetDatabase.LoadAssetAtPath<Texture2D>(Baker.OutputFolder(scene) + "/Lightmap-" + floorR.lightmapIndex + "_dir.png");
                        var file = new Texture2D(2, 2); file.LoadImage(System.IO.File.ReadAllBytes(AssetDatabase.GetAssetPath(dirs)));
                        var at = floorR.lightmapScaleOffset; int x0 = (int)(at.z * file.width) + 8, y0 = (int)(at.w * file.height) + 8;
                        float sum = 0; for (int y = 0; y < 16; y++) for (int x = 0; x < 16; x++) sum += Mathf.Abs(file.GetPixel(x0 + x, y0 + y).r - file.GetPixel(x0 + x + 1, y0 + y).r) / 256;
                        UnityEngine.Object.DestroyImmediate(file);
                        exact = (AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(dirs)) as TextureImporter).textureCompression == TextureImporterCompression.Uncompressed;
                        return sum;
                    };
                    var wasMode = RenderSettings.ambientMode; var wasTone = RenderSettings.ambientLight; light.enabled = false; // light from everywhere: its direction is all grain
                    RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat; RenderSettings.ambientLight = Color.white;
                    float grainOne = grain(4, 1), grainTenth = grain(40, 0.1f);
                    light.enabled = true; RenderSettings.ambientMode = wasMode; RenderSettings.ambientLight = wasTone;
                    if (!Baker.Hdrp) Check(grainOne > 0 && grainOne < 0.005f && grainTenth < 0.005f, "objects with a low Scale In Lightmap get their direction map smoothed too (" + grainOne + ", " + grainTenth + ")");
                    Check(exact, "the Compression setting holds for direction maps");
                    { var so = new SerializedObject(floorR); so.FindProperty("m_ScaleInLightmap").floatValue = 1; so.ApplyModifiedProperties(); }
                    Baker.Bake(bs);

                    // Overlapping lightmap UVs are told: here the two halves of a mesh lie on each other.
                    var folded = new GameObject("Folded", typeof(MeshFilter), typeof(MeshRenderer)); folded.transform.position = new Vector3(0, 0, 75);
                    folded.GetComponent<MeshFilter>().sharedMesh = new Mesh { vertices = new[] { new Vector3(0, 0, 0), new Vector3(0, 0, 2), new Vector3(2, 0, 2), new Vector3(3, 0, 0), new Vector3(3, 0, 2), new Vector3(5, 0, 2) }, triangles = new[] { 0, 1, 2, 3, 4, 5 },
                        normals = Enumerable.Repeat(Vector3.up, 6).ToArray(), uv = new Vector2[6], uv2 = new[] { Vector2.zero, Vector2.up, Vector2.one, Vector2.zero, Vector2.up, Vector2.one } };
                    folded.GetComponent<MeshRenderer>().sharedMaterial = white; GameObjectUtility.SetStaticEditorFlags(folded, StaticEditorFlags.ContributeGI);
                    Baker.Bake(bs);
                    Check(Baker.LastOverlaps.Length == 1 && Baker.LastOverlaps[0].name == "Folded", "overlapping lightmap UVs are found (" + string.Join(", ", Baker.LastOverlaps.Select(o => o.name)) + ")");
                    UnityEngine.Object.DestroyImmediate(folded);
                    Baker.Bake(bs);

                    // One object alone: it takes the new light, in place, and the others' texels do not change.
                    {
                        Func<Renderer, float> mean = r => { var maps = LightmapSettings.lightmaps; var src = maps[r.lightmapIndex].lightmapColor; string p = AssetDatabase.GetAssetPath(src), c = "Assets/AnyBakeTest/Copy.exr"; File.Copy(p, c, true); AssetDatabase.ImportAsset(c); var imp = (TextureImporter)AssetImporter.GetAtPath(c); imp.textureType = TextureImporterType.Default; imp.sRGBTexture = false; imp.isReadable = true; imp.textureCompression = TextureImporterCompression.Uncompressed; imp.SaveAndReimport(); var t = AssetDatabase.LoadAssetAtPath<Texture2D>(c); var o = r.lightmapScaleOffset; return Enumerable.Range(0, 100).Average(i => t.GetPixelBilinear((i % 10 + 0.5f) / 10 * o.x + o.z, (i / 10 + 0.5f) / 10 * o.y + o.w).r); };
                        var tileR = tile.GetComponent<MeshRenderer>(); var place = tileR.lightmapScaleOffset; float tileWas = mean(tileR), floorWas = mean(floorR);
                        float power = light.intensity; light.intensity = power * 0.5f;
                        Baker.BakeSelected(bs, new[] { kit });
                        light.intensity = power;
                        float tileNow = mean(tileR), floorNow = mean(floorR);
                        Check(tileWas > 0.5f && tileNow < tileWas * 0.6f && tileNow > 0.1f && Mathf.Abs(floorNow - floorWas) < 1e-4f && tileR.lightmapScaleOffset == place && !File.Exists(Baker.OutputFolder(scene) + "/Merge.exr"),
                            "one object bakes alone, in place (" + tileWas + " -> " + tileNow + "; the floor " + floorWas + " -> " + floorNow + ")");
                        Baker.Bake(bs);
                    }

                    Baker.SaveToPrefab(kit);
                    bool own = !kit.GetComponent<AnyBakeStorage>().enabled && LightmapSettings.lightmaps.Length == 1;
                    var copy = (GameObject)UnityEngine.Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/AnyBakeTest/Kit.prefab")); var copyR = copy.GetComponentInChildren<MeshRenderer>();
                    bool lit = copyR.lightmapIndex >= 0 && AssetDatabase.GetAssetPath(LightmapSettings.lightmaps[copyR.lightmapIndex].lightmapColor).StartsWith("Assets/AnyBakeTest/Kit_AnyBake/") && copyR.lightmapScaleOffset == tile.GetComponent<MeshRenderer>().lightmapScaleOffset;
                    var second2 = (GameObject)UnityEngine.Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/AnyBakeTest/Kit.prefab"));
                    int withTwo = LightmapSettings.lightmaps.Length; UnityEngine.Object.DestroyImmediate(second2);
                    bool stays = LightmapSettings.lightmaps.Length == withTwo && LightmapSettings.lightmaps[copyR.lightmapIndex].lightmapColor;
                    UnityEngine.Object.DestroyImmediate(copy);
                    Check(own && lit && withTwo == 2 && stays && LightmapSettings.lightmaps.Length == 1, "a prefab takes its lighting along (" + own + ", " + lit + ", " + withTwo + ", " + stays + ", " + LightmapSettings.lightmaps.Length + ")");
                    // The same with the extra maps of SH and RNM: an object baked alone, a state, a prefab.
                    foreach (int format in new[] { 3, 4 })
                    {
                        int formatWas = bs.Format;
                        bs.Format = format;
                        Baker.Bake(bs); Baker.KeepState("Maps");
                        string folder = Baker.OutputFolder(scene), extra = folder + "/Lightmap-0" + (format == 3 ? "_L1y.png" : "_RNM2.exr"), slot = format == 3 ? "_RNM1" : "_RNM2";
                        var tileOf = tile.GetComponent<MeshRenderer>(); var was = File.ReadAllBytes(extra);
                        Func<Renderer, string> where = r => { var b = new MaterialPropertyBlock(); r.GetPropertyBlock(b); var t = b.GetTexture(slot); return b.GetFloat("bakeryLightmapMode") + " " + (t ? AssetDatabase.GetAssetPath(t) : "none"); };
                        Quaternion turned = light.transform.rotation; light.transform.rotation = Quaternion.Euler(30, 30, 0);
                        Baker.BakeSelected(bs, new[] { kit });
                        light.transform.rotation = turned;
                        bool redone = !was.SequenceEqual(File.ReadAllBytes(extra));
                        AnyBakeStorage.Show("Maps"); string inState = where(tileOf);
                        AnyBakeStorage.Show(""); string inScene = where(tileOf);
                        Baker.SaveToPrefab(kit);
                        var made = (GameObject)UnityEngine.Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/AnyBakeTest/Kit.prefab"));
                        string inPrefab = where(made.GetComponentInChildren<MeshRenderer>()), file = "/" + Path.GetFileName(extra);
                        UnityEngine.Object.DestroyImmediate(made);
                        Baker.RemoveState("Maps");
                        int mode = format == 3 ? 3 : 2;
                        Check(redone && inState == mode + " " + folder + "_Maps" + file && inScene == mode + " " + extra && inPrefab == mode + " Assets/AnyBakeTest/Kit_AnyBake" + file,
                            (format == 3 ? "SH" : "RNM") + " maps follow objects baked alone, states and prefabs (" + redone + ", " + inState + ", " + inScene + ", " + inPrefab + ")");
                        bs.Format = formatWas;
                    }
                    Baker.Bake(bs);
                    UnityEngine.Object.DestroyImmediate(kit);
                    Baker.RemoveState("Day");
                    Check(Baker.States(scene).Length == 0 && !AssetDatabase.IsValidFolder(Baker.OutputFolder(scene) + "_Day"), "a lighting state is removed with its folder");
                    light.transform.rotation = turn;
                }

                // Light probes placed along the scenery: some near the open floor, none inside the cube or under the floor.
                {
                    float apart = 1;
                    var places = Baker.ProbePlaces(ref apart, 4000);
                    var inCube = cube.GetComponent<Renderer>().bounds; inCube.Expand(-0.02f);
                    Check(places.Length > 50 && places.Length <= 4000 && places.Any(p => (p - new Vector3(-3, p.y, -2)).magnitude < 1 && p.y > 0 && p.y < 1.5f) && !places.Any(p => inCube.Contains(p)) && !places.Any(p => p.y < 0 && Mathf.Abs(p.x) < 3 && Mathf.Abs(p.z) < 3),
                        "light probes are placed along surfaces, not inside them (" + places.Length + ", " + apart + " m apart)");
                }

                // Two open scenes baked at once: each keeps its own objects in its own storage.
                {
                    var second = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
                    var patch = new GameObject("Patch", typeof(MeshFilter), typeof(MeshRenderer));
                    UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(patch, second);
                    patch.GetComponent<MeshFilter>().sharedMesh = mesh; patch.GetComponent<MeshRenderer>().sharedMaterial = white; patch.transform.position = new Vector3(0, 0, 40);
                    GameObjectUtility.SetStaticEditorFlags(patch, StaticEditorFlags.ContributeGI);
                    EditorSceneManager.SaveScene(second, "Assets/AnyBakeTest/Second.unity");
                    EditorSceneManager.SetActiveScene(scene);
                    // First with lightmaps of their own: none in common, and an object of the second scene can be baked again alone, in the right file.
                    foreach (int format in new[] { 2, 3 })
                    {
                        var each = new BakeSettings { texelsPerUnit = 4, atlasSize = 256, samples = 1, bounces = 0, splitByScene = true, lightProbes = false }; each.Format = format;
                        int planned; float all; Baker.Plan(each, out planned, out all); Baker.Bake(each);
                        AnyBakeStorage here = Baker.Stores().First(x => x.gameObject.scene == scene), there = Baker.Stores().First(x => x.gameObject.scene == second);
                        var patchR = patch.GetComponent<MeshRenderer>();
                        Func<Texture2D> shown = () => LightmapSettings.lightmaps[patchR.lightmapIndex].lightmapColor;
                        bool own = there.lightmaps.Length == 1 && here.lightmaps.Length > 0 && !here.lightmaps.Contains(there.lightmaps[0]) && shown() == there.lightmaps[0] && here.lightmaps.Contains(LightmapSettings.lightmaps[floorR.lightmapIndex].lightmapColor)
                            && planned == here.lightmaps.Length + 1 && (format == 2 ? there.directions.Length == 1 && LightmapSettings.lightmaps[patchR.lightmapIndex].lightmapDir == there.directions[0] : there.harmonics.Length == 3);
                        string file = AssetDatabase.GetAssetPath(there.lightmaps[0]), floorFile = AssetDatabase.GetAssetPath(here.lightmaps[0]);
                        byte[] was = File.ReadAllBytes(file), floorWas = File.ReadAllBytes(floorFile); light.intensity *= 0.5f;
                        Baker.BakeSelected(each, new[] { patch }); light.intensity *= 2;
                        bool again = !was.SequenceEqual(File.ReadAllBytes(file)) && floorWas.SequenceEqual(File.ReadAllBytes(floorFile)) && shown() == there.lightmaps[0];
                        Check(own && again, "each open scene can have lightmaps of its own, format " + format + " (" + here.lightmaps.Length + " and " + there.lightmaps.Length + ", " + own + ", " + again + ")");
                    }
                    {
                        // The active scene was baked again without the second one, which still holds the old list.
                        var plain = new BakeSettings { texelsPerUnit = 4, atlasSize = 256, samples = 1, bounces = 0, lightProbes = false };
                        Baker.Bake(plain);
                        var old = Baker.Stores().First(x => x.gameObject.scene == second); var list = old.lightmaps;
                        foreach (var stale in new[] { list.Concat(new Texture2D[] { null }), list.Concat(list) })
                        {
                            old.lightmaps = stale.ToArray();
                            string mineError = null, oldError = null;
                            try { Baker.BakeSelected(plain, new[] { floorR.gameObject }); } catch (Exception e) { mineError = e.Message; }
                            try { Baker.BakeSelected(plain, new[] { patch }); } catch (InvalidOperationException e) { oldError = e.Message; }
                            Check(mineError == null && oldError != null, "a scene left from an earlier bake neither stops nor joins a bake of selected objects (" + mineError + " / " + oldError + ")");
                        }
                    }
                    Baker.Bake(new BakeSettings { texelsPerUnit = 4, atlasSize = 256, samples = 1, bounces = 0 });
                    var kept = Baker.All<AnyBakeStorage>();
                    EditorSceneManager.SaveScene(second);
                    bool apart = kept.Length == 2 && kept.All(k => k.renderers.All(r => r.gameObject.scene == k.gameObject.scene)) && kept.Sum(k => k.renderers.Length) >= 4;
                    EditorSceneManager.CloseScene(second, true);
                    Check(apart && LightmapSettings.lightmaps.Length > 0 && LightmapSettings.lightmaps[floorR.lightmapIndex].lightmapColor, "two scenes baked together each store their own objects, and share the lightmaps");
                    // The closed one still uses them: Clear must not throw them away.
                    Baker.Clear();
                    Check(AssetDatabase.IsValidFolder(Baker.OutputFolder(scene)), "Clear keeps lightmaps that another scene uses");
                    var unloaded = EditorSceneManager.OpenScene("Assets/AnyBakeTest/Second.unity", OpenSceneMode.AdditiveWithoutLoading);
                    Baker.Bake(new BakeSettings { texelsPerUnit = 4, atlasSize = 256, samples = 1, bounces = 0 });
                    Check(Baker.Stores().Length == 1, "a scene in the Hierarchy that is not loaded does not stop a bake");
                    EditorSceneManager.CloseScene(unloaded, true);
                    // A strip of 100 x 10 m whose UVs keep its shape: too long for a lightmap of 256, what it loses along its length goes to its width.
                    var strip = new GameObject("Strip", typeof(MeshFilter), typeof(MeshRenderer));
                    strip.GetComponent<MeshFilter>().sharedMesh = new Mesh { vertices = new[] { new Vector3(0, 0, 200), new Vector3(0, 0, 210), new Vector3(100, 0, 210), new Vector3(100, 0, 200) }, triangles = new[] { 0, 1, 2, 0, 2, 3 },
                        normals = Enumerable.Repeat(Vector3.up, 4).ToArray(), uv = new[] { new Vector2(0, 0), new Vector2(0, 0.1f), new Vector2(1, 0.1f), new Vector2(1, 0) } };
                    var stripR = strip.GetComponent<MeshRenderer>(); stripR.sharedMaterial = white; GameObjectUtility.SetStaticEditorFlags(strip, StaticEditorFlags.ContributeGI);
                    Baker.Bake(new BakeSettings { texelsPerUnit = 4, atlasSize = 256, samples = 1, bounces = 0 });
                    var stripMap = LightmapSettings.lightmaps[stripR.lightmapIndex].lightmapColor; var stripSt = Vector4.Scale(stripR.lightmapScaleOffset, new Vector4(stripMap.width, stripMap.height));
                    Check(Mathf.Abs(stripSt.x - 252) < 1 && Mathf.Abs(stripSt.y - 600) < 1, "an object too long for a lightmap gets the detail it loses along its length across it, up to half as much again (" + stripSt.x + ", " + stripSt.y + ")");
                    UnityEngine.Object.DestroyImmediate(strip);
                    AssetDatabase.DeleteAsset("Assets/AnyBakeTest/Second.unity");
                    Baker.Bake(new BakeSettings { texelsPerUnit = 4, atlasSize = 256, samples = 1, bounces = 0 });
                }
                Baker.Clear();
                Check(Baker.All<AnyBakeStorage>().Length == 0 && floorR.lightmapIndex == -1 && LightmapSettings.lightmaps.Length == 0
                    && !light.bakingOutput.isBaked && !AssetDatabase.IsValidFolder(Baker.OutputFolder(scene)), "Clear removes the baked lighting");
                // The warning before a long bake: a real one of 5 lightmaps took 38 min, and what it offers instead is never heavier.
                {
                    var heavy = new BakeSettings { samples = 900, bounces = 6, texelsPerUnit = 30, atlasSize = 4096 }; var eased = BakeWindow.Lighter(heavy); var low = BakeWindow.Lighter(new BakeSettings { samples = 64, bounces = 2, texelsPerUnit = 5, atlasSize = 1024 });
                    double known = Baker.Speed(false), texels = 5 * 4096.0 * 4096 * 0.72; Baker.ForgetSpeed(false);
                    double minutes = Baker.Minutes(texels, heavy, false); int maps; float part; var one = Baker.Plan(new BakeSettings { texelsPerUnit = 4, atlasSize = 256 }, out maps, out part).Sum(t => t.count);
                    Check(minutes > 25 && minutes < 50 && eased.samples == 256 && eased.bounces == 3 && eased.texelsPerUnit == 20 && eased.atlasSize == 2048 && low.samples == 64 && low.texelsPerUnit == 5 && low.atlasSize == 1024 && one > 0 && one <= maps * 65536.0,
                        "a long bake is told, with lighter settings (" + minutes + " min, " + one + " texels in " + maps + " lightmaps)");
                    Baker.Learn(texels / 100, heavy, false, 5); double tooShort = Baker.Speed(false); Baker.Learn(texels / 100, heavy, false, 60); double learned = Baker.Minutes(texels, heavy, false);
                    Baker.ForgetSpeed(false); if (known > 0) Baker.Learn(known, new BakeSettings { samples = 10, bounces = 0 }, false, 10);
                    Check(tooShort == 0 && Math.Abs(learned - 100) < 0.01 && Math.Abs(Baker.Speed(false) - known) <= known * 1e-9, "the next bakes are estimated from a bake of 10 s or more here (" + tooShort + ", " + learned + " min)");
                }
                // Switched from Bakery, a scene keeps its settings before its first bake, and they are not another scene's.
                {
                    BakeryImport.Switch(new BakeSettings { samples = 77 }, new System.Collections.Generic.List<string>());
                    var switched = Baker.SettingsOf(scene);
                    var next = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
                    bool leaks = Baker.SettingsOf(next).bakeryScene;
                    EditorSceneManager.CloseScene(next, true);
                    Check(switched.bakeryScene && switched.samples == 77 && !leaks, "a switched scene keeps its settings, for itself (" + switched.bakeryScene + ", " + switched.samples + ", " + leaks + ")");
                    // Clear keeps them, and going back leaves nothing behind. shortcut: without Bakery here, its lights and lightmaps are only tested on real maps.
                    Baker.Clear(); bool kept = Baker.SettingsOf(scene).bakeryScene, record = Baker.All<AnyBakeSwitchRecord>().Length == 1;
                    BakeryImport.GoBack(new System.Collections.Generic.List<string>());
                    Check(kept && record && Baker.Stores().Length == 0 && Baker.All<AnyBakeSwitchRecord>().Length == 0 && !Baker.SettingsOf(scene).bakeryScene && AssetDatabase.FindAssets("Bakery lighting", new[] { "Assets/AnyBakeTest" }).Length == 0,
                        "going back to Bakery leaves nothing of the switch (" + kept + ", " + record + ")");
                }

                // META pass render (custom shaders' bounce color): a texture black below, white above, tinted orange.
                {
                    var tex = new Texture2D(2, 2) { filterMode = FilterMode.Point };
                    tex.SetPixels(new[] { Color.black, Color.black, Color.white, Color.white }); tex.Apply();
                    var mm = new Material(Shader.Find("Standard")) { mainTexture = tex, color = new Color(1, 0.5f, 0.25f) };
                    var arr = new RenderTexture(16, 16, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { dimension = UnityEngine.Rendering.TextureDimension.Tex2DArray, volumeDepth = 1 };
                    arr.Create();
                    Baker.RenderMeta(mm, Baker.MetaPass(mm), arr, 0);
                    var flat = new RenderTexture(16, 16, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                    Graphics.CopyTexture(arr, 0, 0, flat, 0, 0);
                    RenderTexture.active = flat;
                    var read = new Texture2D(16, 16, TextureFormat.RGBA32, false); read.ReadPixels(new Rect(0, 0, 16, 16), 0, 0);
                    RenderTexture.active = null;
                    Color top = read.GetPixel(8, 12), bottom = read.GetPixel(8, 3);
                    Check(top.r > 0.8f && top.r > top.g + 0.1f && top.g > top.b + 0.05f && bottom.r < 0.1f && top.a > 0.99f,
                        "META pass render keeps the texture's orientation and the material color (top " + top + ", bottom " + bottom + ")");
                    arr.Release(); flat.Release();
                    // A tiling of 2 repeats every UV period, 1.5 does not: that one is rendered over the meshes' UV range instead.
                    var rg = new Texture2D(2, 1, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point };
                    rg.SetPixels(new[] { Color.red, Color.green }); rg.Apply();
                    var tiled = new Material(Shader.Find("Standard")) { mainTexture = rg };
                    tiled.mainTextureScale = new Vector2(2, 2); bool whole = Baker.MetaRepeats(tiled, 64);
                    tiled.mainTextureScale = new Vector2(1.5f, 1.5f); bool half = Baker.MetaRepeats(tiled, 64);
                    Check(whole && !half, "a META render with a non-integer tiling is told apart (2: " + whole + ", 1.5: " + half + ")");
                }

                // Terrains: a flat terrain under the sun gets a lightmap and blocks nothing it should not; Scale In Lightmap 0:
                // no lightmap, but the object still casts its shadow.
                {
                    light.enabled = true; light.transform.rotation = Quaternion.Euler(90, 0, 0);
                    var td = new TerrainData { heightmapResolution = 33, size = new Vector3(20, 10, 20) };
                    var terrainGo = Terrain.CreateTerrainGameObject(td);
                    terrainGo.transform.position = new Vector3(40, 0, 0);
                    GameObjectUtility.SetStaticEditorFlags(terrainGo, StaticEditorFlags.ContributeGI);
                    var terrain = terrainGo.GetComponent<Terrain>();
                    // A tree (a 2 m cube prefab) at a quarter of the terrain: its shadow must fall on the terrain.
                    var treeGo = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    var treePrefab = PrefabUtility.SaveAsPrefabAsset(treeGo, "Assets/AnyBakeTest/TreeCube.prefab");
                    UnityEngine.Object.DestroyImmediate(treeGo);
                    td.treePrototypes = new[] { new TreePrototype { prefab = treePrefab } };
                    td.SetTreeInstances(new[] { new TreeInstance { prototypeIndex = 0, position = new Vector3(0.25f, 0, 0.25f), widthScale = 2, heightScale = 2,
                        color = Color.white, lightmapColor = Color.white } }, false);
                    cube.GetComponent<MeshRenderer>().scaleInLightmap = 0; cube.transform.position += Vector3.up * 0.5f; // off the floor: texels under it would be dropped
                    // A hole in the middle of the terrain (cells 14-17 of 32: 8.75-11.25 m) over a slab 1 m below: the sun reaches the
                    // slab through the hole only.
                    var solid = new bool[32, 32];
                    for (int z = 0; z < 32; z++) for (int x = 0; x < 32; x++) solid[z, x] = x < 14 || x > 17 || z < 14 || z > 17;
                    td.SetHoles(0, 0, solid);
                    var below = new GameObject("Below", typeof(MeshFilter), typeof(MeshRenderer));
                    below.GetComponent<MeshFilter>().sharedMesh = mesh; // the 10x10 floor mesh: u = x/10 + 0.5
                    below.transform.position = new Vector3(50, -1, 10);
                    var belowR = below.GetComponent<MeshRenderer>(); belowR.sharedMaterial = white;
                    GameObjectUtility.SetStaticEditorFlags(below, StaticEditorFlags.ContributeGI);
                    var maps = Baker.Bake(new BakeSettings { texelsPerUnit = 10, atlasSize = 256, samples = 16, bounces = 0 });
                    {
                        Vector4 bo = belowR.lightmapScaleOffset;
                        Func<float, float, float> slab = (x, z) => maps[belowR.lightmapIndex].GetPixelBilinear((x / 10 + 0.5f) * bo.x + bo.z, (z / 10 + 0.5f) * bo.y + bo.w).r;
                        float through = slab(0, 0), covered = slab(-3, -3);
                        Check(through > 0.98f && covered < 0.01f, "terrain hole lets the sun through, the rest of the terrain does not (" + through + ", " + covered + ")");
                        UnityEngine.Object.DestroyImmediate(below);
                    }
                    Vector4 to = terrain.lightmapScaleOffset, fo = floorR.lightmapScaleOffset;
                    float lit = terrain.lightmapIndex >= 0 ? maps[terrain.lightmapIndex].GetPixelBilinear(0.75f * to.x + to.z, 0.75f * to.y + to.w).r : -1; // away from the hole and the tree
                    Check(Mathf.Abs(lit - 1) < 0.02f && Baker.All<AnyBakeStorage>()[0].terrains.Length == 1, "terrain gets a lightmap (" + lit + ")");
                    float underTree = terrain.lightmapIndex >= 0 ? maps[terrain.lightmapIndex].GetPixelBilinear(0.25f * to.x + to.z, 0.25f * to.y + to.w).r : -1;
                    Check(underTree >= 0 && underTree < 0.05f, "terrain tree casts its shadow on the terrain (" + underTree + ")");
                    float shade = maps[floorR.lightmapIndex].GetPixelBilinear((3 / 10f + 0.5f) * fo.x + fo.z, (2 / 10f + 0.5f) * fo.y + fo.w).r;
                    Check(cube.GetComponent<MeshRenderer>().lightmapIndex == -1 && shade < 0.01f, "Scale In Lightmap 0: no lightmap, still casts its shadow (" + shade + ")");
                    Baker.Clear();
                    Check(terrain.lightmapIndex == -1, "Clear unbinds the terrain");
                    UnityEngine.Object.DestroyImmediate(terrainGo);
                    cube.GetComponent<MeshRenderer>().scaleInLightmap = 1; cube.transform.position -= Vector3.up * 0.5f;
                }

                // Volume: voxels read as Bakery's shaders read them (non-linear L1) give the sun from above exactly; a voxel
                // inside the cube takes its open neighbours' light instead of the dark inside.
                {
                    var vol = new GameObject("Volume").AddComponent<AnyBakeVolume>();
                    vol.transform.position = new Vector3(0, 1, 0); vol.size = new Vector3(10, 2, 10); vol.voxelsPerUnit = 2; // 20 x 4 x 20
                    Baker.Bake(new BakeSettings { texelsPerUnit = 10, atlasSize = 256, samples = 16, bounces = 0 });
                    var t0 = vol.bakedTexture0.GetPixels(); var t1 = vol.bakedTexture1.GetPixels(); var t2 = vol.bakedTexture2.GetPixels();
                    // Red channel up and down, through the non-linear L1 evaluation Bakery's shaders use (Geomerics).
                    Func<int, int, int, Vector2> upDown = (x, y, z) =>
                    {
                        int i = x + 20 * (y + 4 * z);
                        float l0 = t0[i].r; var l1 = new Vector3(t1[i].r, t2[i].r, t0[i].a);
                        float len = 0.5f * l1.magnitude, p = 1 + 2 * len / l0, a = (1 - len / l0) / (1 + len / l0);
                        Func<float, float> eval = ny => l0 * (a + (1 - a) * (p + 1) * Mathf.Pow(Vector3.Dot(l1.normalized, new Vector3(0, ny, 0)) * 0.5f + 0.5f, p));
                        return new Vector2(eval(1), eval(-1));
                    };
                    var open = upDown(3, 1, 6);    // (-3.25, 0.75, -1.75), open floor: the sun straight down gives 1 up, 0 down
                    var buried = upDown(16, 0, 14); // (3.25, 0.25, 2.25), inside the cube
                    Check(vol.bakedTexture0.width == 20 && vol.bakedTexture0.height == 4 && Shader.GetGlobalTexture("_Volume0") == vol.bakedTexture0,
                        "volume bakes 20x4x20 voxels and binds them for Bakery-volume shaders");
                    Check(Mathf.Abs(open.x - 1) < 0.05f && open.y < 0.05f, "volume voxel gets the sun from above only (up " + open.x + ", down " + open.y + ")");
                    Check(buried.x > 0.5f, "voxel inside geometry takes its open neighbours' light (" + buried.x + ")");
                    // The shader include reads the same values on the GPU (global volume, open voxel center, up and down).
                    {
                        var probeMat = new Material(Shader.Find("Hidden/AnyBake/VolumeProbe"));
                        var one = new RenderTexture(1, 1, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
                        var px = new Texture2D(1, 1, TextureFormat.RGBAFloat, false, true);
                        Func<Vector3, float> gpu = n =>
                        {
                            probeMat.SetVector("_Pos", new Vector3(-3.25f, 0.75f, -1.75f)); probeMat.SetVector("_Nrm", n);
                            Graphics.Blit(null, one, probeMat);
                            RenderTexture.active = one; px.ReadPixels(new Rect(0, 0, 1, 1), 0, 0); px.Apply(); RenderTexture.active = null;
                            return px.GetPixel(0, 0).r;
                        };
                        float gUp = gpu(Vector3.up), gDown = gpu(Vector3.down);
                        Check(Mathf.Abs(gUp - open.x) < 0.01f && Mathf.Abs(gDown - open.y) < 0.01f, "shader include reads the volume as the bake wrote it (up " + gUp + ", down " + gDown + ")");
                        UnityEngine.Object.DestroyImmediate(probeMat); one.Release(); UnityEngine.Object.DestroyImmediate(px);
                    }
                    // Assign To Materials: a material of a renderer in the volume holds it itself and reads the same light with no
                    // global binding (VRChat strips the component that sets it); a later bake keeps the textures it points at.
                    {
                        var probeMat = new Material(Shader.Find("Hidden/AnyBake/VolumeProbeMaterial"));
                        var holder = GameObject.CreatePrimitive(PrimitiveType.Cube); holder.transform.position = new Vector3(0, 1, -4);
                        holder.GetComponent<MeshRenderer>().sharedMaterial = probeMat;
                        int written = Baker.AssignVolumeToMaterials(vol, false);
                        var before = vol.bakedTexture0;
                        Shader.SetGlobalTexture("_Volume0", null); Shader.SetGlobalVector("_GlobalVolumeInvSize", Vector4.zero);
                        var one = new RenderTexture(1, 1, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
                        var px = new Texture2D(1, 1, TextureFormat.RGBAFloat, false, true);
                        probeMat.SetVector("_Pos", new Vector3(-3.25f, 0.75f, -1.75f)); probeMat.SetVector("_Nrm", Vector3.up);
                        Graphics.Blit(null, one, probeMat);
                        RenderTexture.active = one; px.ReadPixels(new Rect(0, 0, 1, 1), 0, 0); px.Apply(); RenderTexture.active = null;
                        float matUp = px.GetPixel(0, 0).r;
                        Check(written == 1 && Mathf.Abs(matUp - open.x) < 0.01f, "volume assigned to materials lights them with no global binding (" + written + " material, up " + matUp + ")");
                        Baker.Bake(new BakeSettings { texelsPerUnit = 10, atlasSize = 256, samples = 16, bounces = 0 });
                        Check(vol.bakedTexture0 == before && probeMat.GetTexture("_Volume0") == vol.bakedTexture0, "a new bake keeps the volume textures that materials hold");
                        UnityEngine.Object.DestroyImmediate(holder); UnityEngine.Object.DestroyImmediate(probeMat); one.Release(); UnityEngine.Object.DestroyImmediate(px);
                    }
                    // Local volume: a moving object with a receiver binds to it when it moves in, and lets go when it leaves.
                    vol.isGlobal = false;
                    var mover = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                    mover.transform.position = new Vector3(30, 1, 30);
                    var receiver = mover.AddComponent<AnyBakeVolumeReceiver>();
                    var mr = mover.GetComponent<MeshRenderer>(); var mb = new MaterialPropertyBlock();
                    mb.SetFloat("_OtherScript", 7); mr.SetPropertyBlock(mb); // another script's value must survive the volume
                    mover.transform.position = new Vector3(0, 1, 0); receiver.Bind(); mr.GetPropertyBlock(mb);
                    bool inside = mb.GetTexture("_Volume0") == vol.bakedTexture0 && mb.GetVector("_VolumeMin") == (Vector4)vol.bounds.min && mb.GetFloat("_OtherScript") == 7;
                    mover.transform.position = new Vector3(30, 1, 30); receiver.Bind(); mb.Clear(); mr.GetPropertyBlock(mb);
                    Check(inside && !mb.GetTexture("_Volume0") && mb.GetFloat("_OtherScript") == 7, "moving object binds to a local volume inside it and lets go outside, keeping other values");
                    // One that is inside when the volume binds its renderers must let go too, and so must one whose volume goes away.
                    Func<bool> held = () => { mb.Clear(); mr.GetPropertyBlock(mb); return mb.GetTexture("_Volume0"); };
                    receiver.enabled = false; mover.transform.position = new Vector3(0, 1, 0); receiver.enabled = true; vol.Apply();
                    bool started = held();
                    mover.transform.position = new Vector3(30, 1, 30); receiver.Bind();
                    bool left = !held();
                    mover.transform.position = new Vector3(0, 1, 0); receiver.Bind(); bool again = held();
                    vol.enabled = false; bool freed = !held(); vol.enabled = true;
                    Check(started && left && again && freed, "an object that starts inside a local volume lets go of it, also when the volume is disabled (" + started + ", " + left + ", " + again + ", " + freed + ")");
                    receiver.Bind(); again = held(); mover.SetActive(false); freed = !held();
                    Check(again && freed, "an object deactivated inside a local volume lets go of it (" + again + ", " + freed + ")");
                    UnityEngine.Object.DestroyImmediate(mover);
                    // Static renderers let go of a disabled volume, whose textures a new volume must not take.
                    var still = GameObject.CreatePrimitive(PrimitiveType.Sphere); still.transform.position = new Vector3(0, 1, 0);
                    mr = still.GetComponent<MeshRenderer>(); vol.Apply(); again = held(); vol.enabled = false; freed = !held();
                    Check(again && freed, "a local volume lets go of static objects when it is disabled (" + again + ", " + freed + ")");
                    UnityEngine.Object.DestroyImmediate(still);
                    var other = new GameObject("Other Volume").AddComponent<AnyBakeVolume>(); other.size = Vector3.one * 2;
                    Baker.Bake(new BakeSettings { texelsPerUnit = 4, atlasSize = 256, samples = 1, bounces = 0 });
                    Check(other.bakedTexture0 && other.bakedTexture0 != vol.bakedTexture0 && vol.bakedTexture0.width == 20, "a new volume leaves a disabled one's textures alone");
                    UnityEngine.Object.DestroyImmediate(other.gameObject);
                    Baker.Clear();
                    Check(!vol.bakedTexture0, "Clear removes the volume's textures");
                    UnityEngine.Object.DestroyImmediate(vol.gameObject);
                    // The GameObject menu item makes a volume around everything that is baked.
                    Selection.activeObject = null;
                    bool ran = EditorApplication.ExecuteMenuItem("GameObject/Light/AnyBake Volume");
                    var made = Baker.All<AnyBakeVolume>().FirstOrDefault();
                    Check(ran && made && made.bounds.Contains(floorR.bounds.min + Vector3.one * 0.01f) && made.bounds.Contains(cube.GetComponent<Renderer>().bounds.max - Vector3.one * 0.01f),
                        "menu item creates a volume around the baked objects");
                    if (made) UnityEngine.Object.DestroyImmediate(made.gameObject);
                }
                EditorSceneManager.SaveScene(scene);

                // Unity's own bake, then AnyBake's, twice over a scene saved at the same path, in one editor session: the second
                // AnyBake bake crashed the editor writing the probes Unity had just written (Unity's LightProbes.bakedProbes setter).
                {
                    LightingSettings before;
                    Lightmapping.TryGetLightingSettings(out before);
                    bool probesBaked = true;
                    for (int round = 0; round < 2; round++)
                    {
                        var mixScene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                        EditorSceneManager.SaveScene(mixScene, "Assets/AnyBakeTest/UnityThenAnyBake.unity");
                        RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat; RenderSettings.ambientLight = Color.black;
                        var plane = GameObject.CreatePrimitive(PrimitiveType.Plane); GameObjectUtility.SetStaticEditorFlags(plane, StaticEditorFlags.ContributeGI);
                        var sunL = new GameObject("Sun").AddComponent<Light>(); sunL.type = LightType.Directional; sunL.lightmapBakeType = LightmapBakeType.Baked; sunL.transform.rotation = Quaternion.Euler(50, 0, 0);
                        new GameObject("Probes").AddComponent<LightProbeGroup>().probePositions = new[] { Vector3.up, new Vector3(1, 1, 0), new Vector3(0, 2, 1), new Vector3(-1, 1, -1) };
                        EditorSceneManager.SaveScene(mixScene);
                        Lightmapping.lightingSettings = new LightingSettings { lightmapper = LightingSettings.Lightmapper.ProgressiveGPU, bakedGI = true, realtimeGI = false, lightmapResolution = 4,
                            lightmapMaxSize = 512, directSampleCount = 16, indirectSampleCount = 16, environmentSampleCount = 16, maxBounces = 1, filteringMode = LightingSettings.FilterMode.None };
                        Lightmapping.Bake();
                        if (!LightmapSettings.lightProbes || LightmapSettings.lightProbes.count == 0) { probesBaked = false; break; } // Adaptive Probe Volumes: no legacy probes
                        // Cancel on the first bake: Unity's lighting is still there.
                        if (round == 0)
                        {
                            var planeR = plane.GetComponent<MeshRenderer>(); int unityMap = planeR.lightmapIndex, unityMaps = LightmapSettings.lightmaps.Length;
                            string was = AssetDatabase.GetAssetPath(LightmapSettings.lightmaps[0].lightmapColor); var bytes = System.IO.File.ReadAllBytes(was);
                            bool canceled = false; Baker.CancelNow = true;
                            try { Baker.Bake(new BakeSettings { texelsPerUnit = 4, atlasSize = 256, samples = 16, bounces = 1 }); } catch (OperationCanceledException) { canceled = true; } finally { Baker.CancelNow = false; }
                            Check(canceled && unityMap >= 0 && planeR.lightmapIndex == unityMap && LightmapSettings.lightmaps.Length == unityMaps && AssetDatabase.GetAssetPath(LightmapSettings.lightmaps[0].lightmapColor) == was
                                && System.IO.File.ReadAllBytes(was).SequenceEqual(bytes) && LightmapSettings.lightProbes.count > 0 && Baker.Stores().Length == 0 && Baker.Unfinished == null,
                                "a canceled first bake leaves Unity's own lighting (" + canceled + ", " + planeR.lightmapIndex + "/" + unityMap + ", " + LightmapSettings.lightmaps.Length + "/" + unityMaps + ")");
                        }
                        var unityProbe = LightmapSettings.lightProbes.bakedProbes[0];
                        Baker.Bake(new BakeSettings { texelsPerUnit = 4, atlasSize = 256, samples = 16, bounces = 1 });
                        probesBaked &= LightmapSettings.lightProbes && LightmapSettings.lightProbes.bakedProbes[0][0, 0] != unityProbe[0, 0];
                    }
                    Lightmapping.lightingSettings = before;
                    if (LightmapSettings.lightProbes && LightmapSettings.lightProbes.count > 0)
                        Check(probesBaked, "AnyBake bakes the light probes after Unity's own bake in the same session, twice over");
                    EditorSceneManager.SaveOpenScenes();
                    Check(Baker.BakeScenes(new[] { "Assets/AnyBakeTest/UnityThenAnyBake.unity" }) && Baker.Stores().Length == 1 && !EditorSceneManager.GetActiveScene().isDirty, "scenes bake one after the other from a script and are saved");
                }
                Check(Baker.WentBack < 0.0001f, "the progress bar never goes back (" + Baker.WentBack + ")");
                if (failed > 0) throw new Exception(failed + " checks failed");
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                if (Application.isBatchMode) EditorApplication.Exit(1);
                throw;
            }
            Debug.Log("AnyBake self-test PASSED");
        }
    }
}
