using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Experimental.Rendering;
using Object = UnityEngine.Object;

namespace AnyBake
{
    // Checks this computer before the first bake: graphics API, GPU features, memory, the denoiser, and a tiny bake of
    // two texels with the real shaders (one in a shadow, one in the light) on the ray tracing backend in use. Runs again by
    // itself when the GPU, graphics API or Unity version changes; the result is kept in EditorPrefs.
    public static class SystemCheck
    {
        public enum Level { Ok, Info, Warn, Fail }
        public class Item { public Level level; public string text; }

        const string Version = "4"; // bump when the checks change, so everyone runs them again
        const string KeyDone = "AnyBake.Check.Done", KeyItems = "AnyBake.Check.Items", KeyRt = "AnyBake.Check.HardwareRT", KeyRunning = "AnyBake.Check.Running", KeySoftware = "AnyBake.Check.Software";
        const string ComputePath = "Packages/com.imryuma.anybake/Editor/AnyBake.compute";
        internal const string RtPath = "Packages/com.imryuma.anybake/Editor/AnyBakeRT.raytrace";

        static List<Item> items;

        static string Fingerprint
        {
            get { return string.Join("|", Version, SystemInfo.graphicsDeviceName, SystemInfo.graphicsDeviceType.ToString(), SystemInfo.graphicsDeviceVersion, Application.unityVersion); }
        }

        public static bool Done { get { return EditorPrefs.GetString(KeyDone) == Fingerprint; } }
        public static bool HardwareRT { get { return Done && EditorPrefs.GetBool(KeyRt); } }
        public static bool Passed { get { return Done && Items.All(i => i.level != Level.Fail); } }

        public static List<Item> Items
        {
            get
            {
                if (items == null)
                    items = EditorPrefs.GetString(KeyItems).Split('\n').Where(l => l.Length > 2)
                        .Select(l => new Item { level = (Level)(l[0] - '0'), text = l.Substring(2) }).ToList();
                return items;
            }
        }

        // Video memory a bake at this lightmap size needs, roughly: six float render targets plus readbacks, plus the scene.
        public static string MemoryProblem(BakeSettings s)
        {
            long need = (long)s.atlasSize * s.atlasSize * 16 * (s.Format > 2 ? 13 : 9) / (1024 * 1024) + 512;
            int have = SystemInfo.graphicsMemorySize;
            if (have > 0 && have < need)
                return string.Format("{0} MB of video memory may not be enough for {1}px lightmaps (about {2} MB needed).{3}", have, s.atlasSize, need, s.atlasSize > 256 ? " If the bake fails, use a smaller Lightmap Size." : "");
            return null;
        }

        // Project settings AnyBake bakes, but not the way Unity's own bake would; checked against Unity 6's Progressive GPU bake.
        public static string ProjectWarning()
        {
            if (PlayerSettings.colorSpace == ColorSpace.Gamma)
                return "This project uses the Gamma color space. AnyBake bakes in Linear, so the lighting will not match Unity's own bake. Switch to Linear in Player Settings.";
            return null;
        }

        // Called by Baker.Bake: runs the check if it never ran on this setup, then refuses to bake if anything failed.
        public static void Require(BakeSettings s)
        {
            bool software = !s.hardwareRT && EditorPrefs.GetString(KeySoftware) != Fingerprint;
            if (!Done || software) Run(false, software);
            string warning = ProjectWarning();
            if (warning != null) Debug.LogWarning("AnyBake: " + warning);
            var fails = Items.Where(i => i.level == Level.Fail).Select(i => i.text).ToList();
            string memory = MemoryProblem(s);
            if (memory != null) Debug.LogWarning("AnyBake: " + memory); // some GPUs report only a small dedicated part of what they can use
            if (fails.Count > 0) throw new InvalidOperationException("AnyBake cannot bake on this computer:\n- " + string.Join("\n- ", fails.ToArray()));
        }

