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
    // two texels with the real shaders (one in a shadow, one in the light) on each ray tracing backend. Runs again by
    // itself when the GPU, graphics API or Unity version changes; the result is kept in EditorPrefs.
    public static class SystemCheck
    {
        public enum Level { Ok, Info, Warn, Fail }
        public class Item { public Level level; public string text; }

        const string Version = "2"; // bump when the checks change, so everyone runs them again
        const string KeyDone = "AnyBake.Check.Done", KeyItems = "AnyBake.Check.Items", KeyRt = "AnyBake.Check.HardwareRT", KeyRunning = "AnyBake.Check.Running";
        const string ComputePath = "Packages/com.imryuma.anybake/Editor/AnyBake.compute";
        const string RtPath = "Packages/com.imryuma.anybake/Editor/AnyBakeRT.raytrace";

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
            long need = (long)s.atlasSize * s.atlasSize * 16 * 9 / (1024 * 1024) + 512;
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
            if (!Done) Run(false);
            string warning = ProjectWarning();
            if (warning != null) Debug.LogWarning("AnyBake: " + warning);
            var fails = Items.Where(i => i.level == Level.Fail).Select(i => i.text).ToList();
            string memory = MemoryProblem(s);
            if (memory != null) Debug.LogWarning("AnyBake: " + memory); // some GPUs report only a small dedicated part of what they can use
            if (fails.Count > 0) throw new InvalidOperationException("AnyBake cannot bake on this computer:\n- " + string.Join("\n- ", fails.ToArray()));
        }

        // retry: also run a GPU test that crashed the editor last time (the Re-run button).
        public static void Run(bool retry)
        {
            var list = new List<Item>();
            Action<Level, string> add = (l, t) => list.Add(new Item { level = l, text = t });
            string fp = Fingerprint, crashed = EditorPrefs.GetString(KeyRunning);
            if (!crashed.StartsWith(fp + "#")) crashed = ""; else crashed = crashed.Substring(fp.Length + 1);
            if (retry) crashed = "";

            add(Level.Info, SystemInfo.graphicsDeviceName + ", " + SystemInfo.graphicsDeviceVersion);
            var api = SystemInfo.graphicsDeviceType;
            if (api == GraphicsDeviceType.Direct3D11 || api == GraphicsDeviceType.Direct3D12 || api == GraphicsDeviceType.Vulkan || api == GraphicsDeviceType.Metal)
                add(Level.Ok, "Graphics API: " + api);
            else if (api == GraphicsDeviceType.OpenGLCore) add(Level.Warn, "Graphics API: OpenGL, not tested with AnyBake. DirectX 11/12, Vulkan or Metal are.");
            else add(Level.Fail, "Graphics API " + api + " is not supported. Use DirectX 11/12, Vulkan or Metal.");

            bool compute = SystemInfo.supportsComputeShaders && SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGBFloat);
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
                string error = crashed == "software" ? "the editor crashed during this test last time" : Test(false);
                if (error == null) add(Level.Ok, "GPU test passed (software ray tracing)");
                else add(Level.Fail, "GPU test failed (software ray tracing): " + error + ". Update the graphics driver.");

#if UNITY_2021_2_OR_NEWER
                if (!SystemInfo.supportsRayTracing)
                    add(Level.Info, api == GraphicsDeviceType.Direct3D12 ? "No hardware ray tracing on this GPU: software ray tracing is used."
                        : "Hardware ray tracing needs the editor on DirectX 12 (Project Settings > Player > Graphics APIs) and a ray tracing GPU. Software ray tracing is used.");
                else
                {
                    error = crashed == "hardware" ? "the editor crashed during this test last time" : Test(true);
                    rtOk = error == null;
                    if (rtOk) add(Level.Ok, "GPU test passed (hardware ray tracing)");
                    else add(Level.Warn, "Hardware ray tracing test failed (" + error + "): software ray tracing is used.");
                }
#else
                add(Level.Info, "Hardware ray tracing needs Unity 2021.2 or newer: software ray tracing is used.");
#endif
            }

            items = list;
            EditorPrefs.SetString(KeyItems, string.Join("\n", list.Select(i => (int)i.level + "|" + i.text).ToArray()));
            EditorPrefs.SetBool(KeyRt, rtOk);
            EditorPrefs.SetString(KeyDone, fp);
            foreach (var i in list) if (i.level >= Level.Warn) Debug.LogWarning("AnyBake system check: " + i.text);
            Debug.Log("AnyBake system check: " + (list.Any(i => i.level == Level.Fail) ? "FAILED" : "passed") + (rtOk ? ", hardware ray tracing" : ", software ray tracing"));
        }

        // Bakes two texels under a directional light straight above: one below a small roof (must stay dark), one in the
        // open (must get exactly 1). Null when right, else what went wrong.
        static string Test(bool hardware)
        {
            EditorPrefs.SetString(KeyRunning, Fingerprint + "#" + (hardware ? "hardware" : "software")); // a crash leaves this behind
            var dispose = new List<Action>();
            try
            {
                var verts = new List<Vector3> { new Vector3(-1, 1, -1), new Vector3(-1, 1, 1), new Vector3(1, 1, 1), new Vector3(-1, 1, -1), new Vector3(1, 1, 1), new Vector3(1, 1, -1) };
                int[] order;
                var nodes = Bvh.Build(verts, out order);
                var tris = new Vector4[6];
                for (int i = 0; i < 2; i++)
                {
                    int t = hardware ? i : order[i];
                    tris[i * 3] = verts[t * 3]; tris[i * 3 + 1] = verts[t * 3 + 1] - verts[t * 3]; tris[i * 3 + 2] = verts[t * 3 + 2] - verts[t * 3];
                }
                Func<int, int, ComputeBuffer> buffer = (count, stride) => { var b = new ComputeBuffer(count, stride); dispose.Add(b.Release); return b; };
                var nodeBuf = buffer(nodes.Length, 32); nodeBuf.SetData(nodes);
                var triBuf = buffer(2, 48); triBuf.SetData(tris);
                var uvBuf = buffer(2, 32); uvBuf.SetData(new Vector4[4]);
                var matBuf = buffer(1, 64); matBuf.SetData(new[] { Vector4.one, Vector4.zero, new Vector4(1, 1, 0, 0), Vector4.zero });
                var lightBuf = buffer(1, 112);
                lightBuf.SetData(new[] { new Vector4(0, 1, 0, 0), new Vector4(1, 1, 1, 0), new Vector4(0, -1, 0, 0), new Vector4(1, 0, 1, 1), Vector4.zero, Vector4.zero, new Vector4(1, 1, 1, 0) });

                Func<Texture2D> points = () => { var t = new Texture2D(3, 1, TextureFormat.RGBAFloat, false, true) { filterMode = FilterMode.Point }; dispose.Add(() => Object.DestroyImmediate(t)); return t; };
                var pos = points(); pos.SetPixels(new[] { new Color(0, 0, 0, 1), Color.clear, new Color(5, 0, 0, 1) }); pos.Apply(); // middle texel empty: no jitter between the two
                var nrm = points(); nrm.SetPixels(new[] { new Color(0, 1, 0, 0), Color.clear, new Color(0, 1, 0, 0) }); nrm.Apply();
                Func<RenderTexture> target = () =>
                {
                    var r = new RenderTexture(3, 1, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear) { enableRandomWrite = true, filterMode = FilterMode.Point };
                    r.Create(); dispose.Add(() => { r.Release(); Object.DestroyImmediate(r); });
                    Graphics.SetRenderTarget(r); GL.Clear(false, true, Color.clear);
                    return r;
                };
                RenderTexture accum = target(), direct = target(), dirAcc = target(), mask = target();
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
#if UNITY_2021_2_OR_NEWER
                    var rts = AssetDatabase.LoadAssetAtPath<RayTracingShader>(RtPath);
                    var hitShader = Shader.Find("Hidden/AnyBake/Hit");
                    if (!rts || !hitShader) return "the AnyBake ray tracing shaders are missing or did not compile";
                    var mesh = new Mesh(); mesh.SetVertices(verts); mesh.SetTriangles(new[] { 0, 1, 2, 3, 4, 5 }, 0);
                    var mat = new Material(hitShader);
                    var go = new GameObject("AnyBake Check", typeof(MeshFilter), typeof(MeshRenderer)) { hideFlags = HideFlags.HideAndDontSave };
                    go.GetComponent<MeshFilter>().sharedMesh = mesh;
                    var mr = go.GetComponent<MeshRenderer>(); mr.sharedMaterial = mat;
                    var accel = Baker.NewAccel();
                    dispose.Add(() => { accel.Dispose(); Object.DestroyImmediate(go); Object.DestroyImmediate(mat); Object.DestroyImmediate(mesh); });
                    accel.AddInstance(mr, new[] { RayTracingSubMeshFlags.Enabled | RayTracingSubMeshFlags.ClosestHitOnly }, false, false, 0xFF);
                    accel.Build();
                    Shader.SetGlobalBuffer("_TriUVs", uvBuf); Shader.SetGlobalBuffer("_Mats", matBuf); Shader.SetGlobalTexture("_Tex", tex);
                    rts.SetShaderPass("AnyBake");
                    rts.SetAccelerationStructure("_Scene", accel);
                    setBuf = (n, b) => rts.SetBuffer(n, b); setInt = (n, v) => rts.SetInt(n, v); setTex = (n, t) => rts.SetTexture(n, t); setVec = (n, v) => rts.SetVector(n, v);
                    dispatch = () => rts.Dispatch("RayGen", 3, 1, 1);
#else
                    return "needs Unity 2021.2";
#endif
                }
                setBuf("_Tris", triBuf); setBuf("_TriUVs", uvBuf); setBuf("_Mats", matBuf); setBuf("_Lights", lightBuf); setBuf("_Emit", buffer(1, 8)); setInt("_EmitCount", 0);
                var idBuf = buffer(2, 4); idBuf.SetData(new uint[] { 1, 0 }); // one light, tested everywhere
                setBuf("_Cookies", buffer(1, 48)); setTex("_CookieTex", tex);
                setBuf("_LightIds", idBuf); setBuf("_LightCells", buffer(1, 16)); setVec("_LightGrid", Vector4.zero);
                setTex("_Tex", tex); setTex("_SkyCube", cube); setTex("_Pos", pos); setTex("_Nrm", nrm);
                setTex("_Accum", accum); setTex("_Direct", direct); setTex("_DirAcc", dirAcc); setTex("_Mask", mask); setTex("_Occ", mask); // _Occ: not written with _AO.x = 0
                setVec("_SkyTop", Vector4.zero); setVec("_SkyMid", Vector4.zero); setVec("_SkyBot", Vector4.zero); setVec("_GI", new Vector4(1, 1, 4, 0)); setVec("_AO", Vector4.zero);
                setInt("_OriginX", 0); setInt("_OriginY", 0); setInt("_UseSkyCube", 0); setInt("_Bounces", 0); setInt("_Probe", 0); setInt("_Samples", 4);
                dispatch();

                var read = points();
                var prev = RenderTexture.active;
                RenderTexture.active = direct; read.ReadPixels(new Rect(0, 0, 3, 1), 0, 0); read.Apply();
                RenderTexture.active = prev;
                float shadow = read.GetPixel(0, 0).r / 4, lit = read.GetPixel(2, 0).r / 4;
                if (float.IsNaN(shadow) || float.IsNaN(lit)) return "the GPU returned invalid numbers";
                if (Mathf.Abs(lit - 1) > 0.01f || shadow > 0.01f)
                    return string.Format("wrong result (light {0:0.###} instead of 1, shadow {1:0.###} instead of 0)", lit, shadow);
                return null;
            }
            catch (Exception e) { return e.Message; }
            finally
            {
                foreach (var d in dispose) d();
                EditorPrefs.DeleteKey(KeyRunning);
            }
        }
    }
}