        // retry: also run a GPU test that crashed the editor last time (the Re-run button). software: test software ray tracing even where
        // hardware ray tracing works.
        public static void Run(bool retry, bool software = false)
        {
            var list = new List<Item>();
            Action<Level, string> add = (l, t) => list.Add(new Item { level = l, text = t });
            string fp = Fingerprint, crashed = EditorPrefs.GetString(KeyRunning);
            if (!crashed.StartsWith(fp + "#")) crashed = ""; else crashed = crashed.Substring(fp.Length + 1);
            if (retry) crashed = "";
#if UNITY_2022_1_OR_NEWER
            if (retry) RtWorker.Forget();
#endif

            add(Level.Info, SystemInfo.graphicsDeviceName + ", " + SystemInfo.graphicsDeviceVersion);
            var api = SystemInfo.graphicsDeviceType;
            if (api == GraphicsDeviceType.Direct3D11 || api == GraphicsDeviceType.Direct3D12 || api == GraphicsDeviceType.Vulkan)
                add(Level.Ok, "Graphics API: " + api);
            else if (api == GraphicsDeviceType.Metal) add(Level.Info, "Graphics API: Metal, not tried with AnyBake yet. Please report how it goes.");
            else if (api == GraphicsDeviceType.OpenGLCore) add(Level.Warn, "Graphics API: OpenGL, not tested with AnyBake. DirectX 11/12 and Vulkan are.");
            else add(Level.Fail, "Graphics API " + api + " is not supported. Use DirectX 11/12, Vulkan or Metal.");

            bool compute = SystemInfo.supportsComputeShaders && SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGBFloat);
#if !UNITY_2022_1_OR_NEWER
            // Unity 2021's own texture code makes an illegal call now and then (UpdateTileMappings), and the editor closes.
            if (api == GraphicsDeviceType.Direct3D12)
            {
                add(Level.Fail, "Unity 2021 can crash during a bake on DirectX 12, by a bug of its own. Put Direct3D11 first in Project Settings > Player > Graphics APIs for Windows, or use Unity 2022.3 or newer.");
                compute = false; // no GPU test
            }
            else
#endif
            if (!compute) add(Level.Fail, "The GPU has no compute shaders or float render textures, which AnyBake needs.");
            if (SystemInfo.maxTextureSize < 4096) add(Level.Warn, "Largest texture is " + SystemInfo.maxTextureSize + "px: keep Lightmap Size below that.");

            int vram = SystemInfo.graphicsMemorySize, ram = SystemInfo.systemMemorySize;
            add(vram >= 4096 ? Level.Ok : Level.Warn, "Video memory: " + vram + " MB" + (vram >= 4096 ? "" : ". Big scenes or 4096px lightmaps may not fit."));
            add(ram >= 8192 ? Level.Ok : Level.Warn, "Memory: " + ram + " MB" + (ram >= 8192 ? "" : ". Finished lightmaps wait in memory (64 MB per 2048px lightmap)."));

            string oidnError;
            if (Oidn.Usable(out oidnError)) add(Level.Ok, "Open Image Denoise works");
            else add(Level.Warn, "Open Image Denoise is not usable (" + oidnError + "): the built-in filter is used instead.");

            bool rtOk = false;
            if (compute)
            {
                string error;
#if UNITY_2022_1_OR_NEWER
                if (!SystemInfo.supportsRayTracing)
                    add(Level.Info, api == GraphicsDeviceType.Direct3D12 ? "No hardware ray tracing on this GPU: software ray tracing is used."
                        : api == GraphicsDeviceType.Direct3D11 ? "On a ray tracing GPU, bakes of a minute or more use hardware ray tracing through a second Unity on DirectX 12, without a window. Others use software ray tracing."
                        : "Hardware ray tracing needs the editor on DirectX 12 or 11 and a ray tracing GPU. Software ray tracing is used.");
                else
                {
                    error = crashed == "hardware" ? "the editor crashed during this test last time" : Test(true);
                    rtOk = error == null;
                    if (rtOk) add(Level.Ok, "GPU test passed (hardware ray tracing)");
                    else add(Level.Warn, "Hardware ray tracing test failed (" + error + "): software ray tracing is used.");
                }
#else
                add(Level.Info, "Hardware ray tracing needs Unity 2022 or newer: software ray tracing is used.");
#endif
                // Once this big shader has run, hardware ray tracing takes 1.5 times as long until the editor restarts (RTX 4070 Laptop, driver 621.47).
                if (software || !rtOk)
                {
                    error = crashed == "software again" ? "the editor closed twice during this test" : Test(false, crashed == "software");
                    if (error == null) add(Level.Ok, "GPU test passed (software ray tracing)");
                    else add(Level.Fail, "GPU test failed (software ray tracing): " + error + ". Update the graphics driver. Cards from before about 2015 may lack what AnyBake needs (reading and writing float textures).");
                    if (error == null) EditorPrefs.SetString(KeySoftware, fp);
                }
            }

            items = list;
            EditorPrefs.SetString(KeyItems, string.Join("\n", list.Select(i => (int)i.level + "|" + i.text).ToArray()));
            EditorPrefs.SetBool(KeyRt, rtOk);
            EditorPrefs.SetString(KeyDone, fp);
            foreach (var i in list) if (i.level >= Level.Warn) Debug.LogWarning("AnyBake system check: " + i.text);
            Debug.Log("AnyBake system check: " + (list.Any(i => i.level == Level.Fail) ? "FAILED" : "passed") + (rtOk ? ", hardware ray tracing" : ", software ray tracing"));
        }

        // What a bug report needs: versions, graphics card and the check's results. No name, path or project in it.
        public static string Report()
        {
            var package = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(SystemCheck).Assembly);
            var pipeline = GraphicsSettings.currentRenderPipeline;
            return string.Join("\n", new[] { "AnyBake " + (package != null ? package.version : "?") + ", Unity " + Application.unityVersion + ", " + SystemInfo.operatingSystem,
                "Pipeline: " + (pipeline ? pipeline.GetType().Name : "Built-in") + ", color space " + PlayerSettings.colorSpace + ", target " + EditorUserBuildSettings.activeBuildTarget,
                "Largest buffer: " + SystemInfo.maxGraphicsBufferSize / (1024 * 1024) + " MB" }.Concat(Items.Select(i => i.level + ": " + i.text)).ToArray())
                + (Baker.LastSummary != null ? "\nLast bake: " + Baker.LastSummary : "") + (Baker.Unfinished != null ? "\nThe editor closed during a bake, at: " + Baker.Unfinished : "");
        }

        // Bakes three texels under a white sky and a directional light straight above: one below a small roof (must stay dark), one in the
        // open and one below a roof cut away by its alpha (must get exactly 1). Null when right, else what went wrong.
        internal static string Test(bool hardware, bool again = false) // again: the editor closed during it once, by a crash or by its user
        {
            EditorUtility.DisplayProgressBar("AnyBake", "Testing the graphics card. The first time its driver compiles the shaders, which can take a few minutes.", 0.5f);
            EditorPrefs.SetString(KeyRunning, Fingerprint + "#" + (hardware ? "hardware" : again ? "software again" : "software")); // a crash leaves this behind
            var dispose = new List<Action>();
            try
            {
                var verts = new List<Vector3> { new Vector3(-1, 1, -1), new Vector3(-1, 1, 1), new Vector3(1, 1, 1), new Vector3(-1, 1, -1), new Vector3(1, 1, 1), new Vector3(1, 1, -1) };
                verts.AddRange(verts.Select(v => v + Vector3.right * 10).ToArray()); // the cut roof
                int[] order;
                var nodes = Bvh.Build(verts, out order);
                var tris = new Vector4[12]; var uvs = new Vector4[8];
                for (int i = 0; i < 4; i++)
                {
                    int t = hardware ? i : order[i];
                    tris[i * 3] = verts[t * 3]; tris[i * 3 + 1] = verts[t * 3 + 1] - verts[t * 3]; tris[i * 3 + 2] = verts[t * 3 + 2] - verts[t * 3];
                    uvs[i * 2 + 1].z = t / 2; // material
                }
                Func<int, int, ComputeBuffer> buffer = (count, stride) => { var b = new ComputeBuffer(count, stride); dispose.Add(b.Release); return b; };
                var nodeBuf = buffer(nodes.Length, Bvh.Stride); nodeBuf.SetData(nodes);
                var triBuf = buffer(4, 48); triBuf.SetData(tris);
                var uvBuf = buffer(4, 32); uvBuf.SetData(uvs);
                var matBuf = buffer(2, 64); matBuf.SetData(new[] { Vector4.one, Vector4.zero, new Vector4(1, 1, 0, 0), Vector4.zero, new Vector4(1, 1, 1, 0), Vector4.zero, new Vector4(1, 1, 0, 0), new Vector4(0, 0, 0.5f, 0) });
                var lightBuf = buffer(1, 112);
                lightBuf.SetData(new[] { new Vector4(0, 1, 0, 0), new Vector4(1, 1, 1, 0), new Vector4(0, -1, 0, 0), new Vector4(1, 0, 1, 1), Vector4.zero, Vector4.zero, new Vector4(1, 1, 1, 0) });

                Func<Texture2D> points = () => { var t = new Texture2D(5, 1, TextureFormat.RGBAFloat, false, true) { filterMode = FilterMode.Point }; dispose.Add(() => Object.DestroyImmediate(t)); return t; };
                var pos = points(); pos.SetPixels(new[] { new Color(0, 0, 0, 1), Color.clear, new Color(5, 0, 0, 1), Color.clear, new Color(10, 0, 0, 1) }); pos.Apply(); // empty texels between: no jitter from one to the next
                var nrm = points(); nrm.SetPixels(new[] { new Color(0, 1, 0, 0), Color.clear, new Color(0, 1, 0, 0), Color.clear, new Color(0, 1, 0, 0) }); nrm.Apply();
                Func<RenderTexture> target = () =>
                {
                    var r = new RenderTexture(5, 1, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear) { enableRandomWrite = true, filterMode = FilterMode.Point };
                    r.Create(); dispose.Add(() => { r.Release(); Object.DestroyImmediate(r); });
                    Graphics.SetRenderTarget(r); GL.Clear(false, true, Color.clear);
                    return r;
                };
                RenderTexture accum = target(), direct = target(), dirAcc = target(), mask = target(), occ = target();
                var tex = new Texture2DArray(4, 4, 1, TextureFormat.RGBA32, false); dispose.Add(() => Object.DestroyImmediate(tex));
                tex.SetPixels(Enumerable.Repeat(Color.white, 16).ToArray(), 0); tex.Apply();
                var cube = new RenderTexture(4, 4, 0, RenderTextureFormat.ARGBHalf) { dimension = TextureDimension.Cube };
                cube.Create(); dispose.Add(() => { cube.Release(); Object.DestroyImmediate(cube); });

                Action<string, ComputeBuffer> setBuf; Action<string, int> setInt; Action<string, Texture> setTex; Action<string, Vector4> setVec; Action dispatch;
                if (!hardware)
                {
                    var cs = AssetDatabase.LoadAssetAtPath<ComputeShader>(ComputePath);
                    if (!cs) return "the AnyBake compute shader is missing or did not compile";
                    int k = cs.FindKernel("Bake");
                    cs.SetBuffer(k, "_Nodes", nodeBuf);
                    setBuf = (n, b) => cs.SetBuffer(k, n, b); setInt = (n, v) => cs.SetInt(n, v); setTex = (n, t) => cs.SetTexture(k, n, t); setVec = (n, v) => cs.SetVector(n, v);
                    dispatch = () => cs.Dispatch(k, 1, 1, 1);
                }
                else
                {
#if UNITY_2022_1_OR_NEWER
                    var rts = AssetDatabase.LoadAssetAtPath<RayTracingShader>(RtPath);
                    var hitShader = Shader.Find("Hidden/AnyBake/Hit");
                    if (!rts || !hitShader) return "the AnyBake ray tracing shaders are missing or did not compile";
                    var mesh = new Mesh(); mesh.SetVertices(verts); mesh.subMeshCount = 2; mesh.SetTriangles(new[] { 0, 1, 2, 3, 4, 5 }, 0); mesh.SetTriangles(new[] { 6, 7, 8, 9, 10, 11 }, 1);
                    var mat = new Material(hitShader); var cut = new Material(hitShader); cut.SetFloat("_PrimOffset", 2);
                    var go = new GameObject("AnyBake Check", typeof(MeshFilter), typeof(MeshRenderer)) { hideFlags = HideFlags.HideAndDontSave };
                    go.GetComponent<MeshFilter>().sharedMesh = mesh;
                    var mr = go.GetComponent<MeshRenderer>(); mr.sharedMaterials = new[] { mat, cut };
                    var accel = Baker.NewAccel();
                    dispose.Add(() => { accel.Dispose(); Object.DestroyImmediate(go); Object.DestroyImmediate(mat); Object.DestroyImmediate(cut); Object.DestroyImmediate(mesh); });
                    accel.AddInstance(mr, new[] { RayTracingSubMeshFlags.Enabled | RayTracingSubMeshFlags.ClosestHitOnly, RayTracingSubMeshFlags.Enabled }, false, false, 0xFF);
                    accel.Build();
                    Shader.SetGlobalBuffer("_TriUVs", uvBuf); Shader.SetGlobalBuffer("_Mats", matBuf); Shader.SetGlobalTexture("_Tex", tex);
                    rts.SetShaderPass("AnyBake");
                    rts.SetAccelerationStructure("_Scene", accel);
                    setBuf = (n, b) => rts.SetBuffer(n, b); setInt = (n, v) => rts.SetInt(n, v); setTex = (n, t) => rts.SetTexture(n, t); setVec = (n, v) => rts.SetVector(n, v);
                    dispatch = () => rts.Dispatch("RayGen", 5, 1, 1);
#else
                    return "needs Unity 2022";
#endif
                }
                setBuf("_Tris", triBuf); setBuf("_TriUVs", uvBuf); setBuf("_Mats", matBuf); setBuf("_Lights", lightBuf); setBuf("_Emit", buffer(1, 8)); setInt("_EmitCount", 0);
                var idBuf = buffer(2, 4); idBuf.SetData(new uint[] { 1, 0 }); // one light, tested everywhere
                setBuf("_Cookies", buffer(1, 48)); setTex("_CookieTex", tex);
                setBuf("_SkyCdf", buffer(1, 4)); setInt("_SkyRes", 0); setBuf("_LightIds", idBuf); setBuf("_LightCells", buffer(1, 16)); setVec("_LightGrid", Vector4.zero); setBuf("_Quota", buffer(1, 4)); setBuf("_Blocks", buffer(1, 4)); setInt("_QuotaWidth", 0);
                var axes = Baker.NewRT(4, 3); dispose.Add(() => { axes.Release(); Object.DestroyImmediate(axes); });
                setTex("_Axes", axes); setTex("_Tan", pos); // only read and written for SH and RNM
                setTex("_Tex", tex); setTex("_SkyCube", cube); setTex("_Pos", pos); setTex("_Nrm", nrm);
                setTex("_Accum", accum); setTex("_Direct", direct); setTex("_DirAcc", dirAcc); setTex("_Mask", mask); setTex("_Occ", occ);
                setVec("_SkyTop", Vector4.one); setVec("_SkyMid", Vector4.one); setVec("_SkyBot", Vector4.one); setVec("_GI", new Vector4(1, 1, 4, 0)); setVec("_AO", Vector4.zero);
                setInt("_OriginX", 0); setInt("_OriginY", 0); setInt("_UseSkyCube", 0); setInt("_Bounces", 1); setInt("_Probe", 0); setInt("_Samples", 0);
                dispatch(); // an empty pass first, as in Baker
                var read = points();
                var prev = RenderTexture.active;
                RenderTexture.active = direct; read.ReadPixels(new Rect(0, 0, 5, 1), 0, 0); // Unity 2022 would give the next pass this one's settings otherwise
                setInt("_Samples", 64);
                dispatch();

                RenderTexture.active = direct; read.ReadPixels(new Rect(0, 0, 5, 1), 0, 0); read.Apply();
                float shadow = read.GetPixel(0, 0).r / 64, lit = read.GetPixel(2, 0).r / 64, through = read.GetPixel(4, 0).r / 64;
                RenderTexture.active = accum; read.ReadPixels(new Rect(0, 0, 5, 1), 0, 0); read.Apply();
                RenderTexture.active = prev;
                float skyShade = read.GetPixel(0, 0).r / 64, sky = read.GetPixel(2, 0).r / 64, skyThrough = read.GetPixel(4, 0).r / 64;
                if (float.IsNaN(shadow + lit + through + skyShade + sky + skyThrough)) return "the GPU returned invalid numbers";
                if (Mathf.Abs(lit - 1) > 0.01f || shadow > 0.01f || Mathf.Abs(through - 1) > 0.01f)
                    return string.Format("wrong result (light {0:0.###} instead of 1, shadow {1:0.###} instead of 0, light through a cutout {2:0.###} instead of 1)", lit, shadow, through);
                // The roof hides 45% of the sky from the point 1 m below it.
                if (Mathf.Abs(sky - 1) > 0.01f || Mathf.Abs(skyShade - 0.45f) > 0.1f || Mathf.Abs(skyThrough - 1) > 0.01f)
                    return string.Format("wrong result (sky {0:0.###} instead of 1, half hidden {1:0.###} instead of 0.45, through a cutout {2:0.###} instead of 1)", sky, skyShade, skyThrough);
                return null;
            }
            catch (Exception e) { return e.Message; }
            finally
            {
                foreach (var d in dispose) d();
                EditorPrefs.DeleteKey(KeyRunning);
                EditorUtility.ClearProgressBar();
            }
        }
    }
}
