using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Experimental.Rendering; // ray tracing types live here before Unity 2023
using GiType = UnityEngine.Experimental.GlobalIllumination.LightType;
using Object = UnityEngine.Object;

namespace AnyBake
{
    [Serializable]
    public class BakeSettings
    {
        public float texelsPerUnit = 20;
        public int atlasSize = 1024;
        public int maxLightmaps = 0;   // 0: as many as it takes; else every object loses detail until they fit in this many
        public bool splitByScene = false; // several scenes open: each gets lightmaps of its own (and maxLightmaps counts for each), so that loading one does not load the others'
        public int samples = 256;
        public int bounces = 3;
        public bool directional = false; // also bake the dominant light direction, so normal maps show in baked light (one more texture per lightmap)
        public bool monoSH = false;      // with directional: L1 spherical harmonics in the same two textures, as Bakery's MonoSH, for shaders that read it
        public bool sh = false, rnm = false; // with directional, instead of monoSH: Bakery's SH (a direction per color) or RNM (light along three directions), which materials read through AnyBakeStorage
        public bool fixSeams = true;     // match lightmap texels on both sides of UV seams
        public bool denoise = true;    // edge-aware filter on bounced light
        public bool oidn = true;       // denoise with the Open Image Denoise shipped in the Unity editor; off or missing: built-in filter
        public bool hardwareRT = true; // used when the editor runs on a ray tracing capable API (DX12), else software BVH
        public float indirectIntensity = 1; // scales bounced light, as Unity's Indirect Intensity
        public float albedoBoost = 1;       // brightens bounce colors toward white, as Unity's Albedo Boost (1 = off)
        public float emissionIntensity = 1; // scales the light of glowing materials, as Bakery's Emissive Boost
        public float shadowlessGlow = 0;    // bakeryScene only: that of glowing renderers with Cast Shadows Off. 0: none, as in Bakery (measured), whose worlds have lamps in their place
        // Ambient occlusion, as Unity's Lighting settings of the same names: the share of a texel's surroundings blocked
        // within Max Distance darkens indirect (and optionally direct) light by that share raised to the contribution.
        public bool ambientOcclusion = false;
        public float aoMaxDistance = 1;
        public float aoIndirectContribution = 1;
        public float aoDirectContribution = 0;
        public bool lightProbes = true;     // also bake the scene's light probes
        public LightmapCompression compression = LightmapCompression.NormalQuality;
        public int probeDirections = 256;   // directions traced around each light probe
        public int probeSamples = 64;       // paths per probe direction
        public bool metalsReflect = true;   // metals send on the light they reflect; off: next to nothing, as Unity's bake
        public int materialTextureSize = 256; // material textures are resampled to this size for bounce color
        public bool bakeryScene = false;    // set by BakeryImport.Switch: the sky and the glow of Bakery's Light Meshes come from its components

        // Directional format. 0: none, 1: Dominant Direction, 2: MonoSH, 3: SH, 4: RNM.
        internal int Format
        {
            get { return !directional ? 0 : sh ? 3 : rnm ? 4 : monoSH ? 2 : 1; }
            set { directional = value > 0; monoSH = value == 2; sh = value == 3; rnm = value == 4; }
        }
    }

    public static class Baker
    {
        const string ComputePath = "Packages/com.imryuma.anybake/Editor/AnyBake.compute";
        const string RtPath = "Packages/com.imryuma.anybake/Editor/AnyBakeRT.raytrace";
        public static string LastBackend { get; private set; }
        public static string LastDenoiser { get; private set; }
        public static string LastSummary { get; private set; } // one line for the bake window

        class Receiver { public Component owner; public int texelFlags; public Matrix4x4 l2w, n2w; public Mesh mesh; public int w, h, atlas; public Vector2 scale, uvMin; public Vector4 st; public Shape shape; public List<Vector4> seams; public List<Rim> rims; }
        struct Rim { public Vector3 a, b, normal; public Vector2 ua, ub; } // an edge where a mesh's surface stops or bends, on one side, in the mesh's space and in its lightmap UVs


        static string AlbedoMap(Material m) { return m.HasProperty("_BaseMap") ? "_BaseMap" : m.HasProperty("_MainTex") ? "_MainTex" : null; }

        // Index of the material's META pass (the one Unity's own bake renders for bounce color), -1 if none.
        internal static int MetaPass(Material m)
        {
            for (int p = 0; p < m.passCount; p++) if (m.GetPassName(p).ToUpperInvariant() == "META" || m.shader.FindPassTagValue(p, new ShaderTagId("LightMode")).name.ToUpperInvariant() == "META") return p; // Unity goes by the tag, the name is optional
            return -1;
        }

        // Shaders whose bounce color is read from their properties (measured against Unity's bake). Any other shader with a
        // META pass (Shader Graph, custom shaders) gets its color rendered by that pass instead: property names are unknown there.
        static readonly string[] UrpShaders = new[] { "Lit", "Complex Lit", "Simple Lit", "Baked Lit", "Unlit" }.Select(n => "Universal Render Pipeline/" + n).ToArray();
        internal static bool OwnShader(Shader s) { return s.name == "AnyBake/Standard" || s.name == "AnyBake/URP Lit"; }
        static bool KnownShader(Shader s)
        {
            string n = s.name;
            if (OwnShader(s)) return true;
            if (n.StartsWith("Legacy Shaders/Self-Illumin/")) return false; // only its META pass knows its glow
            if (n == "Standard" || n == "Standard (Specular setup)" || Array.IndexOf(UrpShaders, n) >= 0) return true;
            // Unity's own shaders only: its template names new custom shaders "Unlit/...".
            return (n.StartsWith("Legacy Shaders/") || n.StartsWith("Mobile/") || n.StartsWith("Unlit/")) && AssetDatabase.GetAssetPath(s) == "Resources/unity_builtin_extra";
        }

        // A light's mode as the bake takes it: URP bakes its area lights whatever their Mode, which a point light turned into one keeps.
        internal static LightmapBakeType ModeOf(Light l)
        {
            return GraphicsSettings.currentRenderPipeline && !Hdrp && (l.type == LightType.Rectangle || l.type == LightType.Disc) ? LightmapBakeType.Baked : l.lightmapBakeType;
        }

        // HDRP bakes in its own conventions: lights divided by pi, the sky from its Static Lighting Sky, materials through META.
        internal static bool Hdrp
        {
            get { var rp = GraphicsSettings.currentRenderPipeline; return rp && rp.GetType().Name.StartsWith("HDRenderPipeline"); }
        }

        // Renders the material's bounce color over a range of its UV0 (by default one period, 0 to 1) into one slice of the
        // texture array, as the META pass gives it to Unity's bake. Alpha: 1 where drawn, 0 where the pass clips (cutout).
        // emission: its glow instead of its color. opacity: a UVRaster material set up to multiply the alpha map in.
        public static void RenderMeta(Material m, int pass, RenderTexture target, int slice, Rect? uv0 = null, bool emission = false, Material opacity = null, float vertexColor = 1)
        {
            var quad = new Mesh();
            var corners = new[] { new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(1, 1, 0), new Vector3(0, 1, 0) };
            var uv = corners.Select(c => (Vector2)c).ToArray();
            var range = uv0 ?? new Rect(0, 0, 1, 1);
            quad.vertices = corners; quad.uv = uv.Select(c => range.min + Vector2.Scale(c, range.size)).ToArray(); quad.uv2 = uv; quad.uv3 = uv;
            quad.normals = Enumerable.Repeat(Vector3.back, 4).ToArray();
            quad.tangents = Enumerable.Repeat(new Vector4(1, 0, 0, 1), 4).ToArray();
            quad.colors = Enumerable.Repeat(new Color(vertexColor, vertexColor, vertexColor, 1), 4).ToArray();
            quad.triangles = new[] { 0, 2, 1, 0, 3, 2 };
            var cmd = new CommandBuffer();
            cmd.SetRenderTarget(target, 0, CubemapFace.Unknown, slice);
            cmd.ClearRenderTarget(false, true, Color.clear);
            cmd.SetViewProjectionMatrices(Matrix4x4.identity, Matrix4x4.Ortho(0, 1, 0, 1, -10, 10));
            // As in Unity's bake, the pass places vertices by their lightmap UV (uv1), which also overrides any vertex animation.
            cmd.SetGlobalVector("unity_MetaVertexControl", new Vector4(1, 0, 0, 0));
            cmd.SetGlobalVector("unity_MetaFragmentControl", emission ? new Vector4(0, 1, 0, 0) : new Vector4(1, 0, 0, 0));
            cmd.SetGlobalFloat("unity_OneOverOutputBoost", 1);
            cmd.SetGlobalFloat("unity_MaxOutputValue", emission ? 1e4f : 1);
            cmd.SetGlobalFloat("unity_UseLinearSpace", QualitySettings.activeColorSpace == ColorSpace.Linear ? 1 : 0);
            var block = new MaterialPropertyBlock();
            block.SetVector("unity_LightmapST", new Vector4(1, 1, 0, 0));
            cmd.DrawMesh(quad, Matrix4x4.identity, m, 0, pass, block);
            if (opacity) cmd.DrawMesh(quad, Matrix4x4.identity, opacity, 0, 1);
            Graphics.ExecuteCommandBuffer(cmd);
            cmd.Release();
            Object.DestroyImmediate(quad);
        }

        // The texture whose alpha is the material's opacity.
        static string OpacityMap(Material m) { return m.HasProperty("_BaseColorMap") ? "_BaseColorMap" : AlbedoMap(m); }

        // What a shader's META pass makes glow, for shaders whose emission properties are unknown: a map scaled to at most 1, and
        // that scale (0: no glow, no map).
        internal static Texture2D MetaEmission(Material m, int size, out float scale)
        {
            var arr = new RenderTexture(size, size, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear) { dimension = TextureDimension.Tex2DArray, volumeDepth = 1 };
            var flat = new RenderTexture(size, size, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
            var read = new Texture2D(size, size, TextureFormat.RGBAFloat, false, true) { hideFlags = HideFlags.HideAndDontSave };
            var prev = RenderTexture.active;
            arr.Create(); flat.Create();
            RenderMeta(m, MetaPass(m), arr, 0, null, true);
            Graphics.CopyTexture(arr, 0, 0, flat, 0, 0);
            RenderTexture.active = flat;
            read.ReadPixels(new Rect(0, 0, size, size), 0, 0);
            RenderTexture.active = prev;
            arr.Release(); flat.Release(); Object.DestroyImmediate(arr); Object.DestroyImmediate(flat);
            var px = read.GetPixels();
            scale = px.Max(c => c.maxColorComponent);
            if (!(scale > 1e-4f) || float.IsInfinity(scale)) { scale = 0; Object.DestroyImmediate(read); return null; }
            for (int i = 0; i < px.Length; i++) px[i] /= scale;
            read.SetPixels(px); read.Apply();
            return read;
        }

        // The mesh, or a copy whose missing or zero normals come from the triangles around them (as Unity's bake does for zero
        // ones; it bakes meshes without any black).
        static Mesh WithNormals(Mesh mesh)
        {
            var normals = mesh.normals;
            if (normals.Length > 0 && normals.All(n => n.sqrMagnitude > 1e-12f)) return mesh;
            var copy = Object.Instantiate(mesh);
            copy.name = mesh.name; copy.hideFlags = HideFlags.HideAndDontSave;
            copy.RecalculateNormals();
            var found = copy.normals;
            for (int i = 0; i < normals.Length; i++) if (normals[i].sqrMagnitude > 1e-12f) found[i] = normals[i];
            copy.normals = found;
            return copy;
        }

        // Matrix for normals (right under a non-uniform scale). An axis scaled to 0 counts as 1: no inverse exists otherwise.
        internal static Matrix4x4 NormalMatrix(Matrix4x4 m)
        {
            for (int i = 0; i < 3; i++)
                if (m.GetColumn(i).sqrMagnitude < 1e-20f) { m.SetColumn(i, Vector3.Cross(m.GetColumn((i + 1) % 3), m.GetColumn((i + 2) % 3)).normalized); break; }
            return m.inverse.transpose;
        }

        // Triangle corners of a submesh (-1: of all of them), quads split in two; none for lines and points.
        static int[] Triangles(Mesh mesh, int sub)
        {
            if (sub < 0) return Enumerable.Range(0, mesh.subMeshCount).SelectMany(i => Triangles(mesh, i)).ToArray();
            var kind = mesh.GetTopology(sub);
            if (kind == MeshTopology.Triangles) return mesh.GetTriangles(sub);
            if (kind != MeshTopology.Quads) return new int[0];
            var q = mesh.GetIndices(sub);
            var tris = new int[q.Length / 4 * 6];
            for (int i = 0, o = 0; i + 3 < q.Length; i += 4) foreach (int k in new[] { 0, 1, 2, 0, 2, 3 }) tris[o++] = q[i + k];
            return tris;
        }

        // A terrain as a mesh in world space: heights on a grid of at most 512 cells a side, lightmap UV the normalized
        // position (as Unity's). albedo: the layers' average colors mixed by their splat weights, for the bounce color.
        // Holes leave their cells out (as Unity's bake: light goes through, no lightmap there).
        // shortcut: details (grass) are ignored, upgrade by adding detail meshes as occluders.
        static Mesh TerrainMesh(Terrain t, out Texture2D albedo)
        {
            var d = t.terrainData;
            int res = d.heightmapResolution, step = Mathf.Max(1, Mathf.CeilToInt((res - 1) / 512f)), n = (res - 1) / step + 1;
            var h = d.GetHeights(0, 0, res, res); // [z, x]
            Vector3 o = t.GetPosition(), size = d.size;
            var pos = new Vector3[n * n];
            var uv = new Vector2[n * n];
            for (int z = 0; z < n; z++)
                for (int x = 0; x < n; x++)
                {
                    int hx = Mathf.Min(x * step, res - 1), hz = Mathf.Min(z * step, res - 1);
                    uv[z * n + x] = new Vector2(hx / (res - 1f), hz / (res - 1f));
                    pos[z * n + x] = o + new Vector3(uv[z * n + x].x * size.x, h[hz, hx] * size.y, uv[z * n + x].y * size.z);
                }
            int hr = d.holesResolution;
            var solid = d.GetHoles(0, 0, hr, hr); // [z, x], one per heightmap cell, false: hole
            var tri = new List<int>((n - 1) * (n - 1) * 6);
            for (int z = 0; z < n - 1; z++)
                for (int x = 0; x < n - 1; x++)
                {
                    if (!solid[Mathf.Min(z * step + step / 2, hr - 1), Mathf.Min(x * step + step / 2, hr - 1)]) continue; // the cell's middle decides
                    int a = z * n + x; // clockwise seen from above: the front faces up
                    tri.AddRange(new[] { a, a + n, a + 1, a + 1, a + n, a + n + 1 });
                }
            var mesh = new Mesh { name = t.name, indexFormat = IndexFormat.UInt32, hideFlags = HideFlags.HideAndDontSave };
            mesh.vertices = pos; mesh.uv = uv; mesh.uv2 = uv; mesh.SetTriangles(tri, 0);
            mesh.RecalculateNormals();

            var layers = d.terrainLayers;
            var colors = layers.Select(l => l ? AverageColor(l.diffuseTexture) * l.diffuseRemapMax : Color.gray.linear).ToArray();
            int ar = d.alphamapResolution;
            var w = layers.Length > 0 ? d.GetAlphamaps(0, 0, ar, ar) : null; // [z, x, layer]
            var px = new Color[ar * ar];
            for (int z = 0; z < ar; z++)
                for (int x = 0; x < ar; x++)
                {
                    Color c = layers.Length > 0 ? Color.clear : Color.gray.linear; // mixed in linear space, as the terrain shader does
                    for (int l = 0; l < layers.Length; l++) c += colors[l] * w[z, x, l];
                    c = c.gamma; c.a = 1;
                    px[z * ar + x] = c;
                }
            albedo = new Texture2D(ar, ar, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
            albedo.SetPixels(px); albedo.Apply();
            return mesh;
        }

        // Centres of the 16 small triangles a triangle splits into (4 per side), as weights of its 2nd and 3rd corners.
        static readonly Vector2[] GlowPoints = Enumerable.Range(0, 16).Select(k =>
        {
            int i = 0, j = k; bool up = k < 10; if (!up) j -= 10;
            int row = up ? 4 : 3; while (j >= row - i) { j -= row - i; i++; }
            return up ? new Vector2((i + 1 / 3f) / 4, (j + 1 / 3f) / 4) : new Vector2((i + 2 / 3f) / 4, (j + 2 / 3f) / 4);
        }).ToArray();

        // A texture, which need not be readable, downsampled to 64 x 64 on the GPU and read back (rows from the bottom).
        internal static Color[] Small(Texture tex)
        {
            var rt = RenderTexture.GetTemporary(64, 64, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            Graphics.Blit(tex, rt);
            var prev = RenderTexture.active; RenderTexture.active = rt;
            var read = new Texture2D(64, 64, TextureFormat.RGBA32, false);
            read.ReadPixels(new Rect(0, 0, 64, 64), 0, 0);
            RenderTexture.active = prev; RenderTexture.ReleaseTemporary(rt);
            var all = read.GetPixels(); Object.DestroyImmediate(read);
            return all;
        }

        // Average color (linear) of a texture, which need not be readable.
        static Color AverageColor(Texture tex)
        {
            if (!tex) return Color.white;
            var all = Small(tex);
            Color sum = Color.clear;
            foreach (var c in all) sum += c.linear;
            return sum / all.Length;
        }

        // Materials of known shaders whose bounce color needs their maps or specular workflow: Albedo below cannot give it
        // (a metallic map made it 4x too bright, measured), so their META pass is rendered instead.
        static bool MapDriven(Material m)
        {
            return m.IsKeywordEnabled("_METALLICGLOSSMAP") || m.IsKeywordEnabled("_METALLICSPECGLOSSMAP") || m.IsKeywordEnabled("_SPECGLOSSMAP")
                || m.IsKeywordEnabled("_SPECULAR_SETUP") || m.shader.name == "Standard (Specular setup)"
                || m.IsKeywordEnabled("_DETAIL_MULX2") || m.IsKeywordEnabled("_DETAIL_SCALED")
                || (m.IsKeywordEnabled("_SMOOTHNESS_TEXTURE_ALBEDO_CHANNEL_A") && m.HasProperty("_Metallic") && m.GetFloat("_Metallic") > 0 && Cutoff(m) == 0);
        }

        // How metallic and smooth a Standard / URP Lit material is.
        // shortcut: a metallic map counts by its average, all metal or none, upgrade to per texel if half rusted objects need it.
        static void Metal(Material m, bool maps, out float metal, out float smooth)
        {
            metal = m.GetFloat("_Metallic");
            smooth = m.HasProperty("_Smoothness") ? m.GetFloat("_Smoothness") : m.HasProperty("_Glossiness") ? m.GetFloat("_Glossiness") : 0.5f;
            if (!maps || !(m.IsKeywordEnabled("_METALLICGLOSSMAP") || m.IsKeywordEnabled("_METALLICSPECGLOSSMAP")) || !m.HasProperty("_MetallicGlossMap") || !m.GetTexture("_MetallicGlossMap")) return;
            Color average = AverageColor(m.GetTexture("_MetallicGlossMap"));
            metal = average.r;
            smooth = average.a * (m.HasProperty("_GlossMapScale") && !GraphicsSettings.currentRenderPipeline ? m.GetFloat("_GlossMapScale") : smooth);
        }

        static bool IsMetal(Material m)
        {
            if (!KnownShader(m.shader) || !m.HasProperty("_Metallic") || m.IsKeywordEnabled("_SPECULAR_SETUP") || m.shader.name == "Standard (Specular setup)") return false;
            float metal, smooth;
            Metal(m, true, out metal, out smooth);
            return metal >= 0.5f;
        }

        // Bounce color as the Standard / URP Lit META pass gives it to Unity's bake: diffuse part plus a little specular.
        // spec: the part that does not depend on the albedo texture, added after it. Metallic workflow, sliders only.
        // reflects: a metal, traced as one (see MetalDir in AnyBakeCore.hlsl); spec is then minus its roughness.
        static Color Albedo(Material m, bool reflects, out float spec)
        {
            Color c = m.HasProperty("_BaseColor") ? m.GetColor("_BaseColor").linear : m.HasProperty("_Color") ? m.GetColor("_Color").linear : Color.white;
            if (!m.HasProperty("_Metallic")) { spec = 0; return c; } // unlit and simple shaders: their META pass gives the plain color
            float metal, smooth;
            Metal(m, reflects, out metal, out smooth);
            float rough = (1 - smooth) * (1 - smooth);
            float k = 0.96f * (1 - metal) + metal * rough * 0.5f;
            spec = 0.04f * (1 - metal) * rough * 0.5f;
            if (reflects) { k = 1; spec = -Mathf.Max(rough, 0.001f); }
            return new Color(c.r * k, c.g * k, c.b * k, c.a);
        }

        // Alpha cutoff of a cutout material; -1 for a transparent (blended) one, which lets 1 - alpha of the light through
        // each surface, uncolored, as Unity's bake does (measured: an alpha 0.3 pane passes 0.7 x 0.7); 0 for opaque.
        internal static float Cutoff(Material m)
        {
            // Shader Graph alpha clip is only told by its render queue, and has no _Cutoff: its META pass clips.
            bool cut = m.IsKeywordEnabled("_ALPHATEST_ON") || new[] { "TransparentCutout", "TreeLeaf", "TreeTransparentCutout" }.Contains(m.GetTag("RenderType", true)) || (!KnownShader(m.shader) && m.renderQueue >= 2450 && m.renderQueue < 2500);
            if (cut) return m.HasProperty("_Cutoff") ? m.GetFloat("_Cutoff") : KnownShader(m.shader) ? 0 : 0.5f; // Unity's own always have one
            return m.GetTag("RenderType", true) == "Transparent" ? -1 : 0;
        }

        static bool Emissive(Material m)
        {
            return (m.globalIlluminationFlags & MaterialGlobalIlluminationFlags.BakedEmissive) != 0
                && ((m.IsKeywordEnabled("_EMISSION") && m.HasProperty("_EmissionColor")) || (Hdrp && m.HasProperty("_EmissiveColor")));
        }

        // Emitted color as the bake sees it: HDRP keeps it linear with its intensity in _EmissiveColor;
        // the built-in Standard META pass linearizes _EmissionColor, URP Lit does not (both measured against Unity's bake).
        static Color Emission(Material m)
        {
            if (!Emissive(m)) return Color.black;
            if (Hdrp && m.HasProperty("_EmissiveColor")) return m.GetColor("_EmissiveColor");
            Color e = m.GetColor("_EmissionColor");
            return GraphicsSettings.currentRenderPipeline ? e : e.linear;
        }

        static int EmissionMapSlice(Material m, Func<Object, int> slice)
        {
            if (!Emissive(m)) return 0;
            string map = Hdrp && m.HasProperty("_EmissiveColorMap") ? "_EmissiveColorMap" : m.HasProperty("_EmissionMap") ? "_EmissionMap" : null;
            return map != null ? slice(m.GetTexture(map)) : 0;
        }

        // UV seams of a mesh: edges that are one edge on the surface (same positions, smooth normals) but two edges in the
        // lightmap. Three entries per seam: the edge's lightmap UVs (start, end) on each side, then its normal (mesh space).
        // The default hashes of Vector3 and of long (high half XOR low half) collide massively on regular grids such as
        // terrains, which made seam finding quadratic (minutes per terrain). These mix all bits.
        class ExactPosition : IEqualityComparer<Vector3>
        {
            public bool Equals(Vector3 a, Vector3 b) { return a.x == b.x && a.y == b.y && a.z == b.z; }
            public int GetHashCode(Vector3 v) { unchecked { return v.x.GetHashCode() * 73856093 ^ v.y.GetHashCode() * 19349663 ^ v.z.GetHashCode() * 83492791; } }
        }
        class MixedLong : IEqualityComparer<long>
        {
            public bool Equals(long a, long b) { return a == b; }
            public int GetHashCode(long k) { unchecked { ulong x = (ulong)k * 0x9E3779B97F4A7C15UL; return (int)(x >> 32) ^ (int)x; } }
        }

        static List<Vector4> Seams(Mesh mesh, Vector2[] luv, out List<Rim> rims)
        {
            const int MostRims = 20000; // shortcut: a mesh with more hard edges (a flat shaded sculpture) is not matched with its neighbors, upgrade if one shows
            var stops = new List<int>();
            var verts = mesh.vertices; var normals = mesh.normals; var tris = Triangles(mesh, -1);
            var ids = new Dictionary<Vector3, int>(new ExactPosition());
            var pid = new int[verts.Length]; // vertices at the same position share an id
            for (int i = 0; i < verts.Length; i++)
                if (!ids.TryGetValue(verts[i], out pid[i])) ids[verts[i]] = pid[i] = ids.Count;
            var open = new Dictionary<long, int>(new MixedLong()); // edge (by position ids) -> first triangle corner that had it
            var result = new List<Vector4>();
            for (int i = 0; i < tris.Length; i++)
            {
                int a = tris[i], b = tris[i - i % 3 + (i + 1) % 3], other;
                long key = pid[a] < pid[b] ? ((long)pid[a] << 32) | (uint)pid[b] : ((long)pid[b] << 32) | (uint)pid[a];
                if (!open.TryGetValue(key, out other)) { open[key] = i; continue; }
                if (other >= 0) open[key] = ~other; else other = ~other; // below 0: has another side
                int c = tris[other], d = tris[other - other % 3 + (other + 1) % 3];
                if (pid[c] != pid[a]) { int swap = c; c = d; d = swap; } // same direction on both sides
                if (luv[a] == luv[c] && luv[b] == luv[d]) continue; // joined in the lightmap too
                // A hard edge is lit differently on each side for real.
                if (normals.Length == verts.Length && (Vector3.Dot(normals[a], normals[c]) < 0.9f || Vector3.Dot(normals[b], normals[d]) < 0.9f)) { stops.Add(i); stops.Add(other); continue; }
                result.Add(new Vector4(luv[a].x, luv[a].y, luv[b].x, luv[b].y));
                result.Add(new Vector4(luv[c].x, luv[c].y, luv[d].x, luv[d].y));
                result.Add(normals.Length == verts.Length ? (normals[a] + normals[b]).normalized : Vector3.zero);
            }
            stops.AddRange(open.Values.Where(i => i >= 0));
            rims = new List<Rim>();
            if (stops.Count <= MostRims && normals.Length == verts.Length)
                foreach (int i in stops.Distinct())
                {
                    int a = tris[i], b = tris[i - i % 3 + (i + 1) % 3];
                    rims.Add(new Rim { a = verts[a], b = verts[b], normal = (normals[a] + normals[b]).normalized, ua = luv[a], ub = luv[b] });
                }
            return result;
        }

        // Makes both sides of every seam of this atlas agree where Unity samples them: along each seam, the bilinear value
        // read through one chart must equal the one read through the other. Solved by least squares over every texel those
        // reads touch (4 per side), with a pull back to the baked value so texels only move as much as the seams need.
        // Direction maps and shadowmasks too: channels, 3 or 4.
        class Joints { public float[] normals; public List<(Vector2 a0, Vector2 a1, Vector2 b0, Vector2 b1, Vector3 normal)> edges = new List<(Vector2, Vector2, Vector2, Vector2, Vector3)>(); }

        // The edges that meet on the surface and are apart in this lightmap, in texels: within an object, and where two objects continue each other,
        // such as pieces of a wall (the same two ends, to the millimeter, and the same normal). Null without any.
        static Joints FindJoints(RenderTexture nrm, int A, List<Receiver> receivers, int atlas)
        {
            const int MostRims = 1000000; // shortcut: past that many hard edges in one lightmap, objects are not matched with each other, upgrade if one shows
            var found = new Joints();
            var here = receivers.Where(r => r.atlas == atlas).ToArray();
            bool match = here.Sum(r => (long)r.rims.Count) <= MostRims;
            var last = new Dictionary<long, int>(new MixedLong()); // place of an edge -> the last one found there, which knows the one before
            var rims = new List<(Receiver of, Rim rim, int before)>(); // in the world and in texels
            foreach (var r in here)
            {
                Func<float, float, Vector2> texel = (u, v) => new Vector2(u * r.st.x + r.st.z, v * r.st.y + r.st.w) * A;
                for (int i = 0; i < r.seams.Count; i += 3)
                {
                    Vector4 ea = r.seams[i], eb = r.seams[i + 1];
                    found.edges.Add((texel(ea.x, ea.y), texel(ea.z, ea.w), texel(eb.x, eb.y), texel(eb.z, eb.w), r.n2w.MultiplyVector(r.seams[i + 2]).normalized));
                }
                if (match) foreach (var rim in r.rims)
                {
                    var w = new Rim { a = r.l2w.MultiplyPoint3x4(rim.a), b = r.l2w.MultiplyPoint3x4(rim.b), normal = r.n2w.MultiplyVector(rim.normal).normalized, ua = texel(rim.ua.x, rim.ua.y), ub = texel(rim.ub.x, rim.ub.y) };
                    long key = unchecked(Place(w.a) + Place(w.b)); // whichever way it runs
                    int o;
                    if (!last.TryGetValue(key, out o)) o = -1;
                    last[key] = rims.Count; rims.Add((r, w, o));
                    for (int near = 0; o >= 0 && near < 16; o = rims[o].before, near++) // not all of a pile of copies in one place
                    {
                        var other = rims[o].rim;
                        if (rims[o].of == r || Vector3.Dot(other.normal, w.normal) < 0.95f) continue;
                        if ((other.a - w.a).sqrMagnitude < 4e-6f && (other.b - w.b).sqrMagnitude < 4e-6f) found.edges.Add((other.ua, other.ub, w.ua, w.ub, w.normal));
                        else if ((other.a - w.b).sqrMagnitude < 4e-6f && (other.b - w.a).sqrMagnitude < 4e-6f) found.edges.Add((other.ua, other.ub, w.ub, w.ua, w.normal));
                    }
                }
            }
            if (found.edges.Count == 0) return null;
            var normals = new Texture2D(A, A, TextureFormat.RGBAFloat, false, true);
            RenderTexture.active = nrm;
            normals.ReadPixels(new Rect(0, 0, A, A), 0, 0);
            found.normals = normals.GetRawTextureData<float>().ToArray();
            Object.DestroyImmediate(normals);
            return found;
        }
        static long Place(Vector3 v) { unchecked { return (long)Math.Round(v.x * 1000.0) * 73856093 ^ (long)Math.Round(v.y * 1000.0) * 19349663 ^ (long)Math.Round(v.z * 1000.0) * 83492791; } }

        static void FixSeams(Color[] px, Joints joints, int A, int channels = 3)
        {
            if (joints == null) return;
            const float Keep = 0.1f; // weight of the pull back to the baked value, against 1 per seam sample
            var nd = joints.normals;
            var slot = new Dictionary<int, int>(); // texel -> variable
            var texels = new List<int>();
            var rowVar = new List<int>(); var rowW = new List<float>(); // 8 entries per seam sample: side A (+), side B (-)
            var fa = new int[4]; var fb = new int[4]; var wa = new float[4]; var wb = new float[4];
            Func<Vector2, int[], float[], Vector3, bool> footprint = (p, idx, w, normal) =>
            {
                float fx = p.x - 0.5f, fy = p.y - 0.5f;
                int x0 = Mathf.FloorToInt(fx), y0 = Mathf.FloorToInt(fy);
                float tx = fx - x0, ty = fy - y0;
                for (int k = 0; k < 4; k++)
                {
                    int x = Mathf.Clamp(x0 + (k & 1), 0, A - 1), y = Mathf.Clamp(y0 + (k >> 1), 0, A - 1);
                    idx[k] = y * A + x;
                    w[k] = ((k & 1) == 1 ? tx : 1 - tx) * ((k >> 1) == 1 ? ty : 1 - ty);
                    // On objects with less than a texel per chart, a texel under the seam often belongs to another face:
                    // then this spot of the seam is left alone. Texels with no surface (grown by dilation) are fine.
                    var m = new Vector3(nd[idx[k] * 4], nd[idx[k] * 4 + 1], nd[idx[k] * 4 + 2]);
                    if (w[k] > 0.01f && m.sqrMagnitude > 1e-6f && Vector3.Dot(m.normalized, normal) < 0.7f) return false;
                }
                return true;
            };
            Func<int[], float[], float> lum = (idx, w) => { float v = 0; for (int k = 0; k < 4; k++) v += w[k] * (channels == 4 ? Mathf.Max(px[idx[k]].maxColorComponent, px[idx[k]].a) : px[idx[k]].maxColorComponent); return v; };
            foreach (var (a0, a1, b0, b1, normal) in joints.edges)
            {
                int n = Mathf.Max(1, Mathf.CeilToInt(2 * Mathf.Max((a1 - a0).magnitude, (b1 - b0).magnitude))); // two samples per texel
                for (int k = 0; k < n; k++)
                {
                    float t = (k + 0.5f) / n;
                    if (!footprint(Vector2.Lerp(a0, a1, t), fa, wa, normal) || !footprint(Vector2.Lerp(b0, b1, t), fb, wb, normal)) continue;
                    // Both sides show the same spot of the surface, so they should already be close. When they are far
                    // apart (objects with less than a texel per chart), the texels are unrelated: leave them alone.
                    float la = lum(fa, wa), lb = lum(fb, wb);
                    if (Mathf.Max(la, lb) > 1.5f * Mathf.Min(la, lb) + 0.01f) continue;
                    for (int side = 0; side < 2; side++)
                        for (int q = 0; q < 4; q++)
                        {
                            int texel = side == 0 ? fa[q] : fb[q], v;
                            if (!slot.TryGetValue(texel, out v)) { slot[texel] = v = texels.Count; texels.Add(texel); }
                            rowVar.Add(v); rowW.Add(side == 0 ? wa[q] : -wb[q]);
                        }
                }
            }
            if (rowVar.Count == 0) return;

            // Conjugate gradient on (S'S + Keep I) x = Keep x0, S the seam samples; one thread per channel.
            int nv = texels.Count, nr = rowVar.Count / 8;
            int[] vars = rowVar.ToArray(); float[] weights = rowW.ToArray(); // lists are several times slower to index
            var solved = new float[channels][];
            System.Threading.Tasks.Parallel.For(0, channels, c =>
            {
                var x = new float[nv]; var x0 = new float[nv]; var res = new float[nv]; var dir = new float[nv]; var mdir = new float[nv];
                var row = new float[nr];
                Action<float[], float[]> apply = (src, dst) => // dst = (S'S + Keep I) src
                {
                    for (int k = 0; k < nr; k++) { float v = 0; for (int q = k * 8; q < k * 8 + 8; q++) v += weights[q] * src[vars[q]]; row[k] = v; }
                    for (int v = 0; v < nv; v++) dst[v] = Keep * src[v];
                    for (int k = 0; k < nr; k++) for (int q = k * 8; q < k * 8 + 8; q++) dst[vars[q]] += weights[q] * row[k];
                };
                for (int v = 0; v < nv; v++) x[v] = x0[v] = px[texels[v]][c];
                apply(x, mdir);
                double rr = 0;
                for (int v = 0; v < nv; v++) { res[v] = Keep * x0[v] - mdir[v]; dir[v] = res[v]; rr += res[v] * res[v]; }
                double enough = Math.Max(1e-12, rr * 1e-6); // what is left of the steps: a thousandth, too little to see
                for (int iter = 0; iter < 100 && rr > enough; iter++)
                {
                    apply(dir, mdir);
                    double dm = 0; for (int v = 0; v < nv; v++) dm += dir[v] * mdir[v];
                    float alpha = (float)(rr / dm);
                    double rr2 = 0;
                    for (int v = 0; v < nv; v++) { x[v] += alpha * dir[v]; res[v] -= alpha * mdir[v]; rr2 += res[v] * res[v]; }
                    float beta = (float)(rr2 / rr); rr = rr2;
                    for (int v = 0; v < nv; v++) dir[v] = res[v] + beta * dir[v];
                }
                solved[c] = x;
            });
            for (int v = 0; v < nv; v++) for (int c = 0; c < channels; c++) px[texels[v]][c] = Mathf.Max(0, solved[c][v]);
        }

        // Unity 2023.1 renamed the scene searches; the old names are deprecated in Unity 6.
        // HDRP's StaticLightingSky component (read by name: AnyBake does not reference HDRP) with a sky chosen.
        static bool HdrpStaticSkySet()
        {
            foreach (var c in All<MonoBehaviour>())
            {
                var t = c.GetType();
                if (t.Name != "StaticLightingSky" || !c.isActiveAndEnabled) continue;
                var id = t.GetProperty("staticLightingSkyUniqueID"); var profile = t.GetProperty("profile");
                if (id != null && profile != null && (int)id.GetValue(c, null) != 0 && (Object)profile.GetValue(c, null)) return true;
            }
            return false;
        }

        // Unity 6.3 took the setting away: its bakes always read cookies.
#if UNITY_6000_3_OR_NEWER
        internal static bool CookiesOn { get { return true; } }
#else
        internal static bool CookiesOn { get { return EditorSettings.enableCookiesInLightmapper; } }
#endif

        internal static T[] All<T>() where T : Object
        {
#if UNITY_2023_1_OR_NEWER
            return Object.FindObjectsByType<T>(FindObjectsSortMode.None);
#else
            return Object.FindObjectsOfType<T>();
#endif
        }

#if UNITY_2022_1_OR_NEWER
        // Empty acceleration structure, filled by hand. Unity 6 renamed its settings type.
        // One mesh holding the whole scene, so PrimitiveIndex() is the index into _Tris / _Mats. once: its cut part calls the any-hit shader once per triangle.
        // made: what to destroy after the bake.
        internal static RayTracingAccelerationStructure SceneAccel(Vector3[] verts, int cutStart, bool once, out Object[] made)
        {
            var hitShader = Shader.Find("Hidden/AnyBake/Hit");
            var mesh = new Mesh { indexFormat = IndexFormat.UInt32 };
            mesh.SetVertices(verts);
            var idx = Enumerable.Range(0, verts.Length).ToArray();
            bool hasCut = cutStart < verts.Length / 3 && cutStart > 0;
            if (hasCut)
            {
                mesh.subMeshCount = 2;
                mesh.SetTriangles(idx.Take(cutStart * 3).ToArray(), 0); mesh.SetTriangles(idx.Skip(cutStart * 3).ToArray(), 1);
            }
            else mesh.SetTriangles(idx, 0);
            var hitMat = new Material(hitShader); var hitMatCut = new Material(hitShader);
            hitMatCut.SetFloat("_PrimOffset", hasCut ? cutStart : 0);
            var opaqueFlags = RayTracingSubMeshFlags.Enabled | RayTracingSubMeshFlags.ClosestHitOnly;
            var cutFlags = RayTracingSubMeshFlags.Enabled | (once ? RayTracingSubMeshFlags.UniqueAnyHitCalls : 0);
            var go = new GameObject("AnyBake RT", typeof(MeshFilter), typeof(MeshRenderer)) { hideFlags = HideFlags.HideAndDontSave };
            go.GetComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = go.GetComponent<MeshRenderer>();
            renderer.sharedMaterials = hasCut ? new[] { hitMat, hitMatCut } : new[] { cutStart == 0 ? hitMatCut : hitMat };
            made = new Object[] { go, mesh, hitMat, hitMatCut };
            var accel = NewAccel();
            accel.AddInstance(renderer, hasCut ? new[] { opaqueFlags, cutFlags } : new[] { cutStart == 0 ? cutFlags : opaqueFlags }, false, false, 0xFF);
            accel.Build();
            return accel;
        }

        internal static RayTracingAccelerationStructure NewAccel()
        {
#if UNITY_6000_0_OR_NEWER
            return new RayTracingAccelerationStructure(new RayTracingAccelerationStructure.Settings(
                RayTracingAccelerationStructure.ManagementMode.Manual, RayTracingAccelerationStructure.RayTracingModeMask.Everything, ~0));
#else
            return new RayTracingAccelerationStructure(new RayTracingAccelerationStructure.RASSettings(
                RayTracingAccelerationStructure.ManagementMode.Manual, RayTracingAccelerationStructure.RayTracingModeMask.Everything, ~0));
#endif
        }
#endif

        // What a bake sees: meshes, and skinned ones marked Contribute GI (furniture, statues, cloth) in the pose they have now. Not those an
        // animation moves, static or not: their shadow would stay behind.
        internal static Renderer[] Shapes() { return All<Renderer>().Where(r => r is MeshRenderer || r is SkinnedMeshRenderer && !Animated(r)).ToArray(); }
        static bool Animated(Renderer r)
        {
            return r.GetComponentsInParent<Animator>(true).Any(a => a.enabled && a.runtimeAnimatorController) || r.GetComponentsInParent<Animation>(true).Any(a => a.enabled && a.clip);
        }
        internal static Mesh MeshOf(Renderer r)
        {
            var skin = r as SkinnedMeshRenderer;
            if (skin) return skin.sharedMesh;
            var mf = r.GetComponent<MeshFilter>();
            return mf ? mf.sharedMesh : null;
        }
        // A skinned mesh comes as a new one, to destroy after use.
        internal static Mesh PosedMesh(Renderer r)
        {
            var skin = r as SkinnedMeshRenderer;
            if (!skin || !skin.sharedMesh) return MeshOf(r);
            var mesh = new Mesh { name = skin.sharedMesh.name, hideFlags = HideFlags.HideAndDontSave };
            skin.BakeMesh(mesh, true);
            return mesh;
        }
        // Skinned renderers have these two in their file only (the Inspector's Debug mode shows them).
        internal static bool TakesLightmap(Renderer r) { var mr = r as MeshRenderer; return mr ? mr.receiveGI == ReceiveGI.Lightmaps : r is SkinnedMeshRenderer && new SerializedObject(r).FindProperty("m_ReceiveGI").intValue == (int)ReceiveGI.Lightmaps; }
        internal static float LightmapScale(Renderer r) { var mr = r as MeshRenderer; return mr ? mr.scaleInLightmap : new SerializedObject(r).FindProperty("m_ScaleInLightmap").floatValue; }

        // Models used by lightmapped renderers whose meshes have no lightmap UVs; other: such meshes that are not from a model.
        public static List<ModelImporter> ModelsWithoutLightmapUVs(out int other)
        {
            var found = new Dictionary<string, ModelImporter>();
            other = 0;
            foreach (var mr in Shapes())
            {
                if (!mr.enabled || !mr.gameObject.activeInHierarchy || !GameObjectUtility.AreStaticEditorFlagsSet(mr.gameObject, StaticEditorFlags.ContributeGI)) continue;
                var mesh = MeshOf(mr);
                if (!mesh || mesh.HasVertexAttribute(VertexAttribute.TexCoord1)) continue;
                var imp = AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(mesh)) as ModelImporter;
                if (imp) found[imp.assetPath] = imp; else other++;
            }
            return found.Values.ToList();
        }

        // Emissive renderers whose glowing faces cover less than a texel of their own lightmap (most of their emissive area
        // in triangles thinner than one texel). Unity's bake draws emission in the emitter's lightmap, so it drops such
        // emission (measured on HordeVR's merged lamp mesh: 0 in Unity's bake); AnyBake takes it from the material and keeps it.
        // shortcut: probe-lit emitters are sized like lightmapped ones, upgrade if Unity is found to size them otherwise.
        public static List<Renderer> TinyEmitters(float texelsPerUnit)
        {
            var found = new List<Renderer>();
            foreach (var mr in All<MeshRenderer>())
            {
                if (!mr.enabled || !mr.gameObject.activeInHierarchy || !GameObjectUtility.AreStaticEditorFlagsSet(mr.gameObject, StaticEditorFlags.ContributeGI)) continue;
                var mats = mr.sharedMaterials;
                if (!mats.Any(m => m && Emissive(m))) continue;
                var mf = mr.GetComponent<MeshFilter>();
                var mesh = mf ? mf.sharedMesh : null;
                if (!mesh) continue;
                var v = mesh.vertices; var uv = mesh.uv2.Length == v.Length ? mesh.uv2 : mesh.uv;
                if (uv.Length != v.Length) continue;
                var l2w = mr.localToWorldMatrix;
                Func<int, Vector3> P = i => l2w.MultiplyPoint3x4(v[i]);
                var all = Triangles(mesh, -1); float area = 0, uvArea = 0;
                for (int i = 0; i < all.Length; i += 3)
                {
                    area += Vector3.Cross(P(all[i + 1]) - P(all[i]), P(all[i + 2]) - P(all[i])).magnitude * 0.5f;
                    Vector2 e = uv[all[i + 1]] - uv[all[i]], f = uv[all[i + 2]] - uv[all[i]]; uvArea += Mathf.Abs(e.x * f.y - e.y * f.x) * 0.5f;
                }
                if (uvArea < 1e-8f) continue;
                float texels = Mathf.Sqrt(area / uvArea) * texelsPerUnit * Mathf.Max(mr.scaleInLightmap, 1e-3f); // texels across the UV square, as in the bake
                float glow = 0, thin = 0;
                for (int sub = 0; sub < mesh.subMeshCount && sub < mats.Length; sub++)
                {
                    if (!mats[sub] || !Emissive(mats[sub])) continue;
                    var idx = mesh.GetTriangles(sub);
                    for (int i = 0; i < idx.Length; i += 3)
                    {
                        float a = Vector3.Cross(P(idx[i + 1]) - P(idx[i]), P(idx[i + 2]) - P(idx[i])).magnitude * 0.5f;
                        Vector2 ua = uv[idx[i]], ub = uv[idx[i + 1]], uc = uv[idx[i + 2]];
                        Vector2 ext = Vector2.Max(ua, Vector2.Max(ub, uc)) - Vector2.Min(ua, Vector2.Min(ub, uc));
                        glow += a;
                        if (Mathf.Min(ext.x, ext.y) * texels < 1) thin += a;
                    }
                }
                if (glow > 0 && thin > glow * 0.5f) found.Add(mr);
            }
            return found;
        }

        // Turns on Unity's own "Generate Lightmap UVs" import option and reimports.
        public static void GenerateLightmapUVs(List<ModelImporter> models)
        {
            try
            {
                AssetDatabase.StartAssetEditing();
                foreach (var m in models) { m.generateSecondaryUV = true; m.SaveAndReimport(); }
            }
            finally { AssetDatabase.StopAssetEditing(); }
        }

        // Shadowmask channels as Unity gives them: mixed lights that cast shadows, directional ones first, each takes the
        // lowest of the four channels no light it overlaps already holds; lights left without one get -1.
        // Overlap as measured on Unity's bake: spheres of their range (area lights: whole sphere, even behind them), but a spot
        // only reaches the box of its cone (two spots side by side pointing down share a channel).
        // shortcut: a spot against another light compares boxes, upgrade if channels run out where Unity's do not.
        internal static Dictionary<Light, int> ShadowmaskChannels(List<Light> lights, MixedLightingMode mode)
        {
            var channel = new Dictionary<Light, int>();
            if (mode == MixedLightingMode.IndirectOnly) return channel; // Subtractive gets channels too, as Unity gives them
            Func<Light, Light, bool> overlap = (a, b) => a.type == LightType.Directional || b.type == LightType.Directional
                || (a.type == LightType.Spot || b.type == LightType.Spot ? LightBox(a).Intersects(LightBox(b))
                    : Vector3.Distance(a.transform.position, b.transform.position) < Reach(a) + Reach(b));
            foreach (var l in lights.Where(l => ModeOf(l) == LightmapBakeType.Mixed && l.shadows != LightShadows.None)
                .OrderBy(l => l.type == LightType.Directional ? 0 : 1))
            {
                int used = 0;
                foreach (var kv in channel) if (kv.Value >= 0 && overlap(l, kv.Key)) used |= 1 << kv.Value;
                int ch = 0;
                while (ch < 4 && (used & (1 << ch)) != 0) ch++;
                channel[l] = ch < 4 ? ch : -1;
            }
            return channel;
        }

        // How far a light reaches: its range, plus half the size of an area light (where Unity's bake stops it), which Light.range
        // already holds before Unity 6.
        static float Reach(Light l)
        {
#if UNITY_6000_0_OR_NEWER
            return l.range + (l.type == LightType.Disc ? l.areaSize.x * 0.5f : l.type == LightType.Rectangle ? l.areaSize.magnitude * 0.5f : 0);
#else
            return l.range;
#endif
        }

        // The box a light reaches: a spot's cone (capped by its range sphere), else the box of its reach.
        static Bounds LightBox(Light l)
        {
            Vector3 p = l.transform.position;
            float r = Reach(l);
            if (l.type != LightType.Spot) return new Bounds(p, Vector3.one * 2 * r);
            Vector3 d = l.transform.forward;
            float half = l.spotAngle * 0.5f * Mathf.Deg2Rad, cos = Mathf.Cos(half);
            Vector3 c = p + d * r * cos; // the cone's base circle, radius r sin(half)
            Vector3 lo = p, hi = p;
            for (int i = 0; i < 3; i++)
            {
                float ext = r * Mathf.Sin(half) * Mathf.Sqrt(Mathf.Max(0, 1 - d[i] * d[i]));
                hi[i] = Mathf.Max(hi[i], d[i] >= cos ? p[i] + r : c[i] + ext); // the cap reaches p + r where the axis lies inside the cone
                lo[i] = Mathf.Min(lo[i], -d[i] >= cos ? p[i] - r : c[i] - ext);
            }
            var box = new Bounds(); box.SetMinMax(lo, hi);
            return box;
        }

        // Fills shadowmask texels the bake dropped (marked -1) from their neighbors, 8 texels out, like the GPU Dilate.
        // shortcut: runs on the CPU (about a second per 2048px lightmap), upgrade to a GPU pass if it shows in bake times.
        static Color[] DilateMask(Color[] px, int A)
        {
            for (int it = 0; it < 8; it++)
            {
                var next = (Color[])px.Clone();
                for (int y = 0; y < A; y++)
                    for (int x = 0; x < A; x++)
                    {
                        int i = y * A + x;
                        if (px[i].a >= 0) continue;
                        Color sum = Color.clear; int n = 0;
                        for (int dy = -1; dy <= 1; dy++)
                            for (int dx = -1; dx <= 1; dx++)
                            {
                                int qx = x + dx, qy = y + dy;
                                if (qx < 0 || qy < 0 || qx >= A || qy >= A) continue;
                                Color q = px[qy * A + qx];
                                if (q.a >= 0) { sum += q; n++; }
                            }
                        if (n > 0) next[i] = sum / n;
                    }
                px = next;
            }
            for (int i = 0; i < px.Length; i++) if (px[i].a < 0) px[i] = Color.clear;
            return px;
        }

        static uint MixBits(uint h) { unchecked { h ^= h >> 16; h *= 0x7FEB352Du; h ^= h >> 15; h *= 0x846CA68Bu; h ^= h >> 16; return h; } } // as in AnyBakeMat.hlsl

        // The path tracer's lights by place (layout: see _LightIds in AnyBakeCore.hlsl), so that a point only looks at the lights
        // whose range reaches it. lights: 7 vectors each, as in Baker. Returns _LightGrid.
        const int LampNear = 8; // LAMP_NEAR in AnyBakeCore.hlsl
        internal static Vector4 LightGrid(List<Vector4> lights, out int[] cells, out uint[] ids)
        {
            int count = lights.Count / 7;
            // Small cells follow the ranges closely; bigger ones when that would take too many entries.
            var ranges = Enumerable.Range(0, count).Where(i => lights[i * 7].w > 0).Select(i => lights[i * 7 + 1].w).OrderBy(r => r).ToArray();
            float size = ranges.Length > 0 ? Mathf.Max(ranges[ranges.Length / 2] / 4, 1e-3f) : 1;
            while (ranges.Where(r => r <= 16 * size).Sum(r => Math.Pow(2 * r / size + 1, 3)) > 4e6) size *= 1.5f;
            // Directional and box lights, and those that reach a great many cells, are tested everywhere.
            Func<int, bool> local = i => lights[i * 7].w > 0 && lights[i * 7 + 1].w <= 16 * size;
            var far = Enumerable.Range(0, count).Where(i => !local(i)).ToList();
            bool grid = count - far.Count >= 8; // a few lights are as quick to test directly
            if (!grid) far = Enumerable.Range(0, count).ToList();
            var all = new List<uint> { (uint)far.Count };
            all.AddRange(far.Select(i => (uint)i));
            var lists = new Dictionary<Vector3Int, List<uint>>();
            for (int i = 0; grid && i < count; i++)
            {
                if (!local(i)) continue;
                Vector3 p = lights[i * 7];
                // A little wider than the range: the path tracer may round a point on a cell's edge into the next cell.
                float reach = lights[i * 7 + 1].w + size * 0.01f + 1e-5f * Mathf.Max(Mathf.Abs(p.x), Mathf.Abs(p.y), Mathf.Abs(p.z));
                Vector3Int lo = Vector3Int.FloorToInt((p - Vector3.one * reach) / size), hi = Vector3Int.FloorToInt((p + Vector3.one * reach) / size);
                for (int z = lo.z; z <= hi.z; z++)
                    for (int y = lo.y; y <= hi.y; y++)
                        for (int x = lo.x; x <= hi.x; x++)
                        {
                            var c = new Vector3Int(x, y, z);
                            Vector3 min = (Vector3)c * size;
                            if ((Vector3.Max(min, Vector3.Min(p, min + Vector3.one * size)) - p).sqrMagnitude > reach * reach) continue;
                            List<uint> list;
                            if (!lists.TryGetValue(c, out list)) lists[c] = list = new List<uint>();
                            list.Add((uint)i);
                        }
            }
            int slots = Mathf.NextPowerOfTwo(lists.Count * 2 + 1);
            cells = new int[slots * 4];
            // Strongest first, as seen from the nearest point of the cell: the path tracer looks at all of these, and at a share of the rest.
            System.Threading.Tasks.Parallel.ForEach(lists.Where(l => l.Value.Count > LampNear), kv =>
            {
                Vector3 min = (Vector3)kv.Key * size;
                var power = kv.Value.ToDictionary(i => i, i =>
                {
                    int k = (int)i * 7; Vector3 p = lights[k], c = lights[k + 1], ind = lights[k + 6];
                    c = Vector3.Max(c, ind);
                    return (c.x + c.y + c.z) * (lights[k].w > 2 ? lights[k + 2].w : 1) / ((Vector3.Max(min, Vector3.Min(p, min + Vector3.one * size)) - p).sqrMagnitude + size * size * 0.01f);
                });
                kv.Value.Sort((a, b) => power[b] != power[a] ? power[b].CompareTo(power[a]) : a.CompareTo(b));
            });
            foreach (var kv in lists)
            {
                uint s;
                unchecked { s = MixBits((uint)kv.Key.x * 73856093u ^ (uint)kv.Key.y * 19349663u ^ (uint)kv.Key.z * 83492791u) & (uint)(slots - 1); }
                while (cells[s * 4 + 3] != 0) s = (s + 1) & (uint)(slots - 1);
                cells[s * 4] = kv.Key.x; cells[s * 4 + 1] = kv.Key.y; cells[s * 4 + 2] = kv.Key.z; cells[s * 4 + 3] = all.Count;
                all.Add((uint)kv.Value.Count); all.AddRange(kv.Value);
            }
            ids = all.ToArray();
            return new Vector4(grid ? 1 / size : 0, slots - 1, 0, 0);
        }

        // Whether Unity 6 will bake the active scene when it opens, which drops AnyBake's lightmaps: only its own lighting data in the
        // project stops it (without any, lightingDataAsset still returns something).
        internal static bool BakesOnLoad
        {
            get
            {
#if UNITY_6000_0_OR_NEWER
                return Lightmapping.bakeOnSceneLoad == Lightmapping.BakeOnSceneLoadMode.IfMissingLightingData && !AssetDatabase.GetAssetPath(Lightmapping.lightingDataAsset).StartsWith("Assets/");
#else
                return false;
#endif
            }
        }

        // The brightest lightmap value the platform's Lightmap Encoding keeps in a Linear project: 2 (Low, dLDR) or 5 (Normal,
        // RGBM) before the gamma of 2.2, no limit for High. The setting has no public API.
        internal static float EncodingLimit(BuildTarget target)
        {
            var get = typeof(PlayerSettings).GetMethods(System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)
                .FirstOrDefault(m => (m.Name == "GetLightmapEncodingQualityForPlatform" || m.Name == "GetLightmapEncodingQualityForPlatformGroup") && m.GetParameters().Length == 1);
            if (get == null) return float.PositiveInfinity;
            object platform = target;
            if (get.GetParameters()[0].ParameterType == typeof(BuildTargetGroup)) platform = BuildPipeline.GetBuildTargetGroup(target);
            string quality = get.Invoke(null, new[] { platform }).ToString();
            return quality == "Low" ? Mathf.Pow(2, 2.2f) : quality == "Normal" ? Mathf.Pow(5, 2.2f) : float.PositiveInfinity;
        }

        // The place a mesh takes in a lightmap of `size`: scales, texels per unit of its lightmap UVs; w and h, in texels. area: of its surface in the world.
        // Returns the texels per unit its longest side really gets: less than wanted when the object is too big for one lightmap, 0 without usable UVs.
        static float AtlasRect(Mesh mesh, Vector2[] luv, float area, float wanted, int size, out Vector2 uvMin, out Vector2 scales, out int w, out int h)
        {
            var all = Triangles(mesh, -1);
            float uvArea = 0;
            uvMin = Vector2.one * float.MaxValue; scales = Vector2.zero; w = h = 0;
            Vector2 uvMax = Vector2.one * float.MinValue;
            for (int i = 0; i < all.Length; i += 3)
            {
                Vector2 a = luv[all[i]], b = luv[all[i + 1]], c = luv[all[i + 2]];
                uvArea += Mathf.Abs((b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x)) * 0.5f;
                uvMin = Vector2.Min(uvMin, Vector2.Min(a, Vector2.Min(b, c)));
                uvMax = Vector2.Max(uvMax, Vector2.Max(a, Vector2.Max(b, c)));
            }
            if (uvArea < 1e-8f) return 0;
            Vector2 ext = Vector2.Max(uvMax - uvMin, Vector2.one * 1e-5f), most = new Vector2((size - 4) / ext.x, (size - 4) / ext.y);
            // The surface itself gets the texels asked, whatever its UVs leave empty (Unity counts the empty part too: about half the detail on a box).
            float full = Mathf.Sqrt(area / uvArea) * wanted;
            // One object, with its border, cannot be larger than a lightmap. Only the side that is too long loses detail, the other one keeps it.
            scales = Vector2.Min(Vector2.one * full, most);
            float scale = Mathf.Min(scales.x, scales.y);
            // The other side takes the texels that one loses, up to half as many again: sharper shadows on big floors, for no more texels than asked.
            if (scale < full * 0.99f) scales = Vector2.Min(Vector2.one * Mathf.Min(full * full / scale, full * 1.5f), most);
            w = Mathf.Clamp(Mathf.CeilToInt(ext.x * scales.x), 2, size - 4); h = Mathf.Clamp(Mathf.CeilToInt(ext.y * scales.y), 2, size - 4);
            return scale * Mathf.Sqrt(uvArea / area);
        }

        // What a bake with these settings would give each object, without baking: for the texel view.
        // shortcut: terrains are left out of the count, upgrade if their share of the lightmaps matters.
        internal class Texels { public Renderer renderer; public Mesh mesh; public Vector2 uvMin, scale; public float detail; public double count; public bool posed, cut; } // posed: the mesh was made for this list. cut: too big for one lightmap
        internal static List<Texels> Plan(BakeSettings s, out int lightmaps, out float share)
        {
            var plan = new List<Texels>();
            var receivers = new List<Receiver>();
            foreach (var mr in Shapes())
            {
                if (!mr.enabled || !mr.gameObject.activeInHierarchy || !GameObjectUtility.AreStaticEditorFlagsSet(mr.gameObject, StaticEditorFlags.ContributeGI)
                    || !TakesLightmap(mr) || LightmapScale(mr) <= 0 || !MeshOf(mr)) continue;
                var mesh = PosedMesh(mr);
                var at = mesh.vertices.Select(v => mr.localToWorldMatrix.MultiplyPoint3x4(v)).ToArray();
                var luv = mesh.uv2.Length == at.Length ? mesh.uv2 : mesh.uv;
                float area = 0, detail = 0;
                var all = luv.Length == at.Length ? Triangles(mesh, -1) : new int[0];
                for (int i = 0; i < all.Length; i += 3) area += Vector3.Cross(at[all[i + 1]] - at[all[i]], at[all[i + 2]] - at[all[i]]).magnitude * 0.5f;
                var r = new Receiver { owner = mr, mesh = mesh };
                if (area > 0) detail = AtlasRect(mesh, luv, area, s.texelsPerUnit * LightmapScale(mr), MapSize(GroupOf(mr), s), out r.uvMin, out r.scale, out r.w, out r.h);
                if (detail <= 0) { if (mr is SkinnedMeshRenderer) Object.DestroyImmediate(mesh); continue; }
                receivers.Add(r); plan.Add(new Texels { renderer = mr, mesh = mesh, uvMin = r.uvMin, scale = r.scale, detail = detail, posed = mr is SkinnedMeshRenderer, cut = detail < s.texelsPerUnit * LightmapScale(mr) * 0.99f });
            }
            var sizes = PackAll(receivers.OrderByDescending(r => Mathf.Max(r.w, r.h)).ThenByDescending(r => Mathf.Min(r.w, r.h)).ToList(), s, out _, out share);
            lightmaps = sizes == null ? 0 : sizes.Length;
            for (int i = 0; i < plan.Count; i++) { plan[i].detail *= receivers[i].scale.x / plan[i].scale.x; plan[i].scale = receivers[i].scale; plan[i].count = (double)receivers[i].w * receivers[i].h; }
            return plan;
        }

        // About how long a bake takes on a card such as an RTX 4060 Ti, to warn before a long one. Measured on two VRChat worlds of 53 and 107 lights (software
        // ray tracing) and the stress test (hardware): 0.17 to 0.23 and 0.35 billion texels x samples x path steps per second.
        // Other cards, and scenes with more lights, have other speeds: the project's last bake on this card tells them.
        internal static double Minutes(double texels, BakeSettings s, bool hardware)
        {
            double speed = Speed(hardware);
            return Work(texels, s) / (speed > 0 ? speed : hardware ? 0.35e9 : 0.2e9) / 60;
        }
        static double Work(double texels, BakeSettings s) { return texels * s.samples * (s.bounces + 1); }
        static string SpeedKey(bool hardware) { return "AnyBake.Speed." + (hardware ? "Hardware." : "Software.") + SystemInfo.graphicsDeviceName; }
        // 0 before the first bake long enough to tell.
        internal static double Speed(bool hardware)
        {
            double speed;
            return double.TryParse(EditorUserSettings.GetConfigValue(SpeedKey(hardware)), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out speed) ? speed : 0;
        }
        // In a few seconds, what does not grow with the lightmaps weighs too much.
        internal static void Learn(double texels, BakeSettings s, bool hardware, double seconds)
        {
            if (seconds >= 10 && texels > 0) EditorUserSettings.SetConfigValue(SpeedKey(hardware), (Work(texels, s) / seconds).ToString("R", System.Globalization.CultureInfo.InvariantCulture));
        }
        internal static void ForgetSpeed(bool hardware) { EditorUserSettings.SetConfigValue(SpeedKey(hardware), ""); }
        internal static string Describe(BakeSettings s) { return string.Format("{0} samples, {1} bounces, {2:0.#} texels per meter, lightmaps up to {3}px", s.samples, s.bounces, s.texelsPerUnit, s.atlasSize); }

        static AnyBakeLightmapGroup GroupOf(Component c) { return c.GetComponentsInParent<AnyBakeLightmapGroup>(true).FirstOrDefault(); }
        static int MapSize(AnyBakeLightmapGroup g, BakeSettings s) { return g && g.lightmapSize != 0 ? Mathf.Min((int)g.lightmapSize, s.atlasSize) : s.atlasSize; }
        // Objects with the same key share lightmaps. A group without a name goes by its place in the scene, the same at every bake.
        static string GroupKey(AnyBakeLightmapGroup g)
        {
            if (!g) return "";
            if (!string.IsNullOrEmpty(g.group)) return "name " + g.group;
            string key = "";
            for (var t = g.transform; t; t = t.parent) key = "/" + t.GetSiblingIndex().ToString("D6") + key;
            return "place " + g.gameObject.scene.path + key;
        }

        // Gives every object its place. Returns the width of each lightmap, null when they do not fit in as many as allowed; share: of the detail asked, where the least is left.
        static int[] PackAll(List<Receiver> receivers, BakeSettings s, out int[] heights, out float share)
        {
            share = 1; heights = null;
            var sizes = new List<int>(); var tall = new List<int>();
            foreach (var g in receivers.GroupBy(r => (scene: s.splitByScene ? r.owner.gameObject.scene.path : "", group: GroupKey(GroupOf(r.owner)))).OrderBy(g => g.Key.scene, StringComparer.Ordinal).ThenBy(g => g.Key.group, StringComparer.Ordinal))
            {
                var group = g.ToList();
                var asked = group.Select(r => GroupOf(r.owner)).Distinct().ToArray(); // several of one name: the largest size and count
                int full = asked.Max(a => MapSize(a, s)), most = !asked[0] ? s.maxLightmaps : asked.Any(a => a.mostLightmaps == 0) ? 0 : asked.Max(a => a.mostLightmaps);
                float part;
                int count = PackWithin(group, full, sizes.Count, most, out part);
                if (count == 0) return null;
                share = Mathf.Min(share, part);
                // The last lightmap is often mostly empty: halve its height, then its width, while its objects fit. Up to 5% less detail is worth half the memory.
                int wide = full, high = full, last = sizes.Count + count - 1;
                var tail = group.Where(r => r.atlas == last).ToList();
                var was = Sizes(tail); float kept = 1;
                for (bool fits = true; fits && wide * high > 64 * 64;)
                {
                    int w = wide == high ? wide : wide / 2, h = wide == high ? high / 2 : high;
                    fits = false;
                    foreach (float less in new[] { 1, 0.98f, 0.95f })
                    {
                        if (fits || less > kept) continue;
                        Shrink(tail, was, less);
                        if (Pack(tail, w, h, last, 1) == 1) { fits = true; kept = less; wide = w; high = h; }
                    }
                }
                Shrink(tail, was, kept); SetShapes(tail); // as in the last try that fitted
                sizes.AddRange(Enumerable.Repeat(full, count - 1)); sizes.Add(wide);
                tall.AddRange(Enumerable.Repeat(full, count - 1)); tall.Add(high);
            }
            heights = tall.ToArray();
            return sizes.ToArray();
        }

        static (int w, int h, Vector2 scale)[] Sizes(List<Receiver> receivers) { return receivers.Select(r => (r.w, r.h, r.scale)).ToArray(); }
        static void Shrink(List<Receiver> receivers, (int w, int h, Vector2 scale)[] full, float part)
        {
            for (int i = 0; i < full.Length; i++)
            {
                receivers[i].w = Mathf.Max(2, Mathf.CeilToInt(full[i].w * part)); receivers[i].h = Mathf.Max(2, Mathf.CeilToInt(full[i].h * part));
                receivers[i].scale = full[i].scale * part;
            }
        }

        // Packs into at most `most` lightmaps (0: any number), with the largest share of the detail that lets everything fit. 0 lightmaps: nothing does.
        static int PackWithin(List<Receiver> receivers, int size, int first, int most, out float share)
        {
            share = 1;
            int count = Pack(receivers, size, size, first, most > 0 ? most : int.MaxValue);
            if (count > 0 || most <= 0 || receivers.Count == 0) return count;
            var full = Sizes(receivers);
            Func<float, int> pack = part => { Shrink(receivers, full, part); return Pack(receivers, size, size, first, most); };
            float fits = 0, not = 1;
            for (int i = 0; i < 9; i++) { float half = (fits + not) / 2; if (pack(half) > 0) fits = half; else not = half; }
            share = fits > 0 ? fits : 1;
            return pack(share);
        }

        // Places receivers on lightmaps of this size, in their order, each in the first one that has room for its shape. Returns the number of lightmaps used,
        // or 0 when more than max are needed (the receivers then stay where they were).
        static int Pack(List<Receiver> receivers, int width, int height, int first, int max)
        {
            var pages = new List<Page>();
            var place = new List<(Vector2Int at, int page)>(receivers.Count);
            SetShapes(receivers);
            double most = max * (double)width * height;
            if (receivers.Sum(r => (double)r.shape.count) > most) return 0;
            foreach (var r in receivers)
            {
                if (r.shape.w > width || r.shape.h > height) return 0;
                Vector2Int at; int a = 0;
                while (true)
                {
                    if (a == max) return 0;
                    if (a == pages.Count) pages.Add(new Page(width, height));
                    if (pages[a].Place(r.shape, out at)) break;
                    a++;
                }
                place.Add((at, a));
            }
            for (int i = 0; i < place.Count; i++)
            {
                var r = receivers[i];
                r.atlas = first + place[i].page;
                // In parts of the width on both sides: a bake works in squares, and cuts them to their height when it saves.
                r.st = new Vector4(r.scale.x, r.scale.y, place[i].at.x + Shape.Border - r.uvMin.x * r.scale.x, place[i].at.y + Shape.Border - r.uvMin.y * r.scale.y) / width;
            }
            return pages.Count;
        }

        // Finds the texels each receiver needs, at its size. Copies of an object share theirs.
        static void SetShapes(List<Receiver> receivers)
        {
            var uvs = new Dictionary<Mesh, Vector2[]>(); // of every triangle corner
            foreach (var r in receivers)
            {
                if (uvs.ContainsKey(r.mesh)) continue;
                var luv = r.mesh.uv2; if (luv.Length != r.mesh.vertexCount) luv = r.mesh.uv;
                uvs[r.mesh] = Triangles(r.mesh, -1).Select(i => luv[i]).ToArray();
            }
            System.Threading.Tasks.Parallel.ForEach(receivers.GroupBy(r => (r.mesh, r.uvMin, r.scale, r.w, r.h)).ToArray(), g =>
            {
                var shape = new Shape(Array.ConvertAll(uvs[g.Key.mesh], uv => Vector2.Scale(uv - g.Key.uvMin, g.Key.scale)), g.Key.w, g.Key.h);
                foreach (var r in g) r.shape = shape;
            });
        }

        // Fills the sky cube with a cubemap turned and tinted, or with one color; upperHalf: nothing below the horizon.
        static void DrawSky(RenderTexture cube, Cubemap map, Quaternion turn, Color tint, bool upperHalf)
        {
            int n = cube.width;
            var from = new Color[6][];
            var prev = RenderTexture.active;
            for (int f = 0; map && f < 6; f++)
            {
                // Halved down to the size of the sky cube, so that a small sun keeps its light.
                var face = new Texture2D(map.width, map.width, map.graphicsFormat, UnityEngine.Experimental.Rendering.TextureCreationFlags.None);
                Graphics.CopyTexture(map, f, 0, face, 0, 0);
                Texture src = face; RenderTexture last = null;
                for (int size = Mathf.Max(n, map.width / 2); ; size = Mathf.Max(n, size / 2))
                {
                    var half = RenderTexture.GetTemporary(size, size, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
                    Graphics.Blit(src, half);
                    if (last) RenderTexture.ReleaseTemporary(last);
                    src = last = half;
                    if (size == n) break;
                }
                var read = new Texture2D(n, n, TextureFormat.RGBAFloat, false, true);
                RenderTexture.active = last;
                read.ReadPixels(new Rect(0, 0, n, n), 0, 0);
                from[f] = read.GetPixels();
                RenderTexture.ReleaseTemporary(last); Object.DestroyImmediate(read); Object.DestroyImmediate(face);
            }
            RenderTexture.active = prev;
            var faces = new Cubemap(n, TextureFormat.RGBAHalf, false);
            for (int f = 0; f < 6; f++)
            {
                var px = new Color[n * n];
                for (int y = 0; y < n; y++)
                    for (int x = 0; x < n; x++)
                    {
                        float u = (x + 0.5f) / n * 2 - 1, v = (y + 0.5f) / n * 2 - 1;
                        // Unity's cube face layout, rows from the top.
                        Vector3 d = f == 0 ? new Vector3(1, -v, -u) : f == 1 ? new Vector3(-1, -v, u) : f == 2 ? new Vector3(u, 1, v) : f == 3 ? new Vector3(u, -1, -v) : f == 4 ? new Vector3(u, -v, 1) : new Vector3(-u, -v, -1);
                        if (upperHalf && d.y < 0) continue;
                        if (!map) { px[y * n + x] = tint; continue; }
                        d = turn * d;
                        Vector3 a = new Vector3(Mathf.Abs(d.x), Mathf.Abs(d.y), Mathf.Abs(d.z));
                        int g; Vector2 q;
                        if (a.x >= a.y && a.x >= a.z) { g = d.x > 0 ? 0 : 1; q = new Vector2(d.x > 0 ? -d.z : d.z, -d.y) / a.x; }
                        else if (a.y >= a.z) { g = d.y > 0 ? 2 : 3; q = new Vector2(d.x, d.y > 0 ? d.z : -d.z) / a.y; }
                        else { g = d.z > 0 ? 4 : 5; q = new Vector2(d.z > 0 ? d.x : -d.x, -d.y) / a.z; }
                        px[y * n + x] = from[g][Mathf.Min(n - 1, (int)((q.y * 0.5f + 0.5f) * n)) * n + Mathf.Min(n - 1, (int)((q.x * 0.5f + 0.5f) * n))] * tint;
                    }
                faces.SetPixels(px, (CubemapFace)f);
            }
            faces.Apply();
            for (int f = 0; f < 6; f++) Graphics.CopyTexture(faces, f, 0, cube, f, 0);
            Object.DestroyImmediate(faces);
        }

        // For each texel of the sky cube, face after face, the running sum of its share of the sky's light; null for an even sky,
        // where aiming at the bright parts would only cost a ray more.
        internal static float[] SkyChances(RenderTexture cube)
        {
            int n = cube.width;
            var flat = new RenderTexture(n, n, 0, cube.format, RenderTextureReadWrite.Linear);
            var read = new Texture2D(n, n, TextureFormat.RGBAFloat, false, true);
            var prev = RenderTexture.active;
            flat.Create();
            var cdf = new float[6 * n * n];
            double sum = 0, area = 0; float brightest = 0;
            for (int f = 0; f < 6; f++)
            {
                Graphics.CopyTexture(cube, f, 0, flat, 0, 0);
                RenderTexture.active = flat;
                read.ReadPixels(new Rect(0, 0, n, n), 0, 0);
                var lum = read.GetPixels().Select(c => 0.2126f * c.r + 0.7152f * c.g + 0.0722f * c.b).Select(v => v > 0 && !float.IsInfinity(v) ? v : 0).ToArray(); // in the order FaceDir numbers them
                for (int y = 0; y < n; y++)
                    for (int x = 0; x < n; x++)
                    {
                        float u = (x + 0.5f) / n * 2 - 1, v = (y + 0.5f) / n * 2 - 1, r2 = 1 + u * u + v * v, solid = 1 / (r2 * Mathf.Sqrt(r2));
                        // The brightest of the texels around: filtering spreads a small sun over its neighbors.
                        float light = 0;
                        for (int j = Mathf.Max(0, y - 1); j <= Mathf.Min(n - 1, y + 1); j++) for (int i = Mathf.Max(0, x - 1); i <= Mathf.Min(n - 1, x + 1); i++) light = Mathf.Max(light, lum[j * n + i]);
                        brightest = Mathf.Max(brightest, light);
                        area += solid; sum += light * solid;
                        cdf[(f * n + y) * n + x] = (float)sum;
                    }
            }
            RenderTexture.active = prev;
            flat.Release(); Object.DestroyImmediate(flat); Object.DestroyImmediate(read);
            if (!(sum > 0) || brightest < 20 * sum / area) return null;
            for (int i = 0; i < cdf.Length; i++) cdf[i] = (float)(cdf[i] / sum);
            cdf[cdf.Length - 1] = 1;
            return cdf;
        }

        public static Component[] LastOverlaps = new Component[0]; // objects of the last bake whose lightmap UVs overlap, worst first

        // Objects of a lightmap with more than 2% of their texels under two charts or more: light meant for one part shows on another.
        static void FindOverlaps(List<Receiver> receivers, int atlas, Material raster, RenderTexture target, Texture2D read, List<(Component owner, float share)> found)
        {
            var mine = receivers.Where(r => r.atlas == atlas && r.mesh.uv2.Length > 0).ToList(); // the others were told about already
            if (mine.Count == 0) return;
            Graphics.SetRenderTarget(target);
            GL.Clear(false, true, Color.clear);
            foreach (var r in mine)
            {
                raster.SetVector("_ST", r.st);
                raster.SetPass(2);
                for (int sub = 0; sub < r.mesh.subMeshCount; sub++) Graphics.DrawMeshNow(r.mesh, Matrix4x4.identity, sub);
            }
            RenderTexture.active = target;
            read.ReadPixels(new Rect(0, 0, read.width, read.height), 0, 0);
            var px = read.GetRawTextureData<float>();
            int A = read.width;
            foreach (var r in mine)
            {
                int covered = 0, twice = 0;
                foreach (int i in Own(r, A, A))
                {
                    if (px[i * 4] > 0.5f) covered++;
                    if (px[i * 4] > 1.5f) twice++;
                }
                if (twice > 4 && twice > covered * 0.02f) found.Add((r.owner, twice / (float)covered));
            }
        }

        // The texels of a lightmap that belong to this object, with those around it. Other objects may lie in its holes.
        static IEnumerable<int> Own(Receiver r, int A, int high)
        {
            int x0 = Mathf.RoundToInt((r.st.x * r.uvMin.x + r.st.z) * A) - Shape.Border, y0 = Mathf.RoundToInt((r.st.y * r.uvMin.y + r.st.w) * A) - Shape.Border;
            for (int row = Mathf.Max(0, -y0); row < r.shape.h && y0 + row < high; row++)
                foreach (var run in r.shape.runs[row])
                    for (int x = Mathf.Max(0, x0 + run.x); x < Mathf.Min(A, x0 + run.x + run.y); x++) yield return (y0 + row) * A + x;
        }

        const int QuotaBlock = 16, QuotaMost = 16, QuotaTop = 4096; // QUOTA_BLOCK in AnyBakeCore.hlsl
        const float QuotaNoise = 0.12f, QuotaDark = 0.01f, QuotaBudget = 0.25f, QuotaSpare = 65536;

        // Samples each block of texels needs for its noise to come down to QuotaNoise of its light, at most QuotaMost times the usual ones and QuotaTop, or the usual ones above that.
        // Light below QuotaDark is too dark for its noise to be seen. All blocks together get at most QuotaBudget of the samples the lightmap already
        // took, and half of what is spare (in blocks: QuotaSpare for a bake, and what the lightmaps before left): beyond that, all settle for more noise.
        // Bounced light changes slowly, so what a texel differs from the middle of its two neighbors is noise.
        // The reserve a bake starts with. A fixed one made for many lightmaps let a single one take twice its samples again; and 1024 samples need less help than 256.
        internal static double Spare(int[] sizes, int samples) { return Math.Min(QuotaSpare, 0.25 * sizes.Sum(n => (double)n * n) / (QuotaBlock * QuotaBlock)) * Math.Min(1, 256.0 / samples); }
        internal static uint[] Quota(Vector4[] sums, int size, int samples, ref double spare, out int most)
        {
            int wide = (size + QuotaBlock - 1) / QuotaBlock;
            var quota = new uint[wide * wide];
            var noise = new double[wide * wide]; // 0: nothing there
            System.Threading.Tasks.Parallel.For(0, quota.Length, b =>
            {
                // The whole block, and each big enough surface on its own: next to a bright one, the noise of a dark one would not show.
                var parts = new List<double[]>(); // noise, light, texels
                var above = new double[QuotaBlock][];
                for (int y = b / wide * QuotaBlock; y < Math.Min(size, (b / wide + 1) * QuotaBlock); y++)
                {
                    double[] part = null;
                    for (int x = b % wide * QuotaBlock; x < Math.Min(size, (b % wide + 1) * QuotaBlock); x++)
                    {
                        Vector4 l = x > 0 ? sums[y * size + x - 1] : default(Vector4), c = sums[y * size + x], r = x < size - 1 ? sums[y * size + x + 1] : default(Vector4);
                        if (l.w == 0 || c.w == 0 || r.w == 0) part = null;
                        else
                        {
                            if (part == null && (part = above[x % QuotaBlock]) == null) parts.Add(part = new double[3]);
                            part[0] += Math.Abs(2 * (c.x + c.y + c.z) - (l.x + l.y + l.z) - (r.x + r.y + r.z)); part[1] += c.x + c.y + c.z + 3 * QuotaDark * c.w; part[2]++;
                        }
                        above[x % QuotaBlock] = part;
                    }
                }
                parts.Add(new[] { parts.Sum(p => p[0]), parts.Sum(p => p[1]), parts.Sum(p => p[2]) });
                // Of a few texels, the noise is anyone's guess: counted alone, small things took half the time of a bake.
                foreach (var part in parts) if (part[2] >= QuotaBlock * QuotaBlock / 4 || part[2] > 0 && part == parts[parts.Count - 1]) noise[b] = Math.Max(noise[b], part[0] / part[1] / 1.95); // 1.95: the mean of |2c - l - r| for a noise of 1
            });
            Func<double, double, double> times = (n, goal) => Math.Min(Math.Max(1, Math.Min(QuotaMost, QuotaTop / samples)), Math.Max(1, n * n / (goal * goal)));
            double aim = QuotaNoise, share = QuotaBudget * noise.Count(n => n > 0), extra;
            while ((extra = noise.Sum(n => times(n, aim) - 1)) > share + spare / 2) aim *= 1.05;
            spare += share - extra;
            for (int b = 0; b < quota.Length; b++) quota[b] = (uint)(samples * times(noise[b], aim)) / 4 * 4;
            most = (int)quota.Max();
            return quota;
        }

        internal static RenderTexture NewRT(int size, int slices = 0)
        {
            var rt = new RenderTexture(size, size, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear)
            { enableRandomWrite = true, filterMode = FilterMode.Point };
            if (slices > 0) { rt.dimension = TextureDimension.Tex2DArray; rt.volumeDepth = slices; }
            if (!rt.Create()) { Object.DestroyImmediate(rt); throw new InvalidOperationException("Not enough video memory for " + size + "px lightmaps: use a smaller Lightmap Size."); }
            return rt;
        }

        // Places for light probes along everything that is baked: the corners of the cells of a grid that surfaces pass through, but those
        // inside geometry. spacing (meters) grows until there are at most max. around: only along these objects and their children, null for all.
        public static Vector3[] ProbePlaces(ref float spacing, int max, GameObject[] around = null)
        {
            Func<Component, bool> chosen = c => GameObjectUtility.AreStaticEditorFlagsSet(c.gameObject, StaticEditorFlags.ContributeGI) && (around == null || around.Any(o => c.transform.IsChildOf(o.transform)));
            var tris = new List<Vector3>();
            foreach (var mr in Shapes())
            {
                if (!mr.enabled || !MeshOf(mr) || !chosen(mr)) continue;
                var mesh = PosedMesh(mr);
                var v = mesh.vertices; var l2w = mr.localToWorldMatrix;
                foreach (int i in Triangles(mesh, -1)) tris.Add(l2w.MultiplyPoint3x4(v[i]));
                if (mr is SkinnedMeshRenderer) Object.DestroyImmediate(mesh);
            }
            foreach (var t in All<Terrain>())
            {
                if (!t.enabled || !t.terrainData || !chosen(t)) continue;
                Texture2D albedo; var mesh = TerrainMesh(t, out albedo);
                var v = mesh.vertices; foreach (int i in mesh.triangles) tris.Add(v[i]);
                Object.DestroyImmediate(mesh); Object.DestroyImmediate(albedo);
            }
            if (tris.Count == 0) throw new InvalidOperationException("Nothing to place light probes around: mark the scenery Contribute GI.");
            Vector3 lo = tris[0], hi = tris[0];
            foreach (var p in tris) { lo = Vector3.Min(lo, p); hi = Vector3.Max(hi, p); }
            for (;; spacing *= 1.25f)
            {
                var cells = new HashSet<Vector3Int>();
                // Half a cell under the lowest and past the outermost surface, so that floors get probes above them.
                Vector3 origin = lo - Vector3.one * spacing * 0.5f;
                bool many = false;
                for (int t = 0; t < tris.Count && !many; t += 3)
                {
                    // Points on the triangle closer than half a cell find every cell it passes through, but corners it only clips.
                    Vector3 a = tris[t], e = tris[t + 1] - a, f = tris[t + 2] - a;
                    int n = Mathf.Max(1, Mathf.CeilToInt(Mathf.Max(e.magnitude, f.magnitude, (e - f).magnitude) / (spacing * 0.5f)));
                    for (int i = 0; i <= n && !many; i++)
                    {
                        for (int j = 0; j <= n - i; j++) cells.Add(Vector3Int.FloorToInt((a + e * ((float)i / n) + f * ((float)j / n) - origin) / spacing));
                        many = cells.Count > max * 2;
                    }
                }
                if (many) continue;
                var corners = new HashSet<Vector3Int>();
                foreach (var c in cells) for (int k = 0; k < 8; k++) corners.Add(c + new Vector3Int(k & 1, k >> 1 & 1, k >> 2));
                float step = spacing;
                var places = corners.Select(c => origin + (Vector3)c * step).ToArray();
                // Of its rays, a probe inside geometry sees back faces. One under the floor, or outside a closed level, does too.
                SphericalHarmonicsL2[] direct; float[] validity;
                BakeProbesAt(new BakeSettings { bounces = 0, probeDirections = 32, probeSamples = 2, atlasSize = 1024 }, places, out direct, out validity);
                places = places.Where((p, i) => validity[i] <= 0.25f).ToArray();
                if (places.Length <= max) return places;
            }
        }

        // Unity has no API to create the set of light probes a scene uses; only its own bake does. When the scene has probe
        // groups but no such set yet, run that bake once at its cheapest settings (only to place the probes), then fill it.
        // A set whose probes no longer match the probe groups (probes moved, added or removed since) is placed again, without that bake if possible.
        static void EnsureProbeSet()
        {
            var set = LightmapSettings.lightProbes;
            var groups = All<LightProbeGroup>().Where(g => g.isActiveAndEnabled).ToArray();
            if (groups.Length == 0) return;
            // After Unity's own bake in this editor session, writing into the probe set it left crashes the editor (measured
            // on 2022.3, even frames later; not after a restart): place the set again, as below, which starts from no lighting data.
            if (set && set.count > 0 && SessionState.GetBool(UnityBakedKey, false)) Debug.Log("AnyBake: Unity baked this scene's lighting in this session: placing the light probes again.");
            else if (set && set.count > 0)
            {
                var wanted = groups.SelectMany(g => g.probePositions.Select(q => g.transform.TransformPoint(q))).GroupBy(q => Vector3Int.RoundToInt(q * 1000)).Select(q => q.First()).ToArray(); // groups side by side share probes, which count once
                if (!ProbesMoved(set.positions, wanted)) return;
                Debug.Log("AnyBake: light probes were moved since they were placed: placing them again.");
                string scenePath = EditorSceneManager.GetActiveScene().path;
                string unityDir = scenePath.Substring(0, scenePath.Length - ".unity".Length);
                KeepUnityBake(unityDir);
                if (ProbePlacer.Place(set, wanted, unityDir + "/LightingData.asset")) { ShowLastBake(); return; }
            }
#if UNITY_2022_3_OR_NEWER
            CheapUnityBake(SupportedRenderingFeatures.active.overridesLightProbeSystem); // with Adaptive Probe Volumes on, Unity places those, in scenes without one too
#elif UNITY_2020_1_OR_NEWER
            CheapUnityBake(false);
#else
            Debug.LogWarning("AnyBake: light probes skipped. Generate lighting once with Unity so the scene has a probe set, then bake again.");
#endif
        }

        // Whether the placed probes no longer match the groups' probes. Unity stores them slightly off (up to 1.7 cm at 3 km
        // from the origin, measured): matched within 1 cm + 1e-5 of the largest coordinate, through a grid of that size.
        internal static bool ProbesMoved(Vector3[] placed, Vector3[] wanted)
        {
            if (placed.Length != wanted.Length) return true;
            float far = 0;
            foreach (var q in placed) far = Mathf.Max(far, Mathf.Max(Mathf.Abs(q.x), Mathf.Max(Mathf.Abs(q.y), Mathf.Abs(q.z))));
            float tol = 0.02f + 1e-5f * far; // Unity shifts probes that are not on a grid by up to 1 cm along each axis
            Func<Vector3, Vector3Int> cell = q => Vector3Int.FloorToInt(q / tol);
            var grid = new Dictionary<Vector3Int, List<Vector3>>();
            foreach (var q in placed)
            {
                List<Vector3> list;
                if (!grid.TryGetValue(cell(q), out list)) grid[cell(q)] = list = new List<Vector3>();
                list.Add(q);
            }
            foreach (var w in wanted)
            {
                var c = cell(w);
                bool found = false;
                for (int x = -1; x <= 1 && !found; x++)
                    for (int y = -1; y <= 1 && !found; y++)
                        for (int z = -1; z <= 1 && !found; z++)
                        {
                            List<Vector3> list;
                            if (grid.TryGetValue(c + new Vector3Int(x, y, z), out list)) found = list.Exists(q => (q - w).sqrMagnitude <= tol * tol);
                        }
                if (!found) return true;
            }
            return false;
        }

        internal const string UnityBakedKey = "AnyBake.UnityBaked";
        static bool ownBake;

        [InitializeOnLoadMethod]
        static void WatchUnityBakes()
        {
            Lightmapping.bakeCompleted += () => { if (!ownBake) SessionState.SetBool(UnityBakedKey, true); };
        }

        const string RunningFile = "Library/AnyBakeRunning.txt";
        // Where the last bake was when the editor closed or crashed in the middle of it, null when it ended.
        internal static string Unfinished { get { return File.Exists(RunningFile) ? File.ReadAllText(RunningFile) : null; } }
        internal static bool CancelNow; // the self-test's Cancel button
        internal static float WentBack; // the most the progress bar went back, for the self-test

        const string KeptFiles = "Temp/AnyBakeUnityBake";
        static string keptBake; // the folder of the Unity bake kept in KeptFiles

        // Unity's lighting of a scene AnyBake never baked would be lost if its first bake is canceled.
        static void KeepUnityBake(string dir)
        {
            if (keptBake != null || Stores().Any(x => x.lightmaps.Length > 0) || !AssetDatabase.GetAssetPath(Lightmapping.lightingDataAsset).StartsWith(dir + "/")) return;
            if (Directory.Exists(KeptFiles)) Directory.Delete(KeptFiles, true);
            Directory.CreateDirectory(KeptFiles);
            foreach (var f in Directory.GetFiles(dir)) File.Copy(f, KeptFiles + "/" + Path.GetFileName(f));
            keptBake = dir;
        }

        static void RestoreUnityBake()
        {
            if (keptBake == null) return;
            string dir = keptBake, data = dir + "/LightingData.asset";
            keptBake = null;
            AssetDatabase.DeleteAsset(data);
            Directory.CreateDirectory(dir);
            foreach (var f in Directory.GetFiles(dir)) if (!File.Exists(KeptFiles + "/" + Path.GetFileName(f))) File.Delete(f); // the placeholder's
            foreach (var f in Directory.GetFiles(KeptFiles)) File.Copy(f, dir + "/" + Path.GetFileName(f), true);
            AssetDatabase.Refresh();
            Lightmapping.lightingDataAsset = AssetDatabase.LoadAssetAtPath<LightingDataAsset>(data);
            SessionState.SetBool(UnityBakedKey, true); // its probe set must not be written into, see EnsureProbeSet
        }

        // Unity's own bake at the cheapest settings it accepts, only for what it places: light probes, Adaptive Probe Volumes.
        // geometry: whether the objects matter to it, as they do to probe volumes. Light probes go where their groups say, and a big scene takes Unity long.
        internal static void CheapUnityBake(bool geometry)
        {
            // Unity's bake is about to replace this file anyway; when it overwrites an old one in place, writing probes afterwards crashes the editor.
            string scenePath = EditorSceneManager.GetActiveScene().path;
            string unityDir = scenePath.Substring(0, scenePath.Length - ".unity".Length);
            KeepUnityBake(unityDir);
            AssetDatabase.DeleteAsset(unityDir + "/LightingData.asset");
            LightingSettings old;
            Lightmapping.TryGetLightingSettings(out old);
            // Unity only places probes when baked GI is on, so keep it on at the cheapest settings it accepts.
            // It writes and imports its lightmaps one by one: at 32px, a scene of 12000 objects had 111 of them and took a minute.
            var off = new LightingSettings { bakedGI = true, realtimeGI = false, lightmapResolution = 0.01f, lightmapMaxSize = 1024, directSampleCount = 1,
                indirectSampleCount = 1, environmentSampleCount = 1, lightProbeSampleCountMultiplier = 1, maxBounces = 0, ao = false,
                filteringMode = LightingSettings.FilterMode.None, directionalityMode = LightmapsMode.NonDirectional,
                mixedBakeMode = old ? old.mixedBakeMode : Lightmapping.lightingSettingsDefaults.mixedBakeMode, // probe volumes read it
                lightmapper = LightingSettings.Lightmapper.ProgressiveGPU }; // with the CPU one, Unity turns the Baking Set's Sky Occlusion off
            var reflection = BakedReflectionProbes(); // rendered later, with AnyBake's light
            var hidden = geometry ? new Renderer[0] : All<Renderer>().Where(x => x.enabled && GameObjectUtility.AreStaticEditorFlagsSet(x.gameObject, StaticEditorFlags.ContributeGI)).ToArray();
            var terrains = geometry ? new Terrain[0] : All<Terrain>().Where(x => x.enabled).ToArray();
            // Unity notes down what differs from the prefabs while it bakes. Left there, a later change of a prefab would not reach its instances.
            var clean = reflection.Cast<Component>().Concat(hidden).Concat(terrains).Where(x => PrefabUtility.IsPartOfPrefabInstance(x) && !new SerializedObject(x).FindProperty("m_Enabled").prefabOverride).ToArray();
            foreach (var probe in reflection) probe.enabled = false;
            foreach (var x in hidden) x.enabled = false;
            foreach (var x in terrains) x.enabled = false;
            try { ownBake = true; Lightmapping.lightingSettings = off; LightVolumesBaker.KeepThrough(() => Lightmapping.Bake()); SessionState.SetBool(UnityBakedKey, false); }
            finally
            {
                ownBake = false; Lightmapping.lightingSettings = old; Object.DestroyImmediate(off);
                foreach (var probe in reflection) if (probe) probe.enabled = true;
                foreach (var x in hidden) if (x) x.enabled = true;
                foreach (var x in terrains) if (x) x.enabled = true;
                foreach (var x in clean) if (x) PrefabUtility.RevertPropertyOverride(new SerializedObject(x).FindProperty("m_Enabled"), InteractionMode.AutomatedAction);
                ShowLastBake();
            }
        }

        // Unity bound the placeholder lightmaps of its own lighting data: put the last bake back, in case this one is canceled.
        static void ShowLastBake()
        {
            var stores = Stores();
            if (stores.Length == 0) return;
            foreach (var r in Shapes()) r.lightmapIndex = -1;
            foreach (var t in All<Terrain>()) t.lightmapIndex = -1;
            LightmapSettings.lightmaps = new LightmapData[0];
            foreach (var store in stores) store.Apply();
        }

        // UV0 bounds of each META material's triangles (uvs2: UV0 of the three corners, material index in the 4th's z).
        static Dictionary<int, Rect> MetaRanges(List<int> metaMats, Vector4[] uvs2, List<Vector4> matData)
        {
            var wanted = new HashSet<int>(metaMats);
            var range = new Dictionary<int, Rect>();
            for (int i = 0; i < uvs2.Length / 2; i++)
            {
                Vector4 a = uvs2[i * 2], b = uvs2[i * 2 + 1];
                int mi = (int)b.z;
                if (!wanted.Contains(mi)) continue;
                float x0 = Mathf.Min(a.x, Mathf.Min(a.z, b.x)), x1 = Mathf.Max(a.x, Mathf.Max(a.z, b.x));
                float y0 = Mathf.Min(a.y, Mathf.Min(a.w, b.y)), y1 = Mathf.Max(a.y, Mathf.Max(a.w, b.y));
                Rect r;
                range[mi] = range.TryGetValue(mi, out r) ? Rect.MinMaxRect(Mathf.Min(r.xMin, x0), Mathf.Min(r.yMin, y0), Mathf.Max(r.xMax, x1), Mathf.Max(r.yMax, y1)) : Rect.MinMaxRect(x0, y0, x1, y1);
            }
            return range;
        }

        // Whether the material's META render repeats every 1 in UV0: the period from 0 to 1 and the one from 1 to 2 (both axes)
        // look the same. Not with a non-integer tiling inside the shader (a Shader Graph tiling node, say).
        internal static bool MetaRepeats(Material m, int size)
        {
            var arr = new RenderTexture(size, size, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { dimension = TextureDimension.Tex2DArray, volumeDepth = 2 };
            var flat = new RenderTexture(size, size, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            var read = new Texture2D(size, size, TextureFormat.RGBA32, false);
            var prev = RenderTexture.active;
            try
            {
                arr.Create(); flat.Create();
                RenderMeta(m, MetaPass(m), arr, 0);
                RenderMeta(m, MetaPass(m), arr, 1, new Rect(1, 1, 1, 1));
                var px = new Color32[2][];
                for (int k = 0; k < 2; k++)
                {
                    Graphics.CopyTexture(arr, k, 0, flat, 0, 0);
                    RenderTexture.active = flat;
                    read.ReadPixels(new Rect(0, 0, size, size), 0, 0);
                    px[k] = read.GetPixels32();
                }
                long diff = 0;
                for (int i = 0; i < px[0].Length; i++)
                    diff += Math.Abs(px[0][i].r - px[1][i].r) + Math.Abs(px[0][i].g - px[1][i].g) + Math.Abs(px[0][i].b - px[1][i].b) + Math.Abs(px[0][i].a - px[1][i].a);
                return diff < px[0].Length * 4L; // under 1/255 per channel on average: rounding, not a shifted pattern
            }
            finally
            {
                RenderTexture.active = prev;
                arr.Release(); flat.Release();
                Object.DestroyImmediate(arr); Object.DestroyImmediate(flat); Object.DestroyImmediate(read);
            }
        }

        // How the material's META color follows the mesh's vertex colors: 0 not at all (or in a way of its own), 1 times the vertex color,
        // 2.2 times its gamma to linear conversion. Seen by rendering the pass with white, then with half gray vertices.
        internal static float VertexColorPower(Material m)
        {
            const int size = 16;
            var arr = new RenderTexture(size, size, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear) { dimension = TextureDimension.Tex2DArray, volumeDepth = 2 };
            var flat = new RenderTexture(size, size, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
            var read = new Texture2D(size, size, TextureFormat.RGBAFloat, false, true);
            var prev = RenderTexture.active;
            try
            {
                arr.Create(); flat.Create();
                var sum = new float[2];
                for (int k = 0; k < 2; k++)
                {
                    RenderMeta(m, MetaPass(m), arr, k, null, false, null, k == 0 ? 1 : 0.5f);
                    Graphics.CopyTexture(arr, k, 0, flat, 0, 0);
                    RenderTexture.active = flat;
                    read.ReadPixels(new Rect(0, 0, size, size), 0, 0);
                    sum[k] = read.GetPixels().Sum(c => c.r + c.g + c.b);
                }
                float half = sum[0] > 0 ? sum[1] / sum[0] : 1;
                return Mathf.Abs(half - 0.5f) < 0.02f ? 1 : Mathf.Abs(half - 0.214f) < 0.02f ? 2.2f : 0;
            }
            finally
            {
                RenderTexture.active = prev;
                arr.Release(); flat.Release();
                Object.DestroyImmediate(arr); Object.DestroyImmediate(flat); Object.DestroyImmediate(read);
            }
        }

        // HDRP's baked reflection and planar probes, through HDRP's own baking (what the probe's Bake button runs). Its class
        // is not public: reached by name, so this assembly needs no HDRP reference. Returns how many were baked.
        internal static int BakeHdrpProbes()
        {
            var probeType = Type.GetType("UnityEngine.Rendering.HighDefinition.HDProbe, Unity.RenderPipelines.HighDefinition.Runtime");
            var system = Type.GetType("UnityEditor.Rendering.HighDefinition.HDBakedReflectionSystem, Unity.RenderPipelines.HighDefinition.Editor");
            var bake = system != null ? system.GetMethod("BakeProbes", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static) : null;
            var mode = probeType != null ? probeType.GetProperty("mode") : null;
            if (bake == null || mode == null)
            {
                Debug.LogWarning("AnyBake: this HDRP version bakes its reflection probes differently; bake them from the probes' Bake button.");
                return 0;
            }
            var probes = Object.FindObjectsOfType(probeType).Cast<Behaviour>().Where(p => p.isActiveAndEnabled && mode.GetValue(p).ToString() == "Baked").ToArray();
            if (probes.Length == 0) return 0;
            var list = Array.CreateInstance(probeType, probes.Length);
            for (int i = 0; i < probes.Length; i++) list.SetValue(probes[i], i);
            bake.Invoke(null, new object[] { list });
            return probes.Length;
        }

        // Writes the places of these receivers into the lightmap files they lie in.
        static readonly string[] ShFiles = { "_L1x.png", "_L1y.png", "_L1z.png" }, RnmFiles = { "_RNM1.exr", "_RNM2.exr" };
        static void SaveSelected(string dir, List<Receiver> receivers, int[] sizes, int[] heights, Color[][] raw, byte[][] dirPng, byte[][] maskPng, byte[][] axisPng, Color[][] axisPx)
        {
            for (int atlas = 0; atlas < sizes.Length; atlas++)
            {
                if (raw[atlas] == null) continue;
                int A = sizes[atlas], high = heights[atlas];
                var mine = receivers.Where(r => r.atlas == atlas).ToList();
                Action<Color[], Color[]> merge = (from, into) => { foreach (var r in mine) foreach (int i in Own(r, A, high)) into[i] = from[i]; };
                // The other objects' light, from the file: imported on the side without compression, the only way to read an EXR in Unity 2021 and 2022.
                var pngs = new List<(string file, byte[] png)> { (dir + "/Lightmap-" + atlas + "_dir.png", dirPng[atlas]), (dir + "/Shadowmask-" + atlas + ".png", atlas < maskPng.Length ? maskPng[atlas] : null) };
                for (int k = 0; k < 3 && axisPng.Length > 0; k++) pngs.Add((dir + "/Lightmap-" + atlas + ShFiles[k], axisPng[atlas * 3 + k]));
                var exrs = new List<(string file, Color[] now)> { (dir + "/Lightmap-" + atlas + ".exr", raw[atlas]) };
                for (int k = 0; k < 2 && axisPx.Length > 0; k++) exrs.Add((dir + "/Lightmap-" + atlas + RnmFiles[k], axisPx[atlas * 2 + k]));
                foreach (var (path, light) in exrs)
                {
                    string side = dir + "/Merge.exr";
                    File.Copy(path, side, true);
                    var old = ImportTexture(side, imp => { imp.textureType = TextureImporterType.Default; imp.sRGBTexture = false; imp.isReadable = true; imp.mipmapEnabled = false; imp.textureCompression = TextureImporterCompression.Uncompressed; imp.npotScale = TextureImporterNPOTScale.None; });
                    var px = old.GetPixels();
                    AssetDatabase.DeleteAsset(side);
                    if (px.Length != A * high) throw new InvalidOperationException(path + " is not the size it was baked at: bake the whole scene.");
                    merge(light, px);
                    File.WriteAllBytes(path, ImageConversion.EncodeArrayToEXR(px, GraphicsFormat.R32G32B32A32_SFloat, (uint)A, (uint)high, 0, Texture2D.EXRFlags.CompressZIP));
                    ImportTexture(path, imp => { });
                }
                foreach (var (file, png) in pngs)
                {
                    if (png == null || !File.Exists(file)) continue;
                    Texture2D now = new Texture2D(2, 2, TextureFormat.RGBA32, false, true), was = new Texture2D(2, 2, TextureFormat.RGBA32, false, true);
                    now.LoadImage(png); was.LoadImage(File.ReadAllBytes(file));
                    if (was.width == A && was.height == high)
                    {
                        var into = was.GetPixels();
                        merge(now.GetPixels(), into);
                        was.SetPixels(into);
                        File.WriteAllBytes(file, was.EncodeToPNG());
                    }
                    Object.DestroyImmediate(now); Object.DestroyImmediate(was);
                    ImportTexture(file, imp => { });
                }
            }
        }

        // Memory of a texture with its mipmaps, in its compressed format.
        internal static double TextureBytes(Texture2D t)
        {
            if (!t) return 0;
            uint w = GraphicsFormatUtility.GetBlockWidth(t.graphicsFormat), h = GraphicsFormatUtility.GetBlockHeight(t.graphicsFormat);
            double bytes = 0;
            for (int m = 0; m < t.mipmapCount; m++) bytes += Math.Ceiling(Math.Max(1, t.width >> m) / (double)w) * Math.Ceiling(Math.Max(1, t.height >> m) / (double)h) * GraphicsFormatUtility.GetBlockSize(t.graphicsFormat);
            return bytes;
        }

        // Imports a texture just written, with the given import settings. A re-bake finds them already set: one import, not
        // two (the second, which compresses the texture again, took most of the save time).
        static Texture2D ImportTexture(string path, Action<TextureImporter> set)
        {
            // A new one takes the settings of the first of its kind, already in this bake: one import as well.
            string first = System.Text.RegularExpressions.Regex.Replace(path, "-[0-9]+(?=[^/]*$)", "-0") + ".meta";
            if (!File.Exists(path + ".meta") && File.Exists(first))
                File.WriteAllText(path + ".meta", new System.Text.RegularExpressions.Regex("guid: [0-9a-f]{32}").Replace(File.ReadAllText(first), "guid: " + Guid.NewGuid().ToString("N"), 1));
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            var imp = (TextureImporter)AssetImporter.GetAtPath(path);
            string before = EditorJsonUtility.ToJson(imp);
            imp.maxTextureSize = 8192; // Unity's default would halve 4096 px lightmaps
            imp.anisoLevel = 3; // as Unity's own lightmaps
            set(imp);
            if (EditorJsonUtility.ToJson(imp) != before) imp.SaveAndReimport();
            return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        }

        // Remove Ringing for the scene's light probes: only as strong as it takes for no surface to get less than no light. Unity's own rule
        // (RemoveRinging) flattens them much more: 22% from Cycles on average in our stress test, 11% this way.
        internal static SphericalHarmonicsL2 KeepPositive(SphericalHarmonicsL2 sh)
        {
            var soft = sh;
            for (int step = 0; step <= 20; step++)
            {
                float band1 = Mathf.Lerp(1, 0.5738f, step / 20f), band2 = Mathf.Pow(band1, 3.187f);
                for (int c = 0; c < 3; c++) for (int b = 1; b < 9; b++) soft[c, b] = sh[c, b] * (b < 4 ? band1 : band2);
                if (!Enumerable.Range(0, 3).Any(c => ArrivingLight.Any(d => Enumerable.Range(0, 9).Sum(b => soft[c, b] * d[b] / (b == 0 ? 1 : b < 4 ? 1.5f : 4)) < 0))) break;
            }
            return soft;
        }

        // The nine functions SphericalHarmonicsL2.Evaluate sums, seen as arriving light (band 1 x 3 / 2, band 2 x 4), in 100 directions.
        static readonly float[][] ArrivingLight = Enumerable.Range(0, 100).Select(i =>
        {
            float z = 1 - (2 * i + 1) / 100f, a = i * 2.39996323f, r = Mathf.Sqrt(1 - z * z), x = r * Mathf.Cos(a), y = r * Mathf.Sin(a);
            return new[] { 1, 1.5f * y, 1.5f * z, 1.5f * x, 4 * x * y, 4 * y * z, 4 * (3 * z * z - 1), 4 * x * z, 4 * (x * x - y * y) };
        }).ToArray();

        // A probe's light with Unity's Remove Ringing (measured on its bake, 2022.3 and 6000.0): the lights' part takes a fixed window,
        // then the whole a window that is only as strong as the probe needs, up to band 1 x 0.5738, band 2 x 0.1704.
        // shortcut: how strong is a rule of our own, until no direction gets under 12% of the average light. On 48 probes it lands
        // within 1.4% of Unity's on average, 7% at worst. Upgrade if Unity's own rule gets known.
        internal static SphericalHarmonicsL2 RemoveRinging(SphericalHarmonicsL2 lights, SphericalHarmonicsL2 bounced)
        {
            for (int c = 0; c < 3; c++)
                for (int b = 0; b < 9; b++) bounced[c, b] += lights[c, b] * (b == 0 ? 1 : b < 4 ? 0.922066f : 0.731864f);
            var soft = bounced;
            for (int step = 0; step <= 20; step++)
            {
                float band1 = Mathf.Lerp(1, 0.5738f, step / 20f), band2 = Mathf.Pow(band1, 3.187f);
                bool rings = false;
                for (int c = 0; c < 3; c++)
                {
                    for (int b = 1; b < 9; b++) soft[c, b] = bounced[c, b] * (b < 4 ? band1 : band2);
                    for (int d = 0; d < ArrivingLight.Length && !rings; d++)
                    {
                        float light = 0;
                        for (int b = 0; b < 9; b++) light += soft[c, b] * ArrivingLight[d][b];
                        rings = light < 0.12f * soft[c, 0];
                    }
                }
                if (!rings) break;
            }
            return soft;
        }

        // Folder the lightmaps of a scene go to.
        public static string OutputFolder(UnityEngine.SceneManagement.Scene scene)
        {
            return string.IsNullOrEmpty(scene.path) ? null : Path.GetDirectoryName(scene.path).Replace('\\', '/') + "/" + scene.name + "_AnyBake";
        }

        // Scenes other than those given that use files of a lightmap folder: baked together with its scene, or copied from it.
        internal static string[] OtherUsers(string dir, params UnityEngine.SceneManagement.Scene[] but)
        {
            var skip = new HashSet<string>(but.Select(x => x.path));
            var open = Stores().Where(x => x.lightmaps.Cast<Texture>().Concat(x.reflectionTextures).Concat(x.volumeTextures).Any(t => AssetDatabase.GetAssetPath(t).StartsWith(dir + "/"))).Select(x => x.gameObject.scene.path); // maybe not saved yet
            return AssetDatabase.FindAssets("t:Scene", new[] { "Assets" }).Select(AssetDatabase.GUIDToAssetPath)
                .Where(p => AssetDatabase.GetDependencies(p, false).Any(f => f.StartsWith(dir + "/"))).Concat(open).Distinct().Where(p => !skip.Contains(p)).ToArray();
        }

        // The storages of the open scenes' own bakes: not those of kept states and prefabs.
        internal static AnyBakeStorage[] Stores() { return All<AnyBakeStorage>().Where(x => x.kind == AnyBakeStorage.Kind.Scene).ToArray(); }

        // The storage that holds the settings a scene was last baked with, or was switched from Bakery with. Also while a state is on show.
        internal static AnyBakeStorage SettingsStore(UnityEngine.SceneManagement.Scene scene)
        {
            return scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<AnyBakeStorage>(true)).FirstOrDefault(x => x.kind == AnyBakeStorage.Kind.Scene && !string.IsNullOrEmpty(x.settings));
        }

        // Those settings; without any, those of another open scene, or the defaults.
        internal static BakeSettings SettingsOf(UnityEngine.SceneManagement.Scene scene)
        {
            var settings = new BakeSettings();
            var own = SettingsStore(scene);
            var store = own ? own : Stores().FirstOrDefault(x => !string.IsNullOrEmpty(x.settings));
            if (store) JsonUtility.FromJsonOverwrite(store.settings, settings);
            if (!own) settings.bakeryScene = false; // the other scene's sky, not this one's
            return settings;
        }

        // Raised after a bake, also of probes or reflections alone, when everything is saved and bound.
        public static event Action Baked;

        // Bakes scenes one after the other, each with the settings it was last baked with, and saves them:
        //   Unity -batchmode -projectPath <project> -executeMethod AnyBake.Baker.BakeScenes [-scenes "Assets/A.unity;Assets/B.unity"]
        // Without -scenes: the scenes of the Build Settings that were baked with AnyBake before. The editor's exit code is 1 if one failed.
        // It needs a graphics card: do not pass -nographics.
        public static void BakeScenes()
        {
            var args = Environment.GetCommandLineArgs();
            int at = Array.IndexOf(args, "-scenes");
            var asked = at >= 0 && at + 1 < args.Length ? args[at + 1].Split(';').Select(p => p.Trim()).Where(p => p.Length > 0).ToArray() : null;
            bool ok = BakeScenes(asked);
            if (Application.isBatchMode) EditorApplication.Exit(ok ? 0 : 1);
        }

        // paths: null for the scenes of the Build Settings baked before. False when one failed (the others are baked all the same).
        public static bool BakeScenes(string[] paths)
        {
            bool ok = true;
            int done = 0;
            foreach (string path in paths ?? EditorBuildSettings.scenes.Where(x => x.enabled).Select(x => x.path).ToArray())
            {
                try
                {
                    if (!File.Exists(path)) throw new InvalidOperationException("there is no such scene");
                    var scene = EditorSceneManager.OpenScene(path);
                    AnyBakeStorage.Show("", scene);
                    if (paths == null && Stores().Length == 0) continue;
                    var settings = SettingsOf(scene);
                    if (BakeryImport.Needed(settings)) throw new InvalidOperationException("it is set up for Bakery: press Switch from Bakery in the AnyBake window first");
                    Bake(settings, false);
                    if (!EditorSceneManager.SaveOpenScenes()) throw new InvalidOperationException("the scene could not be saved");
                    done++;
                    Debug.Log("AnyBake: baked " + path + ": " + LastSummary);
                }
                catch (Exception e) { ok = false; Debug.LogError("AnyBake: " + path + " was not baked: " + e.Message); }
            }
            Debug.Log("AnyBake: " + done + " scene(s) baked" + (ok ? "" : ", with errors"));
            return ok;
        }

        // Keeps the active scene's last bake as a lighting state (see AnyBakeStorage.Show), in a folder of its own.
        public static void KeepState(string name)
        {
            CheckNotPlaying();
            var scene = EditorSceneManager.GetActiveScene();
            name = (name ?? "").Trim();
            if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) throw new InvalidOperationException("Give the state a name that can be a folder name.");
            AnyBakeStorage.Show("", scene);
            CheckBaked(scene);
            var own = Stores().First(x => x.gameObject.scene == scene);
            RemoveState(name);
            string from = OutputFolder(scene), dir = from + "_" + name;
            SaveProbes(own, from);
            if (!AssetDatabase.CopyAsset(from, dir)) throw new InvalidOperationException("Could not copy the lightmaps to " + dir + ".");
            var go = new GameObject("AnyBake State " + name);
            go.SetActive(false);
            UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(go, scene);
            var state = go.AddComponent<AnyBakeStorage>();
            EditorUtility.CopySerialized(own, state);
            state.kind = AnyBakeStorage.Kind.State; state.stateName = name;
            state.lightmaps = Copies(own.lightmaps, from, dir); state.directions = Copies(own.directions, from, dir); state.harmonics = Copies(own.harmonics, from, dir); state.shadowMasks = Copies(own.shadowMasks, from, dir);
            state.reflectionTextures = Copies(own.reflectionTextures, from, dir); state.volumeTextures = Copies(own.volumeTextures, from, dir);
            state.probes = Copies(new[] { own.probes }, from, dir)[0];
            EditorSceneManager.MarkSceneDirty(scene);
        }

        // Shows a state of the active scene in the editor.
        internal static void ShowState(string name)
        {
            // Writing into a probe set Unity's own bake left crashes the editor (see EnsureProbeSet).
            if (SessionState.GetBool(UnityBakedKey, false)) throw new InvalidOperationException("Unity baked lighting in this session. Bake with AnyBake once, or restart the editor, before switching states.");
            AnyBakeStorage.Show(name, EditorSceneManager.GetActiveScene());
        }

        // Removes a state from the active scene. Its folder goes to the system trash.
        public static void RemoveState(string name)
        {
            CheckNotPlaying();
            var scene = EditorSceneManager.GetActiveScene();
            foreach (var s in States(scene).Where(x => x.stateName == name))
            {
                if (s.gameObject.activeSelf) AnyBakeStorage.Show("", scene);
                Object.DestroyImmediate(s.gameObject);
                EditorSceneManager.MarkSceneDirty(scene);
            }
            string dir = OutputFolder(scene) + "_" + name;
            if (AssetDatabase.IsValidFolder(dir) && OtherUsers(dir, scene).Length == 0) AssetDatabase.MoveAssetToTrash(dir);
        }

        internal static AnyBakeStorage[] States(UnityEngine.SceneManagement.Scene scene)
        {
            if (!scene.isLoaded) return new AnyBakeStorage[0]; // in the Hierarchy, but unloaded
            return scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<AnyBakeStorage>(true)).Where(x => x.kind == AnyBakeStorage.Kind.State).OrderBy(x => x.stateName).ToArray();
        }

        // The copies, in folder dir, of assets that lie in folder from; others as they are.
        static T[] Copies<T>(T[] assets, string from, string dir) where T : Object
        {
            return assets.Select(a =>
            {
                string p = a ? AssetDatabase.GetAssetPath(a) : "";
                return p.StartsWith(from + "/") ? AssetDatabase.LoadAssetAtPath<T>(dir + p.Substring(from.Length)) : a;
            }).ToArray();
        }

        // The light probes as they are now, next to the lightmaps, so that states can be switched.
        static void SaveProbes(AnyBakeStorage store, string dir)
        {
            var set = LightmapSettings.lightProbes;
            if (!set || set.count == 0) { store.probes = null; return; }
            string path = dir + "/Probes.asset";
            var asset = AssetDatabase.LoadAssetAtPath<AnyBakeProbes>(path);
            if (!asset) { asset = ScriptableObject.CreateInstance<AnyBakeProbes>(); AssetDatabase.CreateAsset(asset, path); }
            asset.Set(set.bakedProbes);
            EditorUtility.SetDirty(asset);
            AssetDatabase.SaveAssetIfDirty(asset);
            store.probes = asset;
        }

        // Saves the baked lighting of a prefab placed in a baked scene into the prefab, so that copies made while the game runs are lit.
        // The lightmaps it uses are copied next to the prefab: a later bake of the scene does not touch them.
        public static void SaveToPrefab(GameObject instance)
        {
            CheckNotPlaying();
            var root = PrefabUtility.GetOutermostPrefabInstanceRoot(instance);
            if (!root) throw new InvalidOperationException("Select a prefab placed in the scene.");
            AnyBakeStorage.Show("", root.scene);
            var own = Stores().FirstOrDefault(x => x.gameObject.scene == root.scene);
            var mine = own ? Enumerable.Range(0, own.renderers.Length).Where(i => own.renderers[i] && own.renderers[i].transform.IsChildOf(root.transform)).ToArray() : new int[0];
            if (mine.Length == 0) throw new InvalidOperationException("Nothing in '" + root.name + "' has a lightmap: bake the scene first, with its objects marked Contribute GI.");
            string prefab = PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(root);
            if (AssetImporter.GetAtPath(prefab) is ModelImporter) throw new InvalidOperationException("'" + root.name + "' is a model: make a prefab of it first.");
            string dir = Path.GetDirectoryName(prefab).Replace('\\', '/') + "/" + Path.GetFileNameWithoutExtension(prefab) + "_AnyBake";
            if (AssetDatabase.IsValidFolder(dir)) AssetDatabase.DeleteAsset(dir);
            AssetDatabase.CreateFolder(Path.GetDirectoryName(dir).Replace('\\', '/'), Path.GetFileName(dir));
            var used = mine.Select(i => own.indices[i]).Distinct().ToArray();
            Func<Texture2D[], Texture2D[]> copy = maps => maps.Length == 0 ? maps : used.SelectMany(i => maps.Skip(i * (maps.Length / own.lightmaps.Length)).Take(maps.Length / own.lightmaps.Length)).Select(map =>
            {
                string p = AssetDatabase.GetAssetPath(map), to = dir + "/" + Path.GetFileName(p);
                AssetDatabase.CopyAsset(p, to);
                return AssetDatabase.LoadAssetAtPath<Texture2D>(to);
            }).ToArray();
            var store = root.GetComponent<AnyBakeStorage>();
            bool added = !store;
            if (added) store = root.AddComponent<AnyBakeStorage>();
            store.enabled = false; // here, the scene's own storage lights it
            store.kind = AnyBakeStorage.Kind.Prefab;
            store.lightmaps = copy(own.lightmaps); store.directions = copy(own.directions); store.harmonics = copy(own.harmonics); store.shadowMasks = copy(own.shadowMasks);
            store.renderers = mine.Select(i => own.renderers[i]).ToArray();
            store.indices = mine.Select(i => Array.IndexOf(used, own.indices[i])).ToArray();
            store.scaleOffsets = mine.Select(i => own.scaleOffsets[i]).ToArray();
            var lit = Enumerable.Range(0, own.lights.Length).Where(i => own.lights[i] && own.lights[i].transform.IsChildOf(root.transform)).ToArray();
            store.lights = lit.Select(i => own.lights[i]).ToArray(); store.lightOutputs = lit.Select(i => own.lightOutputs[i]).ToArray();
            if (added) PrefabUtility.ApplyAddedComponent(store, prefab, InteractionMode.AutomatedAction);
            else
            {
                PrefabUtility.RecordPrefabInstancePropertyModifications(store); // or there is nothing to apply
                PrefabUtility.ApplyObjectOverride(store, prefab, InteractionMode.AutomatedAction);
            }
            // On in the prefab, off in this scene.
            var asset = AssetDatabase.LoadAssetAtPath<GameObject>(prefab);
            asset.GetComponent<AnyBakeStorage>().enabled = true;
            PrefabUtility.SavePrefabAsset(asset);
            store.enabled = false;
            PrefabUtility.RecordPrefabInstancePropertyModifications(store);
            own.Apply();
            EditorSceneManager.MarkSceneDirty(root.scene);
        }

        internal static UnityEngine.SceneManagement.Scene[] OpenScenes()
        {
            return Enumerable.Range(0, EditorSceneManager.sceneCount).Select(i => EditorSceneManager.GetSceneAt(i)).ToArray();
        }

        static void CheckNotPlaying()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Leave Play mode first: what it changes in the scene is lost.");
        }

        static void Unbake(Light l)
        {
            l.bakingOutput = new LightBakingOutput { isBaked = false, lightmapBakeType = l.lightmapBakeType, mixedLightingMode = MixedLightingMode.IndirectOnly, occlusionMaskChannel = -1, probeOcclusionLightIndex = -1 };
        }

        // Removes AnyBake's lightmaps from the active scene: the bindings, the storage object and the lightmap folder (to the
        // system trash, so it can be restored; kept while other scenes use it). Light probes keep their last values.
        public static void Clear()
        {
            CheckNotPlaying();
            var scene = EditorSceneManager.GetActiveScene();
            AnyBakeStorage.Show("", scene);
            var own = SettingsStore(scene); string switched = own && SettingsOf(scene).bakeryScene ? own.settings : null;
            foreach (var store in Stores().Where(x => x.gameObject.scene == scene))
            {
                foreach (var r in store.renderers) if (r) { r.lightmapIndex = -1; r.lightmapScaleOffset = new Vector4(1, 1, 0, 0); }
                foreach (var t in store.terrains) if (t) { t.lightmapIndex = -1; t.lightmapScaleOffset = new Vector4(1, 1, 0, 0); }
                foreach (var p in store.reflectionProbes) if (p) p.bakedTexture = null;
                foreach (var l in store.lights) if (l) Unbake(l); // also those on inactive objects, which the search below misses
                Object.DestroyImmediate(store.gameObject);
            }
            LightmapSettings.lightmaps = new LightmapData[0];
            foreach (var store in Stores()) store.Apply(); // the other open scenes keep theirs
            foreach (var v in All<AnyBakeVolume>().Where(x => x.gameObject.scene == scene))
            {
                bool on = v.enabled;
                v.enabled = false; // lets go of what it lights
                v.bakedTexture0 = v.bakedTexture1 = v.bakedTexture2 = null;
                v.enabled = on;
                PrefabUtility.RecordPrefabInstancePropertyModifications(v);
            }
            foreach (var l in All<Light>()) if (l.gameObject.scene == scene && l.bakingOutput.isBaked) Unbake(l);
            string dir = OutputFolder(scene);
            if (dir != null && AssetDatabase.IsValidFolder(dir))
            {
                var others = OtherUsers(dir, scene);
                if (others.Length == 0) AssetDatabase.MoveAssetToTrash(dir);
                else Debug.LogWarning("AnyBake: " + dir + " is kept: other scenes use its lightmaps (" + string.Join(", ", others) + ").");
            }
            LastSummary = null; LastOverlaps = new Component[0];
            if (switched != null) BakeryImport.KeepSettings(scene, switched); // its sky and lights still come from Bakery's components
            EditorSceneManager.MarkSceneDirty(scene);
        }

        // Bakes the active scene. Returns the raw float lightmaps (caller destroys them).
        // Set while BakeProbesAt runs: light probes at these positions only, no lightmap traced or saved.
        static Vector3[] probeRequest;
        static SphericalHarmonicsL2[] probeResult, probeDirect;
        static float[] probeValidity;
        internal static bool probeNoSky; // with probeRequest: leave the sky out (APV Sky Occlusion adds it at runtime)
        // Set by BakeProbesAt: per probe, each Shadowmask light's visibility in its shadowmask channel (APV's probe occlusion layout).
        internal static Vector4[] LastProbeOcclusion;

        // Light probes at the given positions (Adaptive Probe Volumes ask for theirs this way): the scene is set up as for a
        // bake, then only the probes are traced. Returns the bounced and sky light; direct: the lights' own part, apart.
        // validity: share of first rays that hit the back of a surface (0 = in the open).
        internal static SphericalHarmonicsL2[] BakeProbesAt(BakeSettings s, Vector3[] positions, out SphericalHarmonicsL2[] direct, out float[] validity)
        {
            probeRequest = positions;
            try { Bake(s); return probeResult; }
            finally { direct = probeDirect; validity = probeValidity; probeRequest = null; probeResult = probeDirect = null; probeValidity = null; }
        }

        // Bakes the light probes and volumes again, and leaves the lightmaps as they are.
        public static void BakeLightProbes(BakeSettings s)
        {
            var own = JsonUtility.FromJson<BakeSettings>(JsonUtility.ToJson(s));
            own.lightProbes = true;
            lightmapsKept = true;
            try { Bake(own, false); }
            finally { lightmapsKept = false; }
        }
        static bool lightmapsKept; // while BakeLightProbes runs: no lightmap traced or saved, and the lights as the last bake left them

        // Bakes only these objects (and their children) again, in the place they have in the lightmaps; the whole scene still shades and
        // lights them. The rest of the lightmaps, light probes and reflections stay as they are.
        public static void BakeSelected(BakeSettings s, GameObject[] objects)
        {
            var scene = EditorSceneManager.GetActiveScene();
            foreach (var sc in OpenScenes()) AnyBakeStorage.Show("", sc);
            CheckBaked(scene);
            var home = BakedWith(scene);
            if (home.Length == 0)
                throw new InvalidOperationException("This scene's lightmaps are not in its own folder (it was baked with another scene active, or renamed): make that scene the active one, or bake the whole scene.");
            // Scenes baked apart have lightmaps of their own, with the same numbers.
            var known = new HashSet<Component>(home.SelectMany(x => x.renderers.Cast<Component>().Concat(x.terrains)).Where(x => x));
            var wanted = objects.Where(o => o).SelectMany(o => o.GetComponentsInChildren<Renderer>().Where(r => r is MeshRenderer || r is SkinnedMeshRenderer).Cast<Component>().Concat(o.GetComponentsInChildren<Terrain>()))
                .Where(c => GameObjectUtility.AreStaticEditorFlagsSet(c.gameObject, StaticEditorFlags.ContributeGI)).Distinct().ToList();
            var chosen = wanted.Where(known.Contains).ToList();
            if (chosen.Count == 0) throw new InvalidOperationException(wanted.Count > 0 ? "The selected objects have no place in the active scene's lightmaps: bake the whole scene, or make their scene the active one." : "Select objects marked Contribute GI.");
            if (chosen.Count < wanted.Count) Debug.LogWarning("AnyBake: " + (wanted.Count - chosen.Count) + " selected object(s) have no place in the lightmaps yet and are left out: bake the whole scene for them.");
            var own = JsonUtility.FromJson<BakeSettings>(JsonUtility.ToJson(s));
            var last = SettingsOf(scene); // what the files must keep in common
            own.Format = last.Format; own.atlasSize = last.atlasSize; own.lightProbes = false;
            selected = new HashSet<Component>(chosen);
            try { Bake(own, false); }
            finally { selected = null; }
        }
        // The storages of the open scenes whose lightmaps lie in this scene's folder: those baked with it. Each may hold only some of them.
        // One left from an earlier bake has files missing, or shares only some with the active scene: its places in them are no longer its own.
        static AnyBakeStorage[] BakedWith(UnityEngine.SceneManagement.Scene scene)
        {
            var mine = Stores().Where(x => x.gameObject.scene == scene).SelectMany(x => x.lightmaps).ToArray();
            return Stores().Where(x => x.lightmaps.Length > 0 && x.lightmaps.All(t => t && AssetDatabase.GetAssetPath(t).StartsWith(OutputFolder(scene) + "/"))
                && (x.lightmaps.SequenceEqual(mine) || !x.lightmaps.Intersect(mine).Any())).ToArray();
        }
        static int FileNumber(Texture2D map) { return int.Parse(Path.GetFileNameWithoutExtension(AssetDatabase.GetAssetPath(map)).Substring("Lightmap-".Length)); }
        static readonly List<Mesh> posedMeshes = new List<Mesh>(); // of the bake that runs
        static HashSet<Component> selected; // while BakeSelected runs

        // Renders the baked reflection probes again, and leaves everything else as it is.
        public static void BakeReflectionProbes()
        {
            CheckNotPlaying();
            var scene = EditorSceneManager.GetActiveScene();
            CheckBaked(scene);
            var probes = BakedReflectionProbes();
            if (probes.Length == 0 && !Hdrp) throw new InvalidOperationException("No active reflection probe of this scene has its Type set to Baked.");
            RenderReflectionProbes(probes, OutputFolder(scene));
            foreach (var store in Stores()) EditorSceneManager.MarkSceneDirty(store.gameObject.scene);
            if (Baked != null) Baked();
        }

        static void CheckBaked(UnityEngine.SceneManagement.Scene scene)
        {
            if (!Stores().Any(x => x.gameObject.scene == scene) || !AssetDatabase.IsValidFolder(OutputFolder(scene))) throw new InvalidOperationException("Bake the whole scene once first.");
        }

        static ReflectionProbe[] BakedReflectionProbes()
        {
            return All<ReflectionProbe>().Where(p => !Hdrp && p.isActiveAndEnabled && p.mode == ReflectionProbeMode.Baked).OrderBy(p => p.name).ToArray();
        }

        // Baked reflection probes, rendered with the new lightmaps (and baked lights no longer drawn in realtime), as
        // Unity's Generate Lighting does: shiny surfaces otherwise reflect whatever lighting the probes last saw.
        // HDRP's are baked by HDRP's own probe baking (Lightmapping.BakeReflectionProbe is not HDRP's way) and keep their texture themselves.
        static void RenderReflectionProbes(ReflectionProbe[] reflection, string outDir)
        {
            if (Hdrp) BakeHdrpProbes();
            var reflectionTex = new Texture[reflection.Length]; var clock = System.Diagnostics.Stopwatch.StartNew();
            // Metals are black in a reflection until they have one themselves: when a probe has none yet, all are rendered twice.
            // Small the first time: Unity takes 3 s to import one of 1024 px, 13 s one of 2048, and what a reflection shows of another one may be blurry.
            for (int round = reflection.All(p => p.bakedTexture) ? 1 : 0; round < 2; round++)
            {
                for (int i = 0; i < reflection.Length; i++)
                {
                    string path = outDir + "/ReflectionProbe-" + i + ".exr";
                    int size = reflection[i].resolution;
                    if (round == 0) reflection[i].resolution = Math.Min(size, 64);
                    try { if (Lightmapping.BakeReflectionProbe(reflection[i], path)) reflectionTex[i] = AssetDatabase.LoadAssetAtPath<Texture>(path); }
                    finally { reflection[i].resolution = size; }
                }
                foreach (var store in Stores())
                {
                    var own = Enumerable.Range(0, reflection.Length).Where(i => reflection[i].gameObject.scene == store.gameObject.scene).ToArray();
                    store.reflectionProbes = own.Select(i => reflection[i]).ToArray();
                    store.reflectionTextures = own.Select(i => reflectionTex[i]).ToArray();
                    store.Apply();
                }
            }
            if (clock.Elapsed.TotalSeconds > 30 && reflection.Length > 0)
                Debug.Log(string.Format("AnyBake: {0} reflection probe(s) took {1:0} s, nearly all of it Unity importing their textures. The biggest is {2} px: at half the Resolution, that is four times faster.", reflection.Length, clock.Elapsed.TotalSeconds, reflection.Max(p => p.resolution)));
        }

        public static Texture2D[] Bake(BakeSettings s, bool keepRaw = true)
        {
            bool outer = probeRequest == null; // not the bakes of volumes and probes inside this one
            if (outer) keptBake = null;
            try { return BakeNow(s, keepRaw); }
            catch { if (outer) RestoreUnityBake(); throw; }
            finally { if (outer) { CloseWorker(); keptBake = null; foreach (var m in posedMeshes) Object.DestroyImmediate(m); posedMeshes.Clear(); } }
        }

        static void CloseWorker()
        {
#if UNITY_2022_1_OR_NEWER
            RtWorker.Close();
#endif
        }

        static Texture2D[] BakeNow(BakeSettings s, bool keepRaw)
        {
            bool probesOnly = probeRequest != null, lightmaps = !lightmapsKept, partial = selected != null;
            var scene = EditorSceneManager.GetActiveScene();
            CheckNotPlaying();
            if (string.IsNullOrEmpty(scene.path)) throw new InvalidOperationException("Save the scene before baking.");
            if (!probesOnly) foreach (var sc in OpenScenes()) AnyBakeStorage.Show("", sc); // a state on show is not what gets baked over
            if (!lightmaps) CheckBaked(scene);
            if (!probesOnly)
            {
                if (Lightmapping.isRunning) throw new InvalidOperationException("Unity is baking this scene's lighting: wait for it or cancel it first.");
                // Files kept read-only by version control: check them out now rather than fail when saving.
                var files = Directory.Exists(OutputFolder(scene)) ? Directory.GetFiles(OutputFolder(scene)).Select(f => f.Replace('\\', '/')).ToArray() : new string[0];
                var locked = new List<string>();
                if (files.Length > 0 && !AssetDatabase.MakeEditable(files, "AnyBake", locked)) throw new InvalidOperationException("The last bake's files cannot be written:\n" + string.Join("\n", locked.Take(5)));
            }
            SystemCheck.Require(s); // runs the hardware check once per GPU / graphics API / Unity version, throws if this computer cannot bake
            int ProbeDirs = Mathf.Clamp(s.probeDirections, 16, 4096), ProbeSamples = Mathf.Clamp(s.probeSamples, 1, 4096);
            int TexSize = Mathf.ClosestPowerOfTwo(Mathf.Clamp(s.materialTextureSize, 32, 2048));
            var cs = AssetDatabase.LoadAssetAtPath<ComputeShader>(ComputePath);
            var rasterShader = Shader.Find("Hidden/AnyBake/UVRaster");
            if (!cs || !rasterShader) throw new InvalidOperationException("AnyBake shaders are missing or failed to compile.");
            var clock = System.Diagnostics.Stopwatch.StartNew();
            // Until a render pipeline renders once (batch mode, scripts run at startup), shaders resolve to their fallback
            // subshader, which has no META pass, and Adaptive Probe Volumes are not set up. One tiny render sets the pipeline up.
            if (GraphicsSettings.currentRenderPipeline && string.IsNullOrEmpty(Shader.globalRenderPipeline))
            {
                var go = new GameObject("AnyBake Init") { hideFlags = HideFlags.HideAndDontSave };
                var cam = go.AddComponent<Camera>();
                var tiny = new RenderTexture(4, 4, 16);
                cam.enabled = false; cam.cullingMask = 0; cam.targetTexture = tiny;
                cam.Render();
                cam.targetTexture = null; Object.DestroyImmediate(go); Object.DestroyImmediate(tiny);
            }
            bool apvBaked = false;
            if (s.lightProbes && !probesOnly)
            {
                EnsureProbeSet();
                apvBaked = ApvBaker.BakeIfUsed(s); // Unity 6 Adaptive Probe Volumes: Unity places them, AnyBake lights them
            }
            // Volumes are traced first and written with everything else: a cancel leaves the last bake whole.
            var volumes = All<AnyBakeVolume>().Where(v => !probesOnly && !partial && v.isActiveAndEnabled).OrderBy(v => v.name).ToArray();
            var volumeTex = volumes.Select(v => TraceVolume(s, v)).ToArray();
            Action saveLightVolumes = null;
            int voxels = probesOnly || partial ? 0 : LightVolumesBaker.Trace(s, out saveLightVolumes);
            bool traced = false;
            int A = s.atlasSize;

            // 1. Geometry: world-space triangles of every GI contributor.
            var verts = new List<Vector3>();
            var triUVs = new List<Vector4>();  // 2 per triangle: uv0 uv1 | uv2 material
            // Materials: 4 vectors each (albedo, emission + double sided GI, tiling/offset, texture slices + alpha cutoff). Index 0 = default gray.
            // Known shaders: read from their properties. Others: color rendered by their META pass (a Material in textures).
            var matData = new List<Vector4> { Color.gray, Color.clear, new Vector4(1, 1, 0, 0), Vector4.zero };
            Func<int, float> glowing = flags => Mathf.Max(0, s.emissionIntensity * (s.bakeryScene && (flags & 2) != 0 ? s.shadowlessGlow : 1));
            Func<Material, int, Vector4> emission = (m, flags) => { Vector4 e = Emission(m) * glowing(flags); e.w = flags + (m.doubleSidedGI ? 1 : 0); return e; };
            var matIndex = new Dictionary<(Material, int), int>();
            var metaMats = new List<int>(); // materials whose bounce color is a META render, sampled through their own UV range when needed
            var textures = new List<Object> { Texture2D.whiteTexture };
            var texIndex = new Dictionary<Object, int>();
            var temp = new List<Object>(); // made for this bake, freed at the end
            Func<Object, int> slice = t =>
            {
                int i;
                if (!t) return 0;
                if (!texIndex.TryGetValue(t, out i)) { i = texIndex[t] = textures.Count; textures.Add(t); }
                return i;
            };
            // flags: 2 for a renderer with Cast Shadows Off, + 4 x its LOD group (see AnyBakeMat.hlsl).
            // A material with a _TransparencyLM texture lets that color through, and its alpha no longer counts: as Unity's GPU bake (measured).
            // shortcut: its tiling is drawn into one UV period, a tiling that is not whole repeats wrongly past it, upgrade if it shows.
            Func<Material, float> cutoffOf = m =>
            {
                if (!m.HasProperty("_TransparencyLM")) return Cutoff(m);
                var tiled = new RenderTexture(TexSize, TexSize, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { wrapMode = TextureWrapMode.Repeat, hideFlags = HideFlags.HideAndDontSave };
                bool dark = !m.GetTexture("_TransparencyLM") && m.shader.GetPropertyTextureDefaultName(m.shader.FindPropertyIndex("_TransparencyLM")) == "black";
                Graphics.Blit(m.GetTexture("_TransparencyLM") ? m.GetTexture("_TransparencyLM") : dark ? Texture2D.blackTexture : Texture2D.whiteTexture, tiled, m.GetTextureScale("_TransparencyLM"), m.GetTextureOffset("_TransparencyLM"));
                temp.Add(tiled);
                return -2 - slice(tiled);
            };
            Func<Material, int, int> matOf = (m, flags) =>
            {
                int i;
                if (!m) m = null; // a destroyed material is no material
                if (!m && flags == 0) return 0;
                if (matIndex.TryGetValue((m, flags), out i)) return i;
                if (!m)
                {
                    matIndex[(m, flags)] = i = matData.Count / 4;
                    for (int k = 0; k < 4; k++) matData.Add(k == 1 ? new Vector4(0, 0, 0, flags) : matData[k]);
                    return i;
                }
                string map = AlbedoMap(m);
                Vector2 sc = map != null ? m.GetTextureScale(map) : Vector2.one, of = map != null ? m.GetTextureOffset(map) : Vector2.zero;
                matIndex[(m, flags)] = i = matData.Count / 4;
                float spec;
                bool reflects = s.metalsReflect && IsMetal(m);
                if ((!KnownShader(m.shader) || MapDriven(m) && !reflects) && MetaPass(m) >= 0)
                {
                    // Cutout: some passes clip by their own threshold and leave alpha 0 there; Standard's and others draw alpha 1
                    // everywhere, so the albedo map's alpha is multiplied in. Transparent: the same, with the material color's alpha.
                    float cutoff = Cutoff(m);
                    bool alphaMap = cutoff != 0 && OpacityMap(m) != null && m.GetTexture(OpacityMap(m)); // multiplied into the render below
                    string tint = m.HasProperty("_BaseColor") ? "_BaseColor" : m.HasProperty("_Color") ? "_Color" : null;
                    matData.Add(new Color(1, 1, 1, cutoff < 0 && tint != null ? m.GetColor(tint).a : cutoff > 0 && alphaMap && tint != null ? m.GetColor(tint).a : 1)); // the META pass already includes color, specular part and tiling
                    matData.Add(emission(m, flags));
                    matData.Add(new Vector4(1, 1, 0, 0));
                    // A custom shader's glow: only its META pass knows it, whatever its properties are called.
                    bool custom = (m.globalIlluminationFlags & MaterialGlobalIlluminationFlags.BakedEmissive) != 0 && !KnownShader(m.shader) && !(Hdrp && Emissive(m));
                    int glowMap = custom ? 0 : EmissionMapSlice(m, slice);
                    if (glowMap > 0 && (sc != Vector2.one || of != Vector2.zero))
                    {
                        // The render includes the material's tiling, its emission map does not yet.
                        var tiled = new RenderTexture(TexSize, TexSize, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { wrapMode = TextureWrapMode.Repeat, hideFlags = HideFlags.HideAndDontSave };
                        Graphics.Blit((Texture)textures[glowMap], tiled, sc, of);
                        temp.Add(tiled); glowMap = slice(tiled);
                    }
                    if (custom)
                    {
                        float scale;
                        var glow = MetaEmission(m, TexSize, out scale);
                        if (glow) { temp.Add(glow); glowMap = slice(glow); }
                        scale *= glowing(flags);
                        matData[i * 4 + 1] = new Vector4(scale, scale, scale, matData[i * 4 + 1].w);
                    }
                    matData.Add(new Vector4(slice(m), glowMap, m.HasProperty("_TransparencyLM") ? cutoffOf(m) : cutoff > 0 && !alphaMap ? 0.5f : cutoff, 0));
                    // An emission map is sampled with the same tiling: such materials keep the one-period render.
                    // shortcut: there a non-integer tiling inside the shader repeats wrongly past one period, upgrade if it shows.
                    if (glowMap == 0) metaMats.Add(i);
                    return i;
                }
                matData.Add(Albedo(m, reflects, out spec));
                matData.Add(emission(m, flags));
                matData.Add(new Vector4(sc.x, sc.y, of.x, of.y));
                matData.Add(new Vector4(map != null ? slice(m.GetTexture(map)) : 0, EmissionMapSlice(m, slice), cutoffOf(m), spec));
                return i;
            };
            // Several materials drawn over each other, as Unity's bake takes them (measured): the color of the last one, the opacity of
            // the first, the glow of the last that glows (a shader without a META pass puts it out).
            // shortcut: the first one's alpha map is left out and the glow map takes the last one's tiling, upgrade if such stacks show.
            Func<Material[], int, int> stackOf = (ms, flags) =>
            {
                int last = matOf(ms[ms.Length - 1], flags), first = matOf(ms[0], flags), glow = 0;
                foreach (var m in ms) if (MetaPass(m) < 0) glow = 0; else if (Emissive(m) || matData[matOf(m, flags) * 4 + 1].x > 0) glow = matOf(m, flags);
                Vector4 a = matData[last * 4], e = matData[last * 4 + 1], st = matData[last * 4 + 2], sl = matData[last * 4 + 3];
                Vector4 g = matData[glow * 4 + 1], gs = matData[glow * 4 + 3], fs = matData[first * 4 + 3];
                a.w = matData[first * 4].w; sl.z = fs.z;
                int i = matData.Count / 4;
                matData.AddRange(new[] { a, glow > 0 ? new Vector4(g.x, g.y, g.z, e.w) : new Vector4(0, 0, 0, e.w), st, new Vector4(sl.x, glow > 0 ? gs.y : 0, sl.z, sl.w) });
                if (metaMats.Contains(last)) metaMats.Add(i);
                return i;
            };
            // Custom shaders that draw vertex colors (ProBuilder's default material does): the material again, times the average
            // color of the triangle's corners, in steps of 1/31. shortcut: one color per triangle, upgrade if big triangles need more.
            var vertexPower = new Dictionary<Material, float>();
            var tinted = new Dictionary<(int, int), int>();
            Func<Material, int, Color, int> tintedMat = (m, mi, c) =>
            {
                if (vertexPower[m] > 1) c = c.linear;
                int r = Mathf.RoundToInt(Mathf.Clamp01(c.r) * 31), g = Mathf.RoundToInt(Mathf.Clamp01(c.g) * 31), b = Mathf.RoundToInt(Mathf.Clamp01(c.b) * 31), key = r << 10 | g << 5 | b, i;
                if (key == 0x7FFF) return mi;
                if (tinted.TryGetValue((mi, key), out i)) return i;
                tinted[(mi, key)] = i = matData.Count / 4;
                for (int k = 0; k < 4; k++) matData.Add(k == 0 ? Vector4.Scale(matData[mi * 4], new Vector4(r / 31f, g / 31f, b / 31f, 1)) : matData[mi * 4 + k]);
                if (metaMats.Contains(mi)) metaMats.Add(i);
                return i;
            };
            var receivers = new List<Receiver>();
            // As in Unity's bake, renderers only in LOD levels above 0 get lightmaps but neither block nor bounce light.
            // A lower LOD usually lies inside its group's LOD 0, which must not block its lightmap: groups that need it get a number.
            var lodOnly = new HashSet<Renderer>();
            var lodGroup = new Dictionary<Renderer, int>();
            int lodGroups = 0;
            foreach (var g in All<LODGroup>())
            {
                var lods = g.GetLODs();
                for (int i = 1; i < lods.Length; i++) foreach (var r in lods[i].renderers) if (r) lodOnly.Add(r);
                if (lods.Length > 0) foreach (var r in lods[0].renderers) if (r) lodOnly.Remove(r);
                var lower = lods.Skip(1).SelectMany(l => l.renderers).Where(r => r && lodOnly.Contains(r) && TakesLightmap(r)
                    && GameObjectUtility.AreStaticEditorFlagsSet(r.gameObject, StaticEditorFlags.ContributeGI)).ToArray();
                if (lower.Length == 0) continue;
                lodGroups++;
                foreach (var r in lower.Concat(lods[0].renderers)) if (r) lodGroup[r] = lodGroups;
            }
            var meshSeams = new Dictionary<Mesh, List<Vector4>>(); var meshRims = new Dictionary<Mesh, List<Rim>>();
            var shaded = new Dictionary<Mesh, Mesh>(); // see WithNormals
            // What gets baked: mesh renderers, and terrains as meshes made for this bake (in temp, freed at the end).
            var sources = new List<(Component owner, Mesh mesh, Matrix4x4 l2w, Material[] mats, float lmScale, bool receives, bool occluder, int flags, int texelFlags)>();
            Func<ShadowCastingMode, int> castFlag = c => c == ShadowCastingMode.Off ? 2 : 0;
            var glows = new Dictionary<Component, (Color color, Texture map)>();
            var filters = new Dictionary<Component, Texture>(); // Bakery's Light Filters
            foreach (var mr in Shapes())
            {
                if (!mr.enabled || !mr.gameObject.activeInHierarchy) continue;
                bool still = GameObjectUtility.AreStaticEditorFlagsSet(mr.gameObject, StaticEditorFlags.ContributeGI);
                Color glowColor; Texture glowMap; // Bakery's Light Meshes light the scene whether static or not
                if (s.bakeryScene && BakeryImport.Glow(mr, out glowColor, out glowMap)) glows[mr] = (glowColor, glowMap);
                else if (!still) continue;
                var filter = s.bakeryScene ? BakeryImport.Filter(mr) : null;
                if (filter) filters[mr] = filter;
                int group;
                lodGroup.TryGetValue(mr, out group);
                var shape = PosedMesh(mr);
                if (mr is SkinnedMeshRenderer && shape) posedMeshes.Add(shape);
                if (shape)
                    sources.Add((mr, shape, mr.localToWorldMatrix, mr.sharedMaterials, LightmapScale(mr), still && TakesLightmap(mr), !lodOnly.Contains(mr), castFlag(mr.shadowCastingMode) + (lodOnly.Contains(mr) ? 0 : 4 * group), (mr.receiveShadows ? 0 : 1) + (lodOnly.Contains(mr) ? 2 * group : 0)));
            }
            foreach (var t in All<Terrain>())
            {
                if (!t.enabled || !t.gameObject.activeInHierarchy || !t.terrainData) continue;
                if (!GameObjectUtility.AreStaticEditorFlagsSet(t.gameObject, StaticEditorFlags.ContributeGI)) continue;
                Texture2D albedo;
                var mesh = TerrainMesh(t, out albedo);
                var mat = new Material(Shader.Find("Unlit/Texture")) { mainTexture = albedo, hideFlags = HideFlags.HideAndDontSave };
                temp.Add(mesh); temp.Add(albedo); temp.Add(mat);
                var scaleProp = new SerializedObject(t).FindProperty("m_ScaleInLightmap");
                sources.Add((t, mesh, Matrix4x4.identity, new[] { mat }, scaleProp != null ? scaleProp.floatValue : 1, true, true, castFlag(t.shadowCastingMode), 0));
                // Its trees block and bounce light (no lightmap of their own, as in Unity's bake): the LOD0 meshes of each
                // prototype, placed per instance.
                // shortcut: every instance is copied into the scene mesh, upgrade with instancing if forests run out of memory.
                var td = t.terrainData;
                var protos = td.treePrototypes;
                var parts = new List<(Mesh mesh, Matrix4x4 m, Material[] mats, int flags)>[protos.Length];
                for (int p = 0; p < protos.Length; p++)
                {
                    parts[p] = new List<(Mesh, Matrix4x4, Material[], int)>();
                    var prefab = protos[p].prefab;
                    if (!prefab) continue;
                    var lod = prefab.GetComponent<LODGroup>();
                    var rs = lod && lod.GetLODs().Length > 0 ? lod.GetLODs()[0].renderers : prefab.GetComponentsInChildren<Renderer>();
                    foreach (var r in rs.OfType<MeshRenderer>())
                    {
                        var f = r.GetComponent<MeshFilter>();
                        if (f && f.sharedMesh) parts[p].Add((f.sharedMesh, prefab.transform.worldToLocalMatrix * r.transform.localToWorldMatrix, r.sharedMaterials, castFlag(r.shadowCastingMode)));
                    }
                }
                foreach (var tree in td.treeInstances)
                {
                    if (tree.prototypeIndex < 0 || tree.prototypeIndex >= parts.Length) continue;
                    var place = Matrix4x4.TRS(t.GetPosition() + Vector3.Scale(tree.position, td.size), Quaternion.Euler(0, tree.rotation * Mathf.Rad2Deg, 0),
                        new Vector3(tree.widthScale, tree.heightScale, tree.widthScale));
                    foreach (var part in parts[tree.prototypeIndex]) sources.Add((t, part.mesh, place * part.m, part.mats, 0, false, true, part.flags, 0));
                }
            }
            int shrunk = 0; float shrunkTo = float.MaxValue; Component shrunkMost = null;
            foreach (var src in sources)
            {
                var mesh = src.mesh;
                var local = mesh.vertices;
                var uv = mesh.uv;
                if (uv.Length != local.Length) uv = new Vector2[local.Length];
                var l2w = src.l2w;
                bool mirrored = l2w.determinant < 0, occluder = src.occluder;
                var mats = src.mats;
                var tint = mesh.colors;
                float area = 0;
                for (int sub = 0; sub < mesh.subMeshCount; sub++)
                {
                    // A submesh past the end of the material list is not drawn, so Unity's bake lets light through it.
                    bool drawn = sub < mats.Length;
                    // More materials than submeshes: the extra ones draw the last submesh again.
                    var over = drawn && sub == mesh.subMeshCount - 1 ? mats.Skip(sub).Where(m => m).ToArray() : new Material[0];
                    var mat = !drawn ? null : over.Length > 0 ? over[over.Length - 1] : mats[sub];
#if UNITY_6000_0_OR_NEWER
                    drawn = drawn && mat; // Unity 6 also skips an empty slot; before, it blocks light
#endif
                    int mi = !drawn ? 0 : over.Length > 1 ? stackOf(over, src.flags) : matOf(mat, src.flags);
                    (Color color, Texture map) glow;
                    if (drawn && glows.TryGetValue(src.owner, out glow))
                    {
                        // The same material with another glow.
                        Vector4 e = matData[mi * 4 + 1], sl = matData[mi * 4 + 3];
                        matData.AddRange(new[] { matData[mi * 4], new Vector4(glow.color.r, glow.color.g, glow.color.b, e.w), matData[mi * 4 + 2], new Vector4(sl.x, slice(glow.map), sl.z, sl.w) });
                        if (metaMats.Contains(mi)) metaMats.Add(matData.Count / 4 - 1);
                        mi = matData.Count / 4 - 1;
                    }
                    Texture filter;
                    if (drawn && filters.TryGetValue(src.owner, out filter))
                    {
                        // The same material as colored glass (see cutoffOf).
                        Vector4 sl = matData[mi * 4 + 3];
                        matData.AddRange(new[] { matData[mi * 4], matData[mi * 4 + 1], matData[mi * 4 + 2], new Vector4(sl.x, sl.y, -2 - slice(filter), sl.w) });
                        if (metaMats.Contains(mi)) metaMats.Add(matData.Count / 4 - 1);
                        mi = matData.Count / 4 - 1;
                    }
                    bool tints = tint.Length == local.Length && drawn && occluder && mat && !KnownShader(mat.shader) && MetaPass(mat) >= 0;
                    if (tints && !vertexPower.ContainsKey(mat)) vertexPower[mat] = VertexColorPower(mat);
                    tints = tints && vertexPower[mat] > 0;
                    var idx = mesh.GetTriangles(sub);
                    for (int i = 0; i < idx.Length; i += 3)
                    {
                        if (mirrored) { int swap = idx[i + 1]; idx[i + 1] = idx[i + 2]; idx[i + 2] = swap; } // keep front faces in front

                        Vector3 a = l2w.MultiplyPoint3x4(local[idx[i]]), b = l2w.MultiplyPoint3x4(local[idx[i + 1]]), c = l2w.MultiplyPoint3x4(local[idx[i + 2]]);
                        area += Vector3.Cross(b - a, c - a).magnitude * 0.5f;
                        if (!occluder || !drawn) continue;
                        verts.Add(a); verts.Add(b); verts.Add(c);
                        Vector2 ua = uv[idx[i]], ub = uv[idx[i + 1]], uc = uv[idx[i + 2]];
                        triUVs.Add(new Vector4(ua.x, ua.y, ub.x, ub.y)); triUVs.Add(new Vector4(uc.x, uc.y, tints ? tintedMat(mat, mi, (tint[idx[i]] + tint[idx[i + 1]] + tint[idx[i + 2]]) / 3) : mi, 0));
                    }
                }
                // Scale In Lightmap 0: as in Unity's bake, no lightmap (light probes light it), but it still blocks and bounces light.
                if (!lightmaps || !src.receives || area <= 0 || src.lmScale <= 0 || partial && !selected.Contains(src.owner)) continue;
                // Bounding box of the lightmap UVs: only that part of the UV square takes atlas space.
                var luv = mesh.uv2.Length == local.Length ? mesh.uv2 : uv;
                Vector2 uvMin, scales;
                int w, h;
                float detail = AtlasRect(mesh, luv, area, s.texelsPerUnit * src.lmScale, MapSize(GroupOf(src.owner), s), out uvMin, out scales, out w, out h);
                if (detail <= 0) continue; // no usable lightmap UVs
                if (detail < s.texelsPerUnit * src.lmScale * 0.99f) { shrunk++; if (detail < shrunkTo) { shrunkTo = detail; shrunkMost = src.owner; } }
                Mesh lit;
                if (!shaded.TryGetValue(mesh, out lit))
                {
                    shaded[mesh] = lit = WithNormals(mesh);
                    if (lit != mesh) temp.Add(lit);
                }
                mesh = lit;
                List<Vector4> seams; List<Rim> rims;
                if (!s.fixSeams) { seams = new List<Vector4>(); rims = new List<Rim>(); }
                else if (!meshSeams.TryGetValue(mesh, out seams)) { meshSeams[mesh] = seams = Seams(mesh, luv, out rims); meshRims[mesh] = rims; }
                else rims = meshRims[mesh];
                receivers.Add(new Receiver { owner = src.owner, texelFlags = src.texelFlags, l2w = l2w, n2w = NormalMatrix(l2w), mesh = mesh, scale = scales, uvMin = uvMin, seams = seams, rims = rims, w = w, h = h });
            }
            if (shrunk > 0 && !probesOnly) Debug.LogWarning(string.Format("AnyBake: {0} object(s) are bigger than one lightmap and get less detail than asked (most: '{1}', {2:0.#} texels per unit). Raise Lightmap Size (theirs, for those in an AnyBake Lightmap Group) or split them.", shrunk, shrunkMost.name, shrunkTo), shrunkMost);
            // A scene lit by probes only still bakes them.
            var probeSetNow = LightmapSettings.lightProbes;
            bool anyProbes = apvBaked || (s.lightProbes && probeSetNow && probeSetNow.count > 0) || voxels > 0 || All<AnyBakeVolume>().Any(v => v.isActiveAndEnabled);
            if (!lightmaps && !probesOnly && !anyProbes) throw new InvalidOperationException("This scene has no light probes, AnyBake Volumes or VRC Light Volumes to bake.");
            if (receivers.Count == 0 && !probesOnly && !anyProbes) throw new InvalidOperationException("Nothing to bake: no active mesh or Terrain is marked Contribute GI.");

            if (verts.Count == 0) { verts.AddRange(new Vector3[3]); triUVs.AddRange(new Vector4[2]); } // probes only, nothing static: buffers cannot be empty

            // Opaque triangles first; alpha-cutout, transparent, Cast Shadows Off and LOD 0 ones (see Cut) last: the hardware path only runs its any-hit shader on the second group.
            int cutStart = 0;
            {
                var v2 = new List<Vector3>(verts.Count); var u2 = new List<Vector4>(triUVs.Count);
                for (int group = 0; group < 2; group++)
                {
                    for (int t = 0; t < verts.Count / 3; t++)
                    {
                        int m = (int)triUVs[t * 2 + 1].z * 4;
                        if ((matData[m + 3].z != 0 || matData[m + 1].w >= 2) != (group == 1)) continue;
                        v2.Add(verts[t * 3]); v2.Add(verts[t * 3 + 1]); v2.Add(verts[t * 3 + 2]);
                        u2.Add(triUVs[t * 2]); u2.Add(triUVs[t * 2 + 1]);
                    }
                    if (group == 0) cutStart = v2.Count / 3;
                }
                verts = v2; triUVs = u2;
            }

            // 2. Atlas: each renderer gets the shape of its lightmap UVs plus a 2 texel border, never turned (a renderer has one scale and offset).
            // Equal ones by place: Unity lists a scene's objects in any order, and the same scene should get the same lightmaps every time.
            Func<Receiver, (int, int, float, float, float)> byPlace = r => (-Mathf.Max(r.w, r.h), -Mathf.Min(r.w, r.h), r.l2w.m03, r.l2w.m13, r.l2w.m23);
            receivers = receivers.OrderBy(byPlace).ToList();
            float share = 1;
            int[] heights = null;
            var sizes = partial ? new int[0] : PackAll(receivers, s, out heights, out share);
            if (sizes == null) throw new InvalidOperationException("The objects do not fit in the lightmaps allowed, at any detail: raise Most Lightmaps or Lightmap Size, in the window or on the AnyBake Lightmap Group.");
            if (share < 1 && !probesOnly) Debug.Log(string.Format("AnyBake: to fit in the lightmaps allowed, objects get down to {0:0.#} texels per unit instead of {1:0.#}.", s.texelsPerUnit * share, s.texelsPerUnit));
            if (partial)
            {
                // In the place and at the size they already have.
                var home = BakedWith(scene);
                sizes = new int[home.SelectMany(x => x.lightmaps).Max(FileNumber) + 1];
                heights = new int[sizes.Length];
                foreach (var t in home.SelectMany(x => x.lightmaps)) { sizes[FileNumber(t)] = t.width; heights[FileNumber(t)] = t.height; }
                foreach (var r in receivers)
                    foreach (var store in home)
                    {
                        int at = r.owner is Terrain ? Array.IndexOf(store.terrains, (Terrain)r.owner) : Array.IndexOf(store.renderers, (Renderer)r.owner);
                        if (at < 0) continue;
                        r.atlas = FileNumber(store.lightmaps[r.owner is Terrain ? store.terrainIndices[at] : store.indices[at]]);
                        r.st = r.owner is Terrain ? store.terrainScaleOffsets[at] : store.scaleOffsets[at];
                        float squash = heights[r.atlas] / (float)sizes[r.atlas]; r.st.y *= squash; r.st.w *= squash;
                        var was = r.scale;
                        r.scale = new Vector2(r.st.x, r.st.y) * sizes[r.atlas];
                        r.w = Mathf.CeilToInt(r.w * r.scale.x / was.x - 0.01f); r.h = Mathf.CeilToInt(r.h * r.scale.y / was.y - 0.01f); // rounding must not reach into a neighbor
                    }
                SetShapes(receivers);
            }
            int atlasCount = sizes.Length;
            // Meshes without lightmap UVs fall back to their texture UVs, which often tile far past 0..1: each then fills a
            // whole lightmap. Say what that costs, since it is usually most of the atlas space.
            var withoutUv2 = receivers.Where(r => !r.mesh.HasVertexAttribute(VertexAttribute.TexCoord1)).ToList();
            if (withoutUv2.Count > 0 && !probesOnly)
            {
                double takes = withoutUv2.Sum(r => (double)(r.w + 4) * (r.h + 4)) / ((double)A * A);
                Debug.LogWarning(string.Format("AnyBake: {0} renderer(s) have no lightmap UVs and use about {1:0.0} of the {2} lightmap(s). Give their meshes lightmap UVs (Generate Lightmap UVs on the model) to save that space.",
                    withoutUv2.Count, takes, atlasCount));
            }

            // 3. Lights. Mixed lights follow the scene's Lighting Mode: Baked Indirect bakes their bounced light only,
            // Subtractive their direct light too, Shadowmask their bounced light plus their shadows in a shadowmask channel.
            // Without lightmaps, a light the last bake did not have stays out: it is still drawn in realtime.
            var lights = All<Light>().Where(l => l.isActiveAndEnabled && (lightmaps && !partial || l.bakingOutput.isBaked) && ModeOf(l) != LightmapBakeType.Realtime &&
                (l.type == LightType.Directional || l.type == LightType.Point || l.type == LightType.Spot || l.type == LightType.Rectangle || l.type == LightType.Disc
#if UNITY_2023_1_OR_NEWER
                || l.type == LightType.Pyramid || l.type == LightType.Box // HDRP's spot shapes
#endif
                )).ToList();
            LightingSettings sceneLighting;
            var mixedMode = Lightmapping.TryGetLightingSettings(out sceneLighting) && sceneLighting ? sceneLighting.mixedBakeMode : Lightmapping.lightingSettingsDefaults.mixedBakeMode;
            if (((int)SupportedRenderingFeatures.active.mixedLightingModes & (1 << (int)mixedMode)) == 0 && mixedMode != MixedLightingMode.IndirectOnly)
            {
                if (lights.Any(l => ModeOf(l) == LightmapBakeType.Mixed)) Debug.LogWarning("AnyBake: this render pipeline does not support the " + mixedMode + " lighting mode: baking as Baked Indirect.");
                mixedMode = MixedLightingMode.IndirectOnly;
            }
            var channel = ShadowmaskChannels(lights, mixedMode);
            if (!lightmaps || partial) foreach (var l in channel.Keys.ToArray()) channel[l] = l.bakingOutput.occlusionMaskChannel; // as in the shadowmasks that stay
            var lightData = new List<Vector4>();
            var bakedLights = new List<Light>();
            var outputs = new List<LightBakingOutput>();
            int occlusionLights = 0;
            // HDRP hands Unity's bake its own light data (intensity / pi, inner cone percent, its own area size, dimmer,
            // atmosphere): read the same through the pipeline's lights delegate rather than re-deriving it.
            // Cookies come from there in every pipeline: each has its own idea of their size, and HDRP of which one it is.
            var giArray = new Unity.Collections.NativeArray<UnityEngine.Experimental.GlobalIllumination.LightDataGI>(lights.Count, Unity.Collections.Allocator.Temp);
            UnityEngine.Experimental.GlobalIllumination.Lightmapping.GetDelegate()(lights.ToArray(), giArray);
            var gi = giArray.ToArray(); giArray.Dispose();
            var hdrpGI = Hdrp ? gi : null;
            var cookies = new List<Texture>(); // one per slice; a cubemap takes 6 in a row
            var cookieData = new List<Vector4>(); // see CookieAxes in AnyBakeCore.hlsl
            for (int li = 0; li < lights.Count; li++)
            {
                var l = lights[li];
                // HDRP before Unity 6 keeps a light's real kind to itself: a rectangle is a point light, a box or pyramid a spot.
                var kind = l.type == LightType.Directional ? GiType.Directional : l.type == LightType.Point ? GiType.Point : l.type == LightType.Rectangle ? GiType.Rectangle : l.type == LightType.Disc ? GiType.Disc : GiType.Spot;
                if (hdrpGI != null)
                {
                    if (hdrpGI[li].mode == UnityEngine.Experimental.GlobalIllumination.LightMode.Unknown) continue; // not for the bake (tubes)
                    kind = hdrpGI[li].type;
                }
                bool disc = kind == GiType.Disc, rect = kind == GiType.Rectangle || disc; // a disc is an area light like a rectangle
                bool dir = kind == GiType.Directional, pyramid = kind == GiType.SpotPyramidShape, box = kind == GiType.SpotBoxShape;
                Transform tr = l.transform;
                Vector3 f = tr.forward, p = dir ? -f : tr.position;
                // Light color as Unity's bake computes it (LinearColor.Convert): without linear intensity (built-in default) the
                // intensity is applied before the gamma to linear conversion. For rectangles this is the emitted radiance.
                bool linearI = GraphicsSettings.lightsUseLinearIntensity;
                Color cct = linearI && GraphicsSettings.lightsUseColorTemperature && l.useColorTemperature
                    ? Mathf.CorrelatedColorTemperatureToRGB(l.colorTemperature) : Color.white; // already linear
                Func<float, Color> convert = k => (linearI ? l.color.linear * k : (l.color * k).linear) * cct;
                Color c = convert(l.intensity), ind = convert(l.intensity * l.bounceIntensity);
                Vector2 area = l.areaSize;
                if (hdrpGI != null)
                {
                    var g = hdrpGI[li];
                    c = new Color(g.color.red, g.color.green, g.color.blue) * g.color.intensity;
                    ind = new Color(g.indirectColor.red, g.indirectColor.green, g.indirectColor.blue) * g.indirectColor.intensity;
#if UNITY_6000_5_OR_NEWER
                    if (!rect) { c /= Mathf.PI; ind /= Mathf.PI; } // Unity's bake divides these by pi from 6.5 on, and the pipelines multiply them
#endif
                    if (rect) area = new Vector2(g.shape0, g.shape1);
                }
                float cosOuter = Mathf.Cos(l.spotAngle * 0.5f * Mathf.Deg2Rad);
                // Inner cone as in Unity's bake: the built-in pipeline derives it from the outer angle, the others use the light's own.
                float innerHalf = GraphicsSettings.currentRenderPipeline ? l.innerSpotAngle * 0.5f * Mathf.Deg2Rad
                    : Mathf.Atan(Mathf.Tan(l.spotAngle * 0.5f * Mathf.Deg2Rad) * 46f / 64f);
                if (hdrpGI != null && l.type == LightType.Spot) innerHalf = hdrpGI[li].innerConeAngle * 0.5f;
                float falloff = BakeryImport.Falloff(l);
                if (falloff > 0) innerHalf = l.innerSpotAngle * 0.5f * Mathf.Deg2Rad;
                float cosInner = Mathf.Max(Mathf.Cos(innerHalf), cosOuter + 1e-4f);
                Vector3 u = tr.right * area.x * 0.5f, v = tr.up * area.y * 0.5f;
                if (disc) { u = tr.right * area.x; v = tr.up * area.x; } // areaSize.x is the disc's radius
                var d = lightData;
                if (box) p = -f; // lit like a directional light, inside its box only
                d.Add(new Vector4(p.x, p.y, p.z, dir ? 0 : box ? -1 : pyramid ? 1.5f : disc ? 4 : rect ? 3 : kind == GiType.Point ? 1 : 2));
                // Unity's bake cuts area lights where their centre is farther than range + half their size (rectangle: half
                // diagonal, disc: half its areaSize.x). Before Unity 6, Light.range already returns that sum (measured on 2022.3).
                float reach = l.range;
#if UNITY_6000_0_OR_NEWER
                if (rect && falloff == 0) reach += disc ? area.x * 0.5f : area.magnitude * 0.5f;
#else
                if (rect && falloff > 0) reach -= disc ? area.x * 0.5f : area.magnitude * 0.5f; // Bakery's Cutoff alone
#endif
                d.Add(new Vector4(c.r, c.g, c.b, reach));
                d.Add(new Vector4(f.x, f.y, f.z, disc ? Mathf.PI * area.x * area.x : rect ? area.x * area.y : box ? l.range : cosOuter));
                int ch;
                if (!channel.TryGetValue(l, out ch)) ch = -1;
                bool mixed = ModeOf(l) == LightmapBakeType.Mixed;
                // Shadowmask lights beyond four overlapping ones become fully baked, as in Unity.
                bool bakeDirect = !mixed || mixedMode == MixedLightingMode.Subtractive || (mixedMode == MixedLightingMode.Shadowmask && ch < 0 && l.shadows != LightShadows.None);
                // Shadowmask lights also get a probe occlusion slot: light probes store how much of them each probe sees,
                // which is what shades moving objects from static shadows.
                bool probeOcc = mixed && ch >= 0 && (mixedMode == MixedLightingMode.Subtractive || !bakeDirect && mixedMode == MixedLightingMode.Shadowmask);
                outputs.Add(new LightBakingOutput { isBaked = true, lightmapBakeType = mixed && (!bakeDirect || mixedMode == MixedLightingMode.Subtractive) ? LightmapBakeType.Mixed : LightmapBakeType.Baked,
                    mixedLightingMode = mixed ? mixedMode : MixedLightingMode.IndirectOnly, occlusionMaskChannel = ch, probeOcclusionLightIndex = probeOcc ? occlusionLights++ : -1 });
                Vector3 origin = tr.position;
#if UNITY_6000_3_OR_NEWER
                var cookie = CookiesOn ? EditorUtility.EntityIdToObject(gi[li].cookieTextureEntityId) as Texture : null;
#else
                var cookie = CookiesOn && gi[li].cookieID != 0 ? EditorUtility.InstanceIDToObject(gi[li].cookieID) as Texture : null;
#endif
                bool sized = !dir || gi[li].coneAngle > 0 && gi[li].innerConeAngle > 0; // HDRP 17 gives the sun's cookie no size (Unity's bake then loses the sun when it repeats): no cookie
                if (cookie && sized && (cookie.dimension == TextureDimension.Cube) == (kind == GiType.Point)) // else it does not fit the light
                {
                    int first = cookies.IndexOf(cookie);
                    if (first < 0) { first = cookies.Count; cookies.AddRange(Enumerable.Repeat(cookie, kind == GiType.Point ? 6 : 1)); }
                    float tanV = Mathf.Tan(l.spotAngle * 0.5f * Mathf.Deg2Rad);
                    Vector3 at = dir ? gi[li].position : origin; // URP adds the cookie's offset
                    Vector2 half = kind == GiType.Point ? Vector2.one : dir ? new Vector2(gi[li].coneAngle, gi[li].innerConeAngle) * 0.5f // where Unity puts a directional cookie's size
                        : box ? new Vector2(gi[li].shape0, gi[li].shape1) * 0.5f
                        : new Vector2(pyramid ? tanV * gi[li].shape0 : tanV, tanV);
                    half = Vector2.Max(half, Vector2.one * 1e-4f);
                    Vector3 cx = tr.right / half.x, cy = tr.up / half.y;
                    cookieData.Add(new Vector4(cx.x, cx.y, cx.z, -Vector3.Dot(at, cx))); cookieData.Add(new Vector4(cy.x, cy.y, cy.z, -Vector3.Dot(at, cy)));
                    cookieData.Add(new Vector4(first, dir && cookie.wrapMode == TextureWrapMode.Repeat ? 1 : 0, UnityEngine.Experimental.Rendering.GraphicsFormatUtility.HasAlphaChannel(cookie.graphicsFormat) ? 1 : 0, 0));
                }
                else cookie = null;
                d.Add(new Vector4(mixed && mixedMode == MixedLightingMode.Subtractive ? 2 : bakeDirect ? 1 : 0, box ? Vector3.Dot(origin, f) : cosInner, (l.shadows != LightShadows.None ? 1 : 0) + (cookie ? cookieData.Count / 3 * 2 : 0), falloff > 0 ? falloff : GraphicsSettings.currentRenderPipeline ? 0 : 1));
                // Soft shadows as in Unity's own bake: what the pipeline gives it, the shadow radius of point and spot lights, the shadow angle of
                // directional ones in radians (which Unity takes as the radius of the sun's disc at distance 1, measured from 5 to 90 degrees).
                float soft = dir || kind == GiType.Point || kind == GiType.Spot ? gi[li].shape0 : 0;
                if (pyramid)
                {
                    // As in HDRP's bake: the spot angle spans the light's local y, the aspect ratio widens it along x; hard edges.
                    float tanY = Mathf.Tan(l.spotAngle * 0.5f * Mathf.Deg2Rad), tanX = tanY * hdrpGI[li].shape0;
                    u = tr.right / tanX; v = tr.up / tanY;
                    d.Add(new Vector4(u.x, u.y, u.z, soft)); d.Add(v);
                }
                else if (box)
                {
                    // Parallel light over shapeWidth x shapeHeight (local x, y), from the light's plane to its range, no falloff.
                    u = tr.right / (hdrpGI[li].shape0 * 0.5f); v = tr.up / (hdrpGI[li].shape1 * 0.5f);
                    d.Add(new Vector4(u.x, u.y, u.z, -Vector3.Dot(origin, u))); d.Add(new Vector4(v.x, v.y, v.z, -Vector3.Dot(origin, v)));
                }
                else { d.Add(rect ? (Vector4)u : new Vector4(0, 0, 0, soft)); d.Add(v); }
                d.Add(new Vector4(ind.r, ind.g, ind.b, mixedMode != MixedLightingMode.IndirectOnly ? ch : -1));
                bakedLights.Add(l);
            }

            // 4. Backend: hardware ray tracing when available, else a software BVH. Then GPU buffers.
            bool rt = false;
#if UNITY_2022_1_OR_NEWER
            // shortcut: hardware path needs the 2021.2+ ray tracing API, upgrade if DXR on 2019/2020 matters.
            var rts = AssetDatabase.LoadAssetAtPath<RayTracingShader>(RtPath);
            var hitShader = Shader.Find("Hidden/AnyBake/Hit");
            RayTracingAccelerationStructure accel = null;
            rt = s.hardwareRT && SystemCheck.HardwareRT && rts && hitShader; // HardwareRT: the check's GPU test passed on this backend
            RtWorker worker = !rt && s.hardwareRT && !probesOnly && RtWorker.Useful(Minutes(receivers.Sum(r => (double)r.w * r.h), s, false)) ? RtWorker.Start() : null;
            rt |= worker != null;
#endif
            LastBackend = rt ? "hardware ray tracing" : "software BVH";
#if UNITY_2022_1_OR_NEWER
            if (worker != null) LastBackend += " in a second Unity on DirectX 12";
#endif
            LastDenoiser = "none";
            // Try the editor's Open Image Denoise on a tiny image first, so a missing library falls back before any work is done.
            string oidnError = null;
            bool useOidn = s.denoise && s.oidn && Oidn.Usable(out oidnError);
            if (oidnError != null) Debug.LogWarning("AnyBake: Open Image Denoise is not usable here (" + oidnError + "), using the built-in filter.");
            Object[] accelParts = new Object[0];
            int triCount = verts.Count / 3;
            int[] order = null;
            Bvh.Node[] nodes = rt ? null : Bvh.Build(verts, out order);
            var tris = new Vector4[triCount * 3];
            var uvs2 = new Vector4[triCount * 2];
            for (int i = 0; i < triCount; i++)
            {
                int t = rt ? i : order[i]; // hardware path indexes triangles by PrimitiveIndex()
                Vector3 a = verts[t * 3];
                tris[i * 3] = a; tris[i * 3 + 1] = verts[t * 3 + 1] - a; tris[i * 3 + 2] = verts[t * 3 + 2] - a;
                uvs2[i * 2] = triUVs[t * 2]; uvs2[i * 2 + 1] = triUVs[t * 2 + 1];
            }
            // Emissive triangles, picked for direct sampling in proportion to their power (emission color x area x their
            // emission map's brightness at 16 points spread inside them, not at their corners: a big triangle whose map glows
            // in one corner was picked as if a quarter of it glowed); each one's chance of being picked goes in its uv2m.w,
            // which the path tracer needs to weigh its bounce hits. A triangle never picked (its map read as black there) is
            // still found by bounce rays, at full weight, so a rough brightness only costs noise, never accuracy.
            var emit = new List<Vector2>();
            var mapPx = new Dictionary<int, Color[]>(); // per material: its emission map at 64 x 64, null without one
            float emitTotal = 0;
            for (int i = 0; i < triCount; i++)
            {
                int mi = (int)uvs2[i * 2 + 1].z;
                Vector4 e = matData[mi * 4 + 1];
                float power = (0.2126f * e.x + 0.7152f * e.y + 0.0722f * e.z) * Vector3.Cross(tris[i * 3 + 1], tris[i * 3 + 2]).magnitude * 0.5f;
                if (!(power > 0)) continue;
                Color[] px;
                if (!mapPx.TryGetValue(mi, out px))
                {
                    var map = textures[(int)matData[mi * 4 + 3].y] as Texture;
                    px = mapPx[mi] = map && map != Texture2D.whiteTexture ? Small(map) : null;
                }
                if (px != null)
                {
                    Vector4 st = matData[mi * 4 + 2], u01 = uvs2[i * 2], u2 = uvs2[i * 2 + 1];
                    Vector2 a = new Vector2(u01.x, u01.y), b = new Vector2(u01.z, u01.w), c = new Vector2(u2.x, u2.y);
                    float glow = 0;
                    foreach (var w in GlowPoints)
                    {
                        Vector2 uv = a + (b - a) * w.x + (c - a) * w.y;
                        float x = uv.x * st.x + st.z, y = uv.y * st.y + st.w;
                        Color g = px[((int)Mathf.Repeat(y * 64, 64) % 64) * 64 + (int)Mathf.Repeat(x * 64, 64) % 64].linear;
                        glow += (0.2126f * g.r + 0.7152f * g.g + 0.0722f * g.b) / GlowPoints.Length;
                    }
                    power *= glow;
                }
                if (!(power > 0)) continue;
                emitTotal += power;
                emit.Add(new Vector2(i, emitTotal));
            }
            for (int k = emit.Count - 1; k >= 0; k--) // backwards: each step still reads the raw running sum before it
            {
                int i = (int)emit[k].x;
                uvs2[i * 2 + 1].w = (emit[k].y - (k > 0 ? emit[k - 1].y : 0)) / emitTotal;
                emit[k] = new Vector2(i, emit[k].y / emitTotal);
                // How often Joined starts from each spot of it: half the time by power, half the time any triangle, so that a lamp of 1 cm gets its turn.
                Vector4 e1 = tris[i * 3 + 1];
                e1.w = (uvs2[i * 2 + 1].w + 1f / emit.Count) / Vector3.Cross(e1, tris[i * 3 + 2]).magnitude;
                tris[i * 3 + 1] = e1;
            }
            if (emit.Count > 0) emit[emit.Count - 1] = new Vector2(emit[emit.Count - 1].x, 1);
#if UNITY_2022_1_OR_NEWER
            if (triCount * 48L > SystemInfo.maxGraphicsBufferSize)
                throw new InvalidOperationException(string.Format("This scene has {0:0.0} million triangles, and this graphics card takes at most {1:0.0} million at once: mark fewer or simpler objects Contribute GI.", triCount / 1e6, SystemInfo.maxGraphicsBufferSize / 48e6));
#endif
            var emitBuf = new ComputeBuffer(Mathf.Max(1, emit.Count), 8);
            if (emit.Count > 0) emitBuf.SetData(emit);
            int[] lightCells; uint[] lightIds;
            var lightGrid = LightGrid(lightData, out lightCells, out lightIds);
            if (lightData.Count == 0) lightData.AddRange(new Vector4[7]); // buffers cannot be empty
            var cellBuf = new ComputeBuffer(lightCells.Length / 4, 16); cellBuf.SetData(lightCells);
            var idBuf = new ComputeBuffer(lightIds.Length, 4); idBuf.SetData(lightIds);
            double spare = Spare(sizes, s.samples);
            var quotaBuf = new ComputeBuffer((A / QuotaBlock + 1) * (A / QuotaBlock + 1), 4);
            var blockBuf = new ComputeBuffer(quotaBuf.count, 4);
            var nodeBuf = rt ? null : new ComputeBuffer(nodes.Length, Bvh.Stride);
            var triBuf = new ComputeBuffer(triCount, 48);
            var uvBuf = new ComputeBuffer(triCount, 32);
            var matBuf = new ComputeBuffer(matData.Count / 4, 64);
            // Material textures as one array; sRGB so sampling returns linear color.
            var texArray = new RenderTexture(TexSize, TexSize, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB)
            { dimension = TextureDimension.Tex2DArray, volumeDepth = textures.Count, wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Bilinear };
            int cookieSize = cookies.Count > 0 ? Mathf.ClosestPowerOfTwo(Mathf.Clamp(cookies.Max(t => t.width), 4, 1024)) : 4;
            var cookieArray = new RenderTexture(cookieSize, cookieSize, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB)
            { dimension = TextureDimension.Tex2DArray, volumeDepth = Mathf.Max(1, cookies.Count), wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Bilinear };
            if (cookieData.Count == 0) cookieData.AddRange(new Vector4[3]); // buffers cannot be empty
            var cookieBuf = new ComputeBuffer(cookieData.Count / 3, 48);
            // Sky: the skybox rendered to a cubemap, or Unity's gradient / flat ambient colors.
            // HDRP puts its Static Lighting Sky (black without one) in the skybox material's _Tex every frame; a camera there
            // would draw the visual sky instead, so it is read directly.
            // Without a Static Lighting Sky set in the scene Unity's bake uses a black sky, though _Tex still holds a faint one.
            var hdrpSky = Hdrp && !s.bakeryScene && HdrpStaticSkySet() && RenderSettings.skybox && RenderSettings.skybox.HasProperty("_Tex") ? RenderSettings.skybox.GetTexture("_Tex") : null;
            Cubemap bakerySky = null; Quaternion bakeryTurn = Quaternion.identity; bool upperHalf = false;
            Color bakeryColor = s.bakeryScene ? BakeryImport.Sky(out bakerySky, out bakeryTurn, out upperHalf) : Color.black;
            bool drawnSky = bakerySky || upperHalf;
            bool skyCube = !Hdrp && !s.bakeryScene && RenderSettings.ambientMode == AmbientMode.Skybox && RenderSettings.skybox;
            bool gradient = !Hdrp && !s.bakeryScene && RenderSettings.ambientMode == AmbientMode.Trilight;
            int skySide = skyCube || drawnSky ? 128 : gradient ? 32 : 4;
            var cube = new RenderTexture(skySide, skySide, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear)
            { dimension = TextureDimension.Cube };
            var lightBuf = new ComputeBuffer(lightData.Count / 7, 112);
            float[] skyCdf = null; ComputeBuffer skyBuf = null;
            var rasterMat = new Material(rasterShader);
            // Finished lightmaps wait in main memory: kept as textures, a scene with many lightmaps fills the GPU's memory.
            var rawPx = new Color[atlasCount][];
            var readback = new Texture2D(A, A, TextureFormat.RGBAFloat, false, true);
            var dirPng = new byte[atlasCount][];
            // SH: L1x, L1y, L1z of each lightmap. RNM: its second and third map.
            var axisPng = new byte[s.Format == 3 ? atlasCount * 3 : 0][]; var axisPx = new Color[s.Format == 4 ? atlasCount * 2 : 0][];
            var overlaps = new List<(Component owner, float share)>();
            bool useMask = mixedMode == MixedLightingMode.Shadowmask && channel.Count > 0;
            var maskPng = new byte[useMask ? atlasCount : 0][];
            int probeCount = 0, buriedProbes = 0;
            // The processor denoises a lightmap while the card traces the next one. finish: what is left to do on it then; held: the textures in use.
            System.Threading.Tasks.Task<string> denoised = null; // gives the error, null when it went well
            Action finish = null;
            var held = new List<RenderTexture>();
            var sync = new Texture2D(1, 1, TextureFormat.RGBAFloat, false, true);
            var prevActive = RenderTexture.active;
            try
            {
                triBuf.SetData(tris); uvBuf.SetData(uvs2); lightBuf.SetData(lightData.ToArray());
                if (!texArray.Create()) throw new InvalidOperationException(textures.Count + " material textures of " + TexSize + "px do not fit in video memory: lower Material Texture Size.");
                if (!cookieArray.Create()) throw new InvalidOperationException(cookies.Count + " light cookies of " + cookieSize + "px do not fit in video memory.");
                cookieBuf.SetData(cookieData);
                for (int i = 0; i < cookies.Count; i++)
                {
                    if (cookies[i].dimension != TextureDimension.Cube) { Graphics.Blit(cookies[i], cookieArray, 0, i); continue; }
                    var face = new Texture2D(cookies[i].width, cookies[i].width, cookies[i].graphicsFormat, UnityEngine.Experimental.Rendering.TextureCreationFlags.None);
                    temp.Add(face);
                    Graphics.CopyTexture(cookies[i], i - cookies.IndexOf(cookies[i]), 0, face, 0, 0);
                    Graphics.Blit(face, cookieArray, 0, i);
                }
                cube.Create();
                var metaRange = MetaRanges(metaMats, uvs2, matData);
                for (int i = 0; i < textures.Count; i++)
                {
                    var mt = textures[i] as Material;
                    if (!mt) { Graphics.Blit((Texture)textures[i], texArray, 0, i); continue; }
                    // One period is enough when the meshes stay within it, or when the shader repeats every 1 in UV0 (its own
                    // tiling is a whole number). Else the slice covers the UV range the meshes use, and they sample it there.
                    var users = metaMats.Where(mi => (int)matData[mi * 4 + 3].x == i && metaRange.ContainsKey(mi)).ToList();
                    Rect range = users.Count > 0 ? users.Select(mi => metaRange[mi]).Aggregate((a, b) => Rect.MinMaxRect(Mathf.Min(a.xMin, b.xMin), Mathf.Min(a.yMin, b.yMin), Mathf.Max(a.xMax, b.xMax), Mathf.Max(a.yMax, b.yMax))) : new Rect(0, 0, 1, 1);
                    bool within = range.xMin >= -1e-3f && range.yMin >= -1e-3f && range.xMax <= 1.001f && range.yMax <= 1.001f;
                    Material opacity = null;
                    string alpha = Cutoff(mt) != 0 ? OpacityMap(mt) : null;
                    if (alpha != null && mt.GetTexture(alpha))
                    {
                        opacity = rasterMat;
                        rasterMat.SetTexture("_MainTex", mt.GetTexture(alpha)); rasterMat.SetTextureScale("_MainTex", mt.GetTextureScale(alpha)); rasterMat.SetTextureOffset("_MainTex", mt.GetTextureOffset(alpha));
                    }
                    if (within || MetaRepeats(mt, TexSize)) { RenderMeta(mt, MetaPass(mt), texArray, i, null, false, opacity); continue; }
                    RenderMeta(mt, MetaPass(mt), texArray, i, range, false, opacity);
                    foreach (int mi in users) matData[mi * 4 + 2] = new Vector4(1 / range.width, 1 / range.height, -range.xMin / range.width, -range.yMin / range.height);
                }
                matBuf.SetData(matData.ToArray()); // after: META materials may have been given their UV range
                Vector4 skyTop = Color.black, skyMid = Color.black, skyBot = Color.black;
                if (s.bakeryScene)
                {
                    skyTop = skyMid = skyBot = bakeryColor;
                    if (drawnSky)
                    {
                        DrawSky(cube, bakerySky, bakeryTurn, bakeryColor, upperHalf);
                        skyCdf = SkyChances(cube);
                    }
                }
                else if (skyCube)
                {
                    var camGo = new GameObject("AnyBake Sky") { hideFlags = HideFlags.HideAndDontSave };
                    var cam = camGo.AddComponent<Camera>();
                    cam.enabled = false; cam.clearFlags = CameraClearFlags.Skybox; cam.cullingMask = 0; cam.allowHDR = true;
                    cam.RenderToCubemap(cube);
                    Object.DestroyImmediate(camGo);
                    skyCdf = SkyChances(cube);
                }
                else if (gradient)
                {
                    // Unity bakes the gradient through its ambient probe (a smooth spherical-harmonics fit), not the raw three colors.
                    // shortcut: the probe already holds the ambient intensity, so it is applied once; upgrade if intensity != 1 drifts.
                    DynamicGI.UpdateEnvironment();
                    var probe = RenderSettings.ambientProbe;
                    // The probe holds cosine-convolved light (what a surface receives); undo that per band to get the sky itself.
                    for (int ch = 0; ch < 3; ch++) for (int k = 1; k < 9; k++) probe[ch, k] *= k < 4 ? 1.5f : 4f;
                    int n = cube.width;
                    var dirs = new Vector3[n * n];
                    var cols = new Color[n * n];
                    var face = new Cubemap(n, TextureFormat.RGBAHalf, false);
                    for (int f = 0; f < 6; f++)
                    {
                        for (int y = 0; y < n; y++)
                            for (int x = 0; x < n; x++)
                            {
                                float u = (x + 0.5f) / n * 2 - 1, v = (y + 0.5f) / n * 2 - 1;
                                // Unity's cube face layout, rows from the top.
                                Vector3 d = f == 0 ? new Vector3(1, -v, -u) : f == 1 ? new Vector3(-1, -v, u) : f == 2 ? new Vector3(u, 1, v)
                                    : f == 3 ? new Vector3(u, -1, -v) : f == 4 ? new Vector3(u, -v, 1) : new Vector3(-u, -v, -1);
                                dirs[y * n + x] = d.normalized;
                            }
                        probe.Evaluate(dirs, cols);
                        face.SetPixels(cols, (CubemapFace)f);
                    }
                    face.Apply();
                    for (int f = 0; f < 6; f++) Graphics.CopyTexture(face, f, 0, cube, f, 0);
                    Object.DestroyImmediate(face);
                    skyTop.w = 1;
                }
                else if (!Hdrp && (RenderSettings.ambientMode == AmbientMode.Flat || RenderSettings.ambientMode == AmbientMode.Skybox && !RenderSettings.skybox)) skyTop = skyMid = skyBot = RenderSettings.ambientLight.linear;
                if (!gradient) skyTop.w = RenderSettings.ambientIntensity;
                if (Hdrp || s.bakeryScene) skyTop.w = 1;
                if (probesOnly && probeNoSky) skyTop = skyMid = skyBot = Color.clear;
                int bake = cs.FindKernel("Bake");
                int groups = (A + 7) / 8;
                Action<string, ComputeBuffer> setBuf = null; Action<string, int> setInt = null;
                Action<string, Texture> setTex = null; Action<string, Vector4> setVec = null; Action<int> dispatch = null; // the edge of the tile to cover, in texels
                Action begin = () => { }; Action<string> fetch = only => { }; // a new lightmap's textures go to the second Unity, and its light comes back
                if (rt)
                {
#if UNITY_2022_1_OR_NEWER
                    bool once = Enumerable.Range(0, matData.Count / 4).Any(i => matData[i * 4 + 3].z < 0); // twice through a pane would tint twice
                    if (worker != null) worker.Scene(verts, cutStart, once);
                    else
                    {
                        // Hit shaders read these as globals.
                        Shader.SetGlobalBuffer("_TriUVs", uvBuf); Shader.SetGlobalBuffer("_Mats", matBuf); Shader.SetGlobalTexture("_Tex", texArray);
                        accel = SceneAccel(verts.ToArray(), cutStart, once, out accelParts);
                        rts.SetShaderPass("AnyBake");
                        rts.SetAccelerationStructure("_Scene", accel);
                        setBuf = (n, b) => rts.SetBuffer(n, b); setInt = (n, v) => rts.SetInt(n, v); setTex = (n, t) => rts.SetTexture(n, t);
                        setVec = (n, v) => rts.SetVector(n, v);
                        dispatch = w => rts.Dispatch("RayGen", w, w, 1);
                    }
                    if (worker != null)
                    {
                        setBuf = worker.Set; setInt = worker.Set; setTex = worker.Set; setVec = worker.Set; dispatch = worker.Dispatch;
                        begin = worker.Begin; fetch = worker.Fetch;
                    }
#endif
                }
                else
                {
                    nodeBuf.SetData(nodes);
                    cs.SetBuffer(bake, "_Nodes", nodeBuf);
                    setBuf = (n, b) => cs.SetBuffer(bake, n, b); setInt = (n, v) => cs.SetInt(n, v); setTex = (n, t) => cs.SetTexture(bake, n, t);
                    setVec = (n, v) => cs.SetVector(n, v);
                    dispatch = w => cs.Dispatch(bake, (w + 7) / 8, (w + 7) / 8, 1);
                }
                setBuf("_Tris", triBuf); setBuf("_TriUVs", uvBuf); setBuf("_Mats", matBuf); setBuf("_Lights", lightBuf);
                setBuf("_Emit", emitBuf); setInt("_EmitCount", emit.Count);
                setTex("_Tex", texArray); setTex("_SkyCube", hdrpSky ? hdrpSky : cube);
                setVec("_SkyTop", skyTop); setVec("_SkyMid", skyMid); setVec("_SkyBot", skyBot);
                setInt("_UseSkyCube", (skyCube || gradient || hdrpSky || drawnSky) && !(probesOnly && probeNoSky) ? 1 : 0);
                skyBuf = new ComputeBuffer(skyCdf != null ? skyCdf.Length : 1, 4);
                if (skyCdf != null) skyBuf.SetData(skyCdf);
                setBuf("_SkyCdf", skyBuf); setInt("_SkyRes", skyCdf != null && !(probesOnly && probeNoSky) ? cube.width : 0);
                setBuf("_Cookies", cookieBuf); setTex("_CookieTex", cookieArray);
                setBuf("_LightCells", cellBuf); setBuf("_LightIds", idBuf); setVec("_LightGrid", lightGrid);
#if UNITY_6000_0_OR_NEWER
                setInt("_Bounces", s.bounces > 0 ? s.bounces : -1); // Unity 6 keeps the direct light of glowing surfaces with 0 bounces
#else
                setInt("_Bounces", s.bounces);
#endif
                setInt("_Probe", 0); setBuf("_Quota", quotaBuf); setInt("_QuotaWidth", 0); setBuf("_Blocks", blockBuf);
                setVec("_GI", new Vector4(Mathf.Max(0, s.indirectIntensity), 1 / Mathf.Max(1, s.albedoBoost), s.samples / Mathf.Ceil(s.samples / 4f), Mathf.Max(0, s.Format - 1)));
                setVec("_AO", new Vector4(s.ambientOcclusion ? Mathf.Max(1e-4f, s.aoMaxDistance) : 0, 0, 0, 0));

                // Runs `total` samples per texel in GPU passes of up to about 250 ms, timed as they go: Windows resets the GPU (and
                // the editor crashes) when one pass runs over 2 s, and how long a sample takes depends on the scene. The tiles adapt to that, never the
                // number of samples in a pass, which the noise depends on: two bakes of a scene come out the same.
                // After the first one, alone since lamps make it cost many times the next three, a pass is 4 samples: a texel whose path ends goes on with
                // the next one, which keeps the card busy. More when fewer blocks of texels are left (blocks: how many after so many samples).
                bool warm = false;
                // Progress: one unit per lightmap, one for all light probes. Cancel throws, and the finally blocks free the GPU;
                // AnyBake writes nothing before step 8 (only the one-time probe placement may already have run).
                var probesToBake = LightmapSettings.lightProbes;
                float units = (probesOnly ? 0 : atlasCount) + (probesOnly || s.lightProbes && probesToBake && probesToBake.count > 0 ? 1 : 0), unitsDone = 0;
                string label = "";
                double slowest = 0; // GPU pass so far, in ms
                var traceClock = System.Diagnostics.Stopwatch.StartNew();
                string loggedLabel = null;
                float shown = 0;
                string title = "AnyBake: " + Describe(s); // the window behind still shows what was set before a switch from Bakery
                Action<float> report = f =>
                {
                    float p = Mathf.Clamp01((unitsDone + f) / units);
                    WentBack = Mathf.Max(WentBack, shown - p); shown = p;
                    double spent = traceClock.Elapsed.TotalSeconds, left = p > 0.02f ? spent / p - spent : -1;
                    string eta = left < 0 ? "" : left < 60 ? string.Format("  ·  about {0:0} s left", left) : string.Format("  ·  about {0:0} min {1:00} s left", Math.Floor(left / 60), left % 60);
                    if (EditorUtility.DisplayCancelableProgressBar(title, label + eta, p)) throw new OperationCanceledException("AnyBake: bake canceled.");
                    if (CancelNow && atlasCount > 0) throw new OperationCanceledException("AnyBake: bake canceled.");
                    if (label == loggedLabel) return;
                    loggedLabel = label;
                    File.WriteAllText(RunningFile, string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0} ({1}, {2}, {3} triangles, {4}px, slowest GPU pass before {5:0} ms)",
                        label, LastBackend, SystemInfo.graphicsDeviceType, triCount, A, slowest));
                    if (Application.isBatchMode) Debug.Log(string.Format("AnyBake: {0} ({1:0.0} s)", label, spent)); // no progress bar there: each step goes to the log as it starts
                };
                // left: the blocks that still need samples after so many, only those are traced. Null: the whole target.
                Action<RenderTexture, int, Func<int, int>, Action<float>, Func<int, uint[]>> trace = (waitOn, total, blocks, at, left) =>
                {
                    int side = A, tile = Mathf.Min(256, A), n = 1, listed = -1; // the next target may cost far more per sample than the last one
                    if (!warm)
                    {
                        // An empty first pass: the driver compiles the shader then, for seconds, and in Unity 6 the first hardware pass of a session
                        // stops at alpha cutout and transparent surfaces.
                        setInt("_Samples", 0); setInt("_OriginX", 0); setInt("_OriginY", 0);
                        dispatch(1);
                        RenderTexture.active = waitOn; sync.ReadPixels(new Rect(0, 0, 1, 1), 0, 0);
                        warm = true;
                        traceClock.Restart(); // what compiling took says nothing about the time left
                    }
                    for (int done = 0; done < total;)
                    {
                        setInt("_Samples", n);
                        if (left != null)
                        {
                            var list = left(done);
                            if (list.Length != listed) // blocks only leave
                            {
                                listed = list.Length;
                                int row = Mathf.CeilToInt(Mathf.Sqrt(listed)); bool full = tile >= side;
                                side = row * QuotaBlock; if (full && done > 0) tile = side;
                                blockBuf.SetData(list); setBuf("_Blocks", blockBuf); setInt("_BlockCount", listed); setInt("_BlockRow", row);
                            }
                        }
                        double ms = 0, whole = 0; // of the slowest tile, of all of them
                        for (int y = 0; y < side; y += tile)
                            for (int x = 0; x < side; x += tile)
                            {
                                setInt("_OriginX", x); setInt("_OriginY", y);
                                var passClock = System.Diagnostics.Stopwatch.StartNew();
                                dispatch(Mathf.Min(tile, side));
                                RenderTexture.active = waitOn; // reading a texel back waits for the GPU
                                sync.ReadPixels(new Rect(0, 0, 1, 1), 0, 0);
                                ms = Math.Max(ms, passClock.Elapsed.TotalMilliseconds); whole += passClock.Elapsed.TotalMilliseconds; slowest = Math.Max(slowest, ms);
                                if (tile < side) at(done / (float)total);
                            }
                        done += n;
                        at(done / (float)total);
                        int next = Mathf.Min(total - done, done < 4 ? 4 - done : Mathf.Min(2 * Mathf.Max(4, n), 4 * Mathf.Clamp(4096 / Mathf.Max(1, blocks(done)), 1, 16)));
                        ms *= next / (double)n; whole *= next / (double)n; // what the next pass would take
                        n = next;
                        if (whole <= 250) tile = side;
                        else if (ms > 250 && tile > 32) tile = Mathf.Min(tile, Mathf.NextPowerOfTwo(side)) / 2;
                        else if (ms <= 60) tile = Mathf.Min(side, tile * 2);
                    }
                };

                for (int atlas = 0; atlas < (probesOnly ? 0 : atlasCount); atlas++, unitsDone++)
                {
                    if (partial && !receivers.Any(r => r.atlas == atlas)) continue;
                    if (finish != null && sizes[atlas] != A) finish(); // it goes by A
                    A = sizes[atlas]; groups = (A + 7) / 8;
                    if (readback.width != A) { Object.DestroyImmediate(readback); readback = new Texture2D(A, A, TextureFormat.RGBAFloat, false, true); }
                    label = string.Format("Lightmap {0} of {1}", atlas + 1, atlasCount);
                    report(0);
                    RenderTexture pos = NewRT(A), nrm = NewRT(A), accum = NewRT(A), tmp = NewRT(A), direct = NewRT(A), dirAcc = NewRT(A), mask = NewRT(A), occ = NewRT(A);
                    RenderTexture axes = NewRT(s.Format > 2 ? A : 4, 3), tan = NewRT(s.Format == 4 ? A : 4);
                    var targets = new[] { pos, nrm, accum, tmp, direct, dirAcc, mask, occ, axes, tan };
                    held.AddRange(targets);
                    // 5. World position + normal of every lightmap texel.
                    Graphics.SetRenderTarget(s.Format == 4 ? new[] { pos.colorBuffer, nrm.colorBuffer, tan.colorBuffer } : new[] { pos.colorBuffer, nrm.colorBuffer }, pos.depthBuffer);
                    GL.Clear(false, true, Color.clear);
                    foreach (var r in receivers)
                    {
                        if (r.atlas != atlas) continue;
                        bool noUv2 = r.mesh.uv2.Length == 0;
                        if (noUv2) Debug.LogWarning("AnyBake: mesh '" + r.mesh.name + "' has no lightmap UVs (UV2), using UV0. Enable 'Generate Lightmap UVs' on the model.", r.owner);
                        rasterMat.SetFloat("_UseUV0", noUv2 ? 1 : 0);
                        rasterMat.SetFloat("_Flags", r.texelFlags);
                        rasterMat.SetMatrix("_N2W", r.n2w);
                        rasterMat.SetFloat("_Mirror", !r.mesh.HasVertexAttribute(VertexAttribute.Tangent) ? 0 : r.l2w.determinant < 0 ? -1 : 1);
                        // Conservative: draw nudged by half a texel in 8 directions first, so thin triangles that cover no
                        // texel center still get texels; the exact draw comes last and wins wherever it covers.
                        for (int k = 8; k >= 0; k--)
                        {
                            Vector2 o = k == 0 ? Vector2.zero : new Vector2(Mathf.Round(Mathf.Cos(k * Mathf.PI / 4)), Mathf.Round(Mathf.Sin(k * Mathf.PI / 4))) * (0.5f / A);
                            rasterMat.SetVector("_ST", r.st + new Vector4(0, 0, o.x, o.y));
                            rasterMat.SetPass(0);
                            for (int sub = 0; sub < r.mesh.subMeshCount; sub++)
                                Graphics.DrawMeshNow(r.mesh, r.l2w, sub);
                        }
                    }
                    FindOverlaps(receivers, atlas, rasterMat, tmp, readback, overlaps);
                    foreach (var target in new[] { accum, direct, dirAcc, mask, occ }) { Graphics.SetRenderTarget(target); GL.Clear(false, true, Color.clear); }
                    for (int k = 0; k < 3; k++) { Graphics.SetRenderTarget(axes, 0, CubemapFace.Unknown, k); GL.Clear(false, true, Color.clear); }

                    // 6. Path trace.
                    setTex("_Pos", pos); setTex("_Nrm", nrm); setTex("_Accum", accum); setTex("_Direct", direct); setTex("_DirAcc", dirAcc); setTex("_Mask", mask); setTex("_Occ", occ); setTex("_Axes", axes); setTex("_Tan", tan);
                    bool fetched = false, more = s.samples >= 16 && s.samples % 4 == 0; // direct light is weighted for whole groups of 4
                    float even = more ? 0.65f : 1; // of the lightmap's time, before its noisy parts: 254 of the stress test's 398 s
                    begin();
                    trace(accum, s.samples, done => groups * groups / 4, f => report(f * even), null);
                    if (more) fetch("_Accum");
                    // Light that comes through a door left ajar is found by one ray in a hundred: what is still noisy gets more samples.
                    if (more)
                    {
                        RenderTexture.active = accum;
                        readback.ReadPixels(new Rect(0, 0, A, A), 0, 0);
                        int most;
                        var quota = Quota(readback.GetRawTextureData<Vector4>().ToArray(), A, s.samples, ref spare, out most);
                        if (most > s.samples)
                        {
                            label += ", noisy parts";
                            quotaBuf.SetData(quota); setBuf("_Quota", quotaBuf); setInt("_QuotaWidth", (A + QuotaBlock - 1) / QuotaBlock);
                            // Few blocks need the last of these samples: progress goes by the work done, not by the samples.
                            Func<float, double> work = f => quota.Sum(q => Math.Min(Math.Max(0, q - (double)s.samples), f * (most - s.samples)));
                            double all = work(1);
                            trace(accum, most - s.samples, done => quota.Count(q => q > s.samples + done), f => report(even + (1 - even) * (float)(work(f) / all)),
                                done => Enumerable.Range(0, quota.Length).Where(b => quota[b] > s.samples + done).Select(b => (uint)b).ToArray());
                            setInt("_QuotaWidth", 0);
                            fetch(null); fetched = true;
                            int level = cs.FindKernel("Level");
                            cs.SetTexture(level, "_Accum", accum); cs.SetTexture(level, "_Direct", direct); cs.SetTexture(level, "_DirAcc", dirAcc); cs.SetTexture(level, "_Mask", mask); cs.SetTexture(level, "_Occ", occ); cs.SetTexture(level, "_Axes", axes);
                            cs.SetFloat("_Total", s.samples);
                            cs.Dispatch(level, groups, groups, 1);
                        }
                    }
                    if (!fetched) fetch(null);

                    label += ", denoising";
                    report(1);
                    if (finish != null) finish(); // of the lightmap before
                    // 7. Resolve, denoise the noisy part, add exact direct light, dilate.
                    RenderTexture src = accum, dst = tmp;
                    int index = atlas;
                    Color[] first = null;
                    Action<string> pass = kernel =>
                    {
                        int k = cs.FindKernel(kernel);
                        cs.SetTexture(k, "_Src", src); cs.SetTexture(k, "_Dst", dst);
                        cs.Dispatch(k, groups, groups, 1);
                        var swap = src; src = dst; dst = swap;
                    };
                    cs.SetTexture(cs.FindKernel("Resolve"), "_DirectIn", direct); cs.SetFloat("_Total", s.samples);
                    pass("Resolve");
                    float[] pixels = null;
                    denoised = null;
                    if (useOidn)
                    {
                        RenderTexture.active = src;
                        readback.ReadPixels(new Rect(0, 0, A, A), 0, 0);
                        pixels = readback.GetRawTextureData<float>().ToArray();
                        int size = A;
                        denoised = System.Threading.Tasks.Task.Run(() => { string error; return Oidn.Denoise(pixels, size, size, out error) ? null : error ?? "no reason given"; });
                    }
                    finish = () =>
                    {
                        finish = null;
                        if (s.denoise)
                        {
                            bool oidnDone = false;
                            if (denoised != null)
                            {
                                string error = denoised.Result;
                                oidnDone = error == null;
                                if (!oidnDone) { Debug.LogWarning("AnyBake: Open Image Denoise failed (" + error + "), using the built-in filter."); useOidn = false; }
                                else
                                {
                                    var cpu = new Texture2D(A, A, TextureFormat.RGBAFloat, false, true);
                                    cpu.SetPixelData(pixels, 0);
                                    cpu.Apply();
                                    Graphics.Blit(cpu, dst);
                                    Object.DestroyImmediate(cpu);
                                    var swap = src; src = dst; dst = swap;
                                    LastDenoiser = "OIDN";
                                    int smooth = cs.FindKernel("Smooth");
                                    cs.SetTexture(smooth, "_Pos", pos); cs.SetTexture(smooth, "_Nrm", nrm);
                                    pass("Smooth"); pass("Smooth");
                                }
                            }
                            if (!oidnDone)
                            {
                                LastDenoiser = "filter";
                                int filter = cs.FindKernel("Filter");
                                cs.SetTexture(filter, "_Pos", pos); cs.SetTexture(filter, "_Nrm", nrm);
                                foreach (int step in new[] { 1, 2, 4 }) { cs.SetInt("_Step", step); pass("Filter"); }
                            }
                        }
                        // Ambient occlusion gets one pass of the edge-aware filter: applied after the denoiser, its own grain would
                        // stay (7.9% texel to texel next to a cube at 256 samples, 2.1% filtered; wider passes lightened it there by 11%).
                        if (s.ambientOcclusion && s.denoise)
                        {
                            int filter = cs.FindKernel("Filter");
                            var occTmp = NewRT(A);
                            cs.SetTexture(filter, "_Pos", pos); cs.SetTexture(filter, "_Nrm", nrm); cs.SetTexture(filter, "_Src", occ); cs.SetTexture(filter, "_Dst", occTmp);
                            cs.SetInt("_Step", 1);
                            cs.Dispatch(filter, groups, groups, 1);
                            Graphics.Blit(occTmp, occ);
                            occTmp.Release(); Object.DestroyImmediate(occTmp);
                        }
                        int combine = cs.FindKernel("Combine");
                        cs.SetTexture(combine, "_DirectIn", direct); cs.SetTexture(combine, "_Pos", pos); cs.SetTexture(combine, "_OccIn", occ);
                        cs.SetVector("_AOApply", new Vector4(s.ambientOcclusion ? 1 : 0, Mathf.Max(0, s.aoIndirectContribution), Mathf.Max(0, s.aoDirectContribution), 0));
                        cs.SetFloat("_Total", s.samples);
                        pass("Combine");
                        for (int i = 0; i < 8; i++) pass("Dilate");

                        RenderTexture.active = src;
                        readback.ReadPixels(new Rect(0, 0, A, A), 0, 0);
                        rawPx[index] = readback.GetPixels();
                        var joints = FindJoints(nrm, A, receivers, index);
                        FixSeams(rawPx[index], joints, A);
                        int high = heights[index]; // what is saved of the square: nothing lies above
                        Func<Color[], Color[]> saved = all => { if (high < A) Array.Resize(ref all, A * high); return all; };
                        rawPx[index] = saved(rawPx[index]);

                        if (useMask)
                        {
                            src = mask; dst = tmp;
                            int resolve = cs.FindKernel("MaskResolve");
                            cs.SetTexture(resolve, "_DirectIn", direct); cs.SetTexture(resolve, "_Pos", pos);
                            pass("MaskResolve");
                            RenderTexture.active = src;
                            readback.ReadPixels(new Rect(0, 0, A, A), 0, 0);
                            var mtex = new Texture2D(A, high, TextureFormat.RGBA32, false, true);
                            var mpx = DilateMask(readback.GetPixels(), A);
                            FixSeams(mpx, joints, A, 4);
                            mtex.SetPixels(saved(mpx));
                            maskPng[index] = mtex.EncodeToPNG();
                            Object.DestroyImmediate(mtex);
                        }

                        for (int axis = 0; axis < 3 && s.Format > 2; axis++)
                        {
                            // As the direction map below, per axis: the share of the light that comes along it, which RNM multiplies by the finished light.
                            src = accum; dst = tmp;
                            int resolve = cs.FindKernel("AxisResolve"), filter = cs.FindKernel("Filter");
                            cs.SetTexture(resolve, "_AxesIn", axes); cs.SetTexture(resolve, "_DirectIn", direct); cs.SetTexture(resolve, "_Pos", pos); cs.SetInt("_Axis", axis);
                            pass("AxisResolve");
                            if (s.denoise)
                            {
                                cs.SetTexture(filter, "_Pos", pos); cs.SetTexture(filter, "_Nrm", nrm);
                                foreach (int step in new[] { 1, 2, 4 }) { cs.SetInt("_Step", step); pass("Filter"); }
                            }
                            for (int i = 0; i < 8; i++) pass("Dilate");
                            RenderTexture.active = src;
                            readback.ReadPixels(new Rect(0, 0, A, A), 0, 0);
                            var px = readback.GetPixels();
                            if (s.Format == 4)
                            {
                                var light = rawPx[index]; px = saved(px);
                                for (int i = 0; i < px.Length; i++) px[i] = new Color(px[i].r * light[i].r, px[i].g * light[i].g, px[i].b * light[i].b, light[i].a);
                                if (axis == 0) first = px; else axisPx[index * 2 + axis - 1] = px;
                                if (axis == 2) rawPx[index] = first; // the lightmap itself is the first of the three
                                continue;
                            }
                            for (int i = 0; i < px.Length; i++) px[i] = new Color(px[i].r * 0.5f + 0.5f, px[i].g * 0.5f + 0.5f, px[i].b * 0.5f + 0.5f);
                            FixSeams(px, joints, A);
                            var atex = new Texture2D(A, high, TextureFormat.RGB24, false, true);
                            atex.SetPixels(saved(px));
                            axisPng[index * 3 + axis] = atex.EncodeToPNG();
                            Object.DestroyImmediate(atex);
                        }
                        if (s.Format == 1 || s.Format == 2)
                        {
                            // Direction map: average, smooth with the built-in filter (it is cheap and directions vary slowly), encode, dilate.
                            src = dirAcc; dst = tmp;
                            int resolve = cs.FindKernel("DirResolve"), encode = cs.FindKernel("DirEncode"), filter = cs.FindKernel("Filter");
                            cs.SetTexture(resolve, "_DirectIn", direct); cs.SetTexture(resolve, "_Pos", pos);
                            pass("DirResolve");
                            if (s.denoise)
                            {
                                cs.SetTexture(filter, "_Pos", pos); cs.SetTexture(filter, "_Nrm", nrm);
                                foreach (int step in new[] { 1, 2, 4 }) { cs.SetInt("_Step", step); pass("Filter"); }
                            }
                            cs.SetTexture(encode, "_Nrm", nrm); cs.SetInt("_MonoSH", s.monoSH ? 1 : 0);
                            pass("DirEncode");
                            for (int i = 0; i < 8; i++) pass("Dilate");
                            var dtex = new Texture2D(A, high, TextureFormat.RGBA32, false, true);
                            RenderTexture.active = src;
                            readback.ReadPixels(new Rect(0, 0, A, A), 0, 0);
                            var dpx = readback.GetPixels();
                            FixSeams(dpx, joints, A, 4);
                            dtex.SetPixels(saved(dpx));
                            dirPng[index] = dtex.EncodeToPNG();
                            Object.DestroyImmediate(dtex);
                        }
                        RenderTexture.active = prevActive;
                        foreach (var target in targets) { held.Remove(target); target.Release(); Object.DestroyImmediate(target); }
                    };
                    // Two lightmaps' textures at once: not when that would take over an eighth of the video memory.
                    if (16L * 8 * A * A > SystemInfo.graphicsMemorySize * 131072L) finish();
                }
                if (finish != null) finish();
                if (!probesOnly && !partial) Learn(receivers.Sum(r => (double)r.w * r.h), s, rt, traceClock.Elapsed.TotalSeconds);

                A = s.atlasSize;
                // 7b. Light probes: one texel per probe and direction (light arriving from there), one per probe and light
                // (its direct light). Unity's spherical harmonics take each as a small directional light.
                var probeSet = LightmapSettings.lightProbes;
                probeCount = probesOnly ? probeRequest.Length : probeSet && s.lightProbes ? probeSet.count : 0;
                if (probeCount > 0)
                {
                    var pp = probesOnly ? probeRequest : probeSet.positions;
                    var back = new float[pp.Length];
                    var sh = new SphericalHarmonicsL2[pp.Length];
                    var shDirect = new SphericalHarmonicsL2[pp.Length];
                    var dirs = new Vector3[ProbeDirs];
                    for (int k = 0; k < ProbeDirs; k++) // evenly spread (Fibonacci sphere)
                    {
                        float y = 1 - 2 * (k + 0.5f) / ProbeDirs, r = Mathf.Sqrt(1 - y * y), a = k * 2.39996323f;
                        dirs[k] = new Vector3(r * Mathf.Cos(a), y, r * Mathf.Sin(a));
                    }
                    // AddDirectionalLight scales lights its own way: measure it, so that a light of color c gives c * cos on a
                    // surface (17/16 is what nine coefficients make of that at the peak).
                    var unit = new SphericalHarmonicsL2();
                    unit.AddDirectionalLight(Vector3.up, Color.white, 1);
                    var peak = new Color[1];
                    unit.Evaluate(new[] { Vector3.up }, peak);
                    float norm = 17f / 16 / peak[0].r;
                    // The lights that reach each probe. A texel for every light and probe took most of the time with 1500 lamps.
                    var lampAt = bakedLights.Select(l => l.transform.position).ToArray();
                    var lampFrom = bakedLights.Select(l => l.type == LightType.Directional ? -l.transform.forward : Vector3.zero).ToArray();
                    var reach = bakedLights.Select((l, i) => lightData[i * 7].w > 0 ? Mathf.Max(lightData[i * 7 + 1].w, l.range) : float.PositiveInfinity).ToArray();
                    var lamps = new int[pp.Length][];
                    System.Threading.Tasks.Parallel.For(0, pp.Length, i => lamps[i] = Enumerable.Range(0, reach.Length).Where(li => (lampAt[li] - pp[i]).magnitude <= reach[li]).ToArray());
                    if (ProbeDirs + lamps.Max(l => l.Length) > A * A) throw new InvalidOperationException("Atlas too small for light probes with this many lights.");
                    double wanted = lamps.Sum(l => (double)ProbeDirs + l.Length);
                    while (A > 64 && A / 2 * (A / 2) >= wanted) A /= 2; // as few empty texels as possible
                    var at = new int[pp.Length]; // each probe's first texel
                    var posTex = new Texture2D(A, A, TextureFormat.RGBAFloat, false, true);
                    var nrmTex = new Texture2D(A, A, TextureFormat.RGBAFloat, false, true);
                    var read = new Texture2D(A, A, TextureFormat.RGBAFloat, false, true);
                    RenderTexture accum = NewRT(A), direct = NewRT(A), lightDir = NewRT(A), occ = NewRT(A), noOcc = NewRT(4), noAxes = NewRT(4, 3); // one texture bound twice loses one of the two on DX11
                    // Probe occlusion (Shadowmask): per probe, up to 4 (light slot, visibility, channel), as Unity's bake stores it.
                    var occlusion = new List<Vector3>[pp.Length];
                    try
                    {
                        setInt("_Probe", ProbeDirs);
                        setTex("_Pos", posTex); setTex("_Nrm", nrmTex); setTex("_Accum", accum); setTex("_Direct", direct); setTex("_DirAcc", lightDir); setTex("_Mask", occ); setTex("_Occ", noOcc); setTex("_Axes", noAxes); setTex("_Tan", nrmTex); // probes take no ambient occlusion, SH nor RNM: never written
                        label = string.Format("Light probes ({0})", pp.Length);
                        for (int start = 0, end; start < pp.Length; start = end)
                        {
                            int used = 0;
                            for (end = start; end < pp.Length && used + ProbeDirs + lamps[end].Length <= A * A; end++) { at[end] = used; used += ProbeDirs + lamps[end].Length; }
                            report(start / (float)pp.Length);
                            var pos = new Color[A * A]; var nrm = new Color[A * A];
                            System.Threading.Tasks.Parallel.For(start, end, i =>
                            {
                                Vector3 p = pp[i];
                                for (int k = 0; k < ProbeDirs + lamps[i].Length; k++)
                                {
                                    Vector3 d;
                                    int li = k < ProbeDirs ? -1 : lamps[i][k - ProbeDirs];
                                    if (li < 0) d = dirs[k];
                                    else
                                    {
                                        // The axis the light is measured about: toward its centre, for an area light toward its point nearest the
                                        // probe (seen from the side, a big panel's centre is far off where its light comes from). The probe then
                                        // places that light where it came from on average. shortcut: each light enters the probe as one
                                        // direction, so a big panel's light is less spread out than it should be, upgrade by splitting it into parts.
                                        Vector3 c = lampAt[li];
                                        if (lightData[li * 7].w > 2)
                                        {
                                            Vector3 lu = lightData[li * 7 + 4], lv = lightData[li * 7 + 5], q = p - c;
                                            var ab = new Vector2(Vector3.Dot(q, lu) / lu.sqrMagnitude, Vector3.Dot(q, lv) / lv.sqrMagnitude);
                                            ab = lightData[li * 7].w > 3 ? Vector2.ClampMagnitude(ab, 1) : new Vector2(Mathf.Clamp(ab.x, -1, 1), Mathf.Clamp(ab.y, -1, 1));
                                            c += lu * ab.x + lv * ab.y;
                                        }
                                        d = lampFrom[li] != Vector3.zero ? lampFrom[li] : (c - p).normalized;
                                        if (d == Vector3.zero) d = Vector3.up;
                                    }
                                    pos[at[i] + k] = new Color(p.x, p.y, p.z, 1);
                                    nrm[at[i] + k] = new Color(d.x, d.y, d.z, li + 1);
                                }
                            });
                            posTex.SetPixels(pos); posTex.Apply(); nrmTex.SetPixels(nrm); nrmTex.Apply();
                            foreach (var target in new[] { accum, direct, lightDir, occ }) { Graphics.SetRenderTarget(target); GL.Clear(false, true, Color.clear); }
                            float batchStart = start / (float)pp.Length, batchSpan = (end - start) / (float)pp.Length;
                            begin();
                            trace(accum, ProbeSamples, done => used / (QuotaBlock * QuotaBlock), f => report(batchStart + f * batchSpan), null);
                            fetch(null);
                            RenderTexture.active = accum; read.ReadPixels(new Rect(0, 0, A, A), 0, 0);
                            var seen = read.GetPixels();
                            RenderTexture.active = direct; read.ReadPixels(new Rect(0, 0, A, A), 0, 0);
                            var lit = read.GetPixels();
                            RenderTexture.active = occ; read.ReadPixels(new Rect(0, 0, A, A), 0, 0);
                            var vis = read.GetPixels();
                            RenderTexture.active = lightDir; read.ReadPixels(new Rect(0, 0, A, A), 0, 0);
                            var came = read.GetPixels(); // per light slot: the arriving directions, weighted by brightness
                            for (int i = start; i < end; i++)
                                for (int k = 0; k < ProbeDirs + lamps[i].Length; k++)
                                {
                                    int t = at[i] + k;
                                    Vector4 dn = nrm[t];
                                    // 4 / N turns an evenly spread sample into a directional light (a uniform sky bakes to its color).
                                    if (k < ProbeDirs) sh[i].AddDirectionalLight(dn, seen[t], norm * 4 / (ProbeDirs * ProbeSamples));
                                    if (k < ProbeDirs) back[i] += lit[t].a / (ProbeDirs * ProbeSamples); // back-face hits of this direction's first rays
                                    // An area light seen from the side lights the probe mostly from its near part: its average direction.
                                    // How spread out its light is (focus: length of the average direction, 1 = one direction) softens
                                    // it: band 1 scaled by focus (exact), band 2 by focus x (2 focus - 1), exact for a light that looks evenly round.
                                    else if (lit[t].maxColorComponent > 0)
                                    {
                                        var m = new Vector3(came[t].r, came[t].g, came[t].b);
                                        float focus = came[t].a > 0 ? Mathf.Min(m.magnitude / came[t].a, 1) : 1;
                                        var one = new SphericalHarmonicsL2();
                                        one.AddDirectionalLight(came[t].a > 0 && m != Vector3.zero ? m.normalized : (Vector3)dn, lit[t], norm / ProbeSamples);
                                        for (int c = 0; c < 3; c++)
                                            for (int b = 0; b < 9; b++) shDirect[i][c, b] += one[c, b] * (b == 0 ? 1 : b < 4 ? focus : focus * Mathf.Max(0, 2 * focus - 1));
                                    }
                                    if (k < ProbeDirs) continue;
                                    int li = lamps[i][k - ProbeDirs];
                                    var o = outputs[li];
                                    // Unity lists a light only for probes within its range.
                                    if (o.probeOcclusionLightIndex < 0 || (bakedLights[li].type != LightType.Directional && (lampAt[li] - pp[i]).magnitude > bakedLights[li].range)) continue;
                                    if (occlusion[i] == null) occlusion[i] = new List<Vector3>();
                                    occlusion[i].Add(new Vector3(o.probeOcclusionLightIndex, vis[t][o.occlusionMaskChannel] / ProbeSamples, o.occlusionMaskChannel));
                                }
                        }
                        if (probesOnly)
                        {
                            probeResult = sh; probeDirect = shDirect; probeValidity = back;
                            LastProbeOcclusion = occlusion.Select(o =>
                            {
                                var v = Vector4.zero;
                                if (o != null) foreach (var e in o) v[(int)e.z] = Mathf.Max(v[(int)e.z], Mathf.Clamp01(e.y)); // lights sharing a channel do not overlap
                                return v;
                            }).ToArray();
                        }
                        else
                        {
                            // Remove Ringing: LightProbeGroup.dering, on by default.
                            // shortcut: one flag for the whole set (the majority of the groups), upgrade to per group if scenes mix them.
                            var probeGroups = All<LightProbeGroup>().Where(g => g.isActiveAndEnabled).ToArray();
                            bool dering = probeGroups.Count(g => g.dering) * 2 > probeGroups.Length;
                            System.Threading.Tasks.Parallel.For(0, pp.Length, i => sh[i] = dering ? KeepPositive(sh[i] + shDirect[i]) : sh[i] + shDirect[i]);
                            // A probe buried in a wall sees only back faces and bakes black, darkening whatever samples it:
                            // it takes the average of its 4 nearest open probes instead (Unity's legacy probes have no validity).
                            var open = Enumerable.Range(0, pp.Length).Where(i => back[i] <= 0.25f).ToArray();
                            buriedProbes = pp.Length - open.Length;
                            if (open.Length > 0 && buriedProbes > 0)
                            {
                                var fixedSh = (SphericalHarmonicsL2[])sh.Clone();
                                System.Threading.Tasks.Parallel.For(0, pp.Length, i =>
                                {
                                    if (back[i] <= 0.25f) return;
                                    var near = open.OrderBy(j => (pp[j] - pp[i]).sqrMagnitude).Take(4).ToArray();
                                    var avg = new SphericalHarmonicsL2();
                                    foreach (int j in near) avg = avg + sh[j] * (1f / near.Length);
                                    fixedSh[i] = avg;
                                });
                                sh = fixedSh;
                            }
                            probeSet.bakedProbes = sh;
                            // Without Shadowmask lights nothing reads the probes' occlusion, so any left from an earlier bake is harmless.
                            if (occlusionLights > 0)
                            {
                                WriteProbeOcclusion(probeSet, occlusion);
                                // Unity keeps its own copy of the probes' occlusion: re-binding the set refreshes it (measured; a reload does too).
                                LightmapSettings.lightProbes = null; LightmapSettings.lightProbes = probeSet;
                            }
                            EditorUtility.SetDirty(probeSet);
                            if (Lightmapping.lightingDataAsset)
                            {
                                EditorUtility.SetDirty(Lightmapping.lightingDataAsset);
                                AssetDatabase.SaveAssetIfDirty(Lightmapping.lightingDataAsset); // a scripted build may follow at once
                            }
                        }
                    }
                    finally
                    {
                        RenderTexture.active = prevActive;
                        foreach (var o in new Object[] { posTex, nrmTex, read }) Object.DestroyImmediate(o);
                        foreach (var target in new[] { accum, direct, lightDir, occ, noOcc }) { target.Release(); Object.DestroyImmediate(target); }
                        A = s.atlasSize;
                    }
                }
                traced = true;
            }
#if UNITY_2022_1_OR_NEWER
            catch (IOException e) when (worker != null) { throw RtWorker.Broke(e); }
#endif
            finally
            {
                if (denoised != null) try { denoised.Wait(); } catch (AggregateException) { } // after a cancel: nothing may go on behind the editor's back
                RenderTexture.active = prevActive;
                foreach (var target in held) { target.Release(); Object.DestroyImmediate(target); }
                EditorUtility.ClearProgressBar();
                File.Delete(RunningFile);
                if (!traced) foreach (var t in volumeTex.SelectMany(t => t)) Object.DestroyImmediate(t);
                if (!probesOnly) CloseWorker(); // its video memory
                if (nodeBuf != null) nodeBuf.Release();
                if (skyBuf != null) skyBuf.Release();
                triBuf.Release(); uvBuf.Release(); matBuf.Release(); lightBuf.Release(); emitBuf.Release(); cellBuf.Release(); idBuf.Release(); cookieBuf.Release(); quotaBuf.Release(); blockBuf.Release();
                texArray.Release(); cube.Release(); cookieArray.Release();
#if UNITY_2022_1_OR_NEWER
                if (accel != null) accel.Dispose();
#endif
                foreach (var o in new Object[] { rasterMat, texArray, cube, cookieArray, sync, readback }.Concat(accelParts).Concat(temp)) if (o) Object.DestroyImmediate(o);
            }

            if (probesOnly) return null;
            if (partial)
            {
                SaveSelected(OutputFolder(scene), receivers, sizes, heights, rawPx, dirPng, maskPng, axisPng, axisPx);
                foreach (var store in Stores()) store.Apply();
                LastSummary = string.Format("{0} selected object(s) in {1:0.0}s, the rest kept ({2}, denoiser: {3})", receivers.Count, clock.Elapsed.TotalSeconds, LastBackend, LastDenoiser);
                Debug.Log("AnyBake: " + LastSummary);
                if (Baked != null) Baked();
                return null;
            }

            // 8. Save, import as lightmaps, bind to the scene.
            string outDir = OutputFolder(scene);
            Directory.CreateDirectory(outDir);
            if (!AssetDatabase.IsValidFolder(outDir)) AssetDatabase.ImportAsset(outDir);
            var sharing = lightmaps ? OtherUsers(outDir, OpenScenes()) : new string[0];
            if (sharing.Length > 0) Debug.LogWarning("AnyBake: this bake replaces lightmaps that other scenes also use: bake them again (" + string.Join(", ", sharing) + ").");
            // Each volume keeps its own files, which materials may hold.
            var volumePaths = new Dictionary<AnyBakeVolume, string>();
            foreach (var v in volumes)
            {
                string f = v.bakedTexture0 ? AssetDatabase.GetAssetPath(v.bakedTexture0) : "";
                if (f.StartsWith(outDir + "/Volume-") && f.EndsWith("-0.asset") && !volumePaths.ContainsValue(f.Substring(0, f.Length - 8))) volumePaths[v] = f.Substring(0, f.Length - 8);
            }
            for (int i = 0; i < volumes.Length; i++)
            {
                var v = volumes[i];
                // A file no volume of this bake has may be a disabled volume's.
                for (int n = 0; !volumePaths.ContainsKey(v); n++) if (!volumePaths.ContainsValue(outDir + "/Volume-" + n) && !File.Exists(outDir + "/Volume-" + n + "-0.asset")) volumePaths[v] = outDir + "/Volume-" + n;
                SaveVolume(v, volumeTex[i], volumePaths[v]);
            }
            if (saveLightVolumes != null) saveLightVolumes();
            voxels += volumeTex.Sum(t => t[0].width * t[0].height * t[0].depth);
            if (!lightmaps)
            {
                // The probes store Shadowmask lights by number, and this bake numbered them anew.
                foreach (var store in Stores())
                {
                    for (int i = 0; i < store.lights.Length; i++)
                    {
                        int at = bakedLights.IndexOf(store.lights[i]);
                        store.lightOutputs[i].w = at >= 0 ? outputs[at].probeOcclusionLightIndex : -1;
                    }
                    if (States(store.gameObject.scene).Length > 0) SaveProbes(store, OutputFolder(scene));
                    store.Apply();
                    EditorSceneManager.MarkSceneDirty(store.gameObject.scene);
                }
                LastSummary = string.Format("{0} light probes in {1:0.0}s, lightmaps kept ({2})", probeCount + voxels, clock.Elapsed.TotalSeconds, LastBackend);
                Debug.Log("AnyBake: " + LastSummary);
                if (Baked != null) Baked();
                return null;
            }
            // A smaller bake than the last one leaves its extra lightmaps and reflection probe textures behind: remove them
            // (in one go: one by one, 52 probe textures took 4 s). The others are overwritten, keeping their GUIDs.
            var reflection = BakedReflectionProbes();
            var stale = new List<string>();
            foreach (var old in Directory.GetFiles(outDir))
            {
                string f = Path.GetFileNameWithoutExtension(old), num = new string(f.SkipWhile(c => !char.IsDigit(c)).TakeWhile(char.IsDigit).ToArray());
                int n;
                if (!old.EndsWith(".meta") && int.TryParse(num, out n) && ((f.StartsWith("Lightmap-") || f.StartsWith("Shadowmask-"))
                    && (n >= atlasCount || (f.EndsWith("_dir") && s.Format != 1 && s.Format != 2) || (s.Format != 3 && ShFiles.Any(old.EndsWith)) || (s.Format != 4 && RnmFiles.Any(old.EndsWith)) || (f.StartsWith("Shadowmask-") && !useMask)) || f.StartsWith("ReflectionProbe-") && n >= reflection.Length))
                    stale.Add(outDir + "/" + Path.GetFileName(old));
            }
            var failed = new List<string>();
            if (stale.Count > 0) AssetDatabase.DeleteAssets(stale.ToArray(), failed);
            var raw = new Texture2D[keepRaw ? atlasCount : 0];
            var maps = new Texture2D[atlasCount];
            var dirMaps = new Texture2D[s.Format == 1 || s.Format == 2 ? atlasCount : 0];
            var axisMaps = new Texture2D[Math.Max(axisPng.Length, axisPx.Length)];
            var compression = s.compression == LightmapCompression.None ? TextureImporterCompression.Uncompressed
                : s.compression == LightmapCompression.HighQuality ? TextureImporterCompression.CompressedHQ
                : s.compression == LightmapCompression.LowQuality ? TextureImporterCompression.CompressedLQ : TextureImporterCompression.Compressed;
            // Normal Quality keeps four shades per block of 4 x 4 texels of a direction map: bands around lamps, seen by every shader that reads the direction.
            var fine = compression == TextureImporterCompression.Compressed ? TextureImporterCompression.CompressedHQ : compression;
            Action<TextureImporter> asLightmap = imp =>
            {
                imp.textureType = TextureImporterType.Lightmap;
                imp.wrapMode = TextureWrapMode.Clamp;
                imp.textureCompression = compression;
            };
            var masks = new Texture2D[useMask ? atlasCount : 0];
            var exr = new byte[atlasCount][];
            float limit = EncodingLimit(EditorUserBuildSettings.activeBuildTarget);
            var clipped = new int[atlasCount]; var filled = new int[atlasCount];
            System.Threading.Tasks.Parallel.For(0, atlasCount, i => { foreach (var c in rawPx[i]) if (c.maxColorComponent > 0) { filled[i]++; if (c.maxColorComponent > limit) clipped[i]++; } });
            if (clipped.Sum() > filled.Sum() * 0.001f)
                Debug.LogWarning(string.Format("AnyBake: {0:0.0}% of the lightmaps is brighter than {1:0.0}, the most the Lightmap Encoding of {2} keeps: it will look flat and too dark there. Raise Lightmap Encoding in Project Settings > Player > Other Settings, or dim the lights.",
                    100f * clipped.Sum() / filled.Sum(), limit, EditorUserBuildSettings.activeBuildTarget));
            System.Threading.Tasks.Parallel.For(0, atlasCount, i => exr[i] = ImageConversion.EncodeArrayToEXR(rawPx[i], UnityEngine.Experimental.Rendering.GraphicsFormat.R32G32B32A32_SFloat, (uint)sizes[i], (uint)heights[i], 0, Texture2D.EXRFlags.CompressZIP));
            for (int i = 0; i < atlasCount; i++)
            {
                string path = outDir + "/Lightmap-" + i + ".exr";
                if (keepRaw)
                {
                    raw[i] = new Texture2D(sizes[i], heights[i], TextureFormat.RGBAFloat, false, true);
                    raw[i].SetPixels(rawPx[i]);
                }
                rawPx[i] = null;
                File.WriteAllBytes(path, exr[i]);
                exr[i] = null;
                maps[i] = ImportTexture(path, asLightmap);
                if (useMask)
                {
                    path = outDir + "/Shadowmask-" + i + ".png";
                    File.WriteAllBytes(path, maskPng[i]);
                    masks[i] = ImportTexture(path, imp => { imp.textureType = TextureImporterType.Shadowmask; imp.sRGBTexture = false; imp.wrapMode = TextureWrapMode.Clamp; imp.textureCompression = compression; });
                }
                for (int k = 0; k < 3 && s.Format == 3; k++)
                {
                    path = outDir + "/Lightmap-" + i + ShFiles[k];
                    File.WriteAllBytes(path, axisPng[i * 3 + k]);
                    axisMaps[i * 3 + k] = ImportTexture(path, imp => { imp.sRGBTexture = false; imp.wrapMode = TextureWrapMode.Clamp; imp.textureCompression = s.compression == LightmapCompression.None ? compression : TextureImporterCompression.CompressedHQ; });
                }
                for (int k = 0; k < 2 && s.Format == 4; k++)
                {
                    path = outDir + "/Lightmap-" + i + RnmFiles[k];
                    File.WriteAllBytes(path, ImageConversion.EncodeArrayToEXR(axisPx[i * 2 + k], GraphicsFormat.R32G32B32A32_SFloat, (uint)sizes[i], (uint)heights[i], 0, Texture2D.EXRFlags.CompressZIP));
                    axisPx[i * 2 + k] = null;
                    axisMaps[i * 2 + k] = ImportTexture(path, asLightmap);
                }
                if (dirMaps.Length == 0) continue;
                path = outDir + "/Lightmap-" + i + "_dir.png";
                File.WriteAllBytes(path, dirPng[i]);
                dirMaps[i] = ImportTexture(path, imp => { imp.textureType = TextureImporterType.DirectionalLightmap; imp.wrapMode = TextureWrapMode.Clamp; imp.textureCompression = fine; });
            }

            foreach (var r in receivers) { float stretch = sizes[r.atlas] / (float)heights[r.atlas]; r.st.y *= stretch; r.st.w *= stretch; } // from parts of the square to parts of what was saved
            // Prefabs that bring their own lighting get this bake's here.
            foreach (var p in All<AnyBakeStorage>()) if (p.kind == AnyBakeStorage.Kind.Prefab && p.enabled) { p.enabled = false; PrefabUtility.RecordPrefabInstancePropertyModifications(p); }
            // One storage per open scene, since a scene cannot keep references to another's objects. They share the lightmaps.
            var bound = new HashSet<Component>(receivers.Select(r => r.owner));
            // Renderers left without a lightmap must not keep an index from an earlier bake: it would point at one of these lightmaps.
            foreach (var src in sources) if (!bound.Contains(src.owner) && src.owner is Renderer) ((Renderer)src.owner).lightmapIndex = -1;
            foreach (var old in Stores())
            {
                foreach (var r in old.renderers) if (r && !bound.Contains(r)) r.lightmapIndex = -1;
                foreach (var t in old.terrains) if (t && !bound.Contains(t)) t.lightmapIndex = -1;
                foreach (var l in old.lights) if (l && !bakedLights.Contains(l)) Unbake(l); // also those on inactive objects
            }
            foreach (var l in All<Light>()) if (l.bakingOutput.isBaked && !bakedLights.Contains(l)) Unbake(l); // baked last time, realtime now
            var bakedScenes = receivers.Select(r => r.owner.gameObject.scene).Concat(bakedLights.Select(l => l.gameObject.scene)).Concat(reflection.Select(p => p.gameObject.scene)).Concat(new[] { scene }).Distinct().ToArray();
            foreach (var old in Stores()) if (!bakedScenes.Contains(old.gameObject.scene)) { EditorSceneManager.MarkSceneDirty(old.gameObject.scene); Object.DestroyImmediate(old.gameObject); }
            foreach (var sc in bakedScenes) foreach (var extra in Stores().Where(x => x.gameObject.scene == sc).Skip(1).ToArray()) Object.DestroyImmediate(extra.gameObject); // merged scenes bring one each
            LightmapSettings.lightmaps = new LightmapData[0]; // the bake covers every loaded scene: drop the lightmaps of earlier bakes
            foreach (var sc in bakedScenes)
            {
                var store = Stores().FirstOrDefault(x => x.gameObject.scene == sc);
                if (!store)
                {
                    var go = new GameObject("AnyBake Storage");
                    UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(go, sc);
                    store = go.AddComponent<AnyBakeStorage>();
                }
                var kept = Enumerable.Range(0, maps.Length).Where(i => !s.splitByScene || receivers.Any(r => r.atlas == i && r.owner.gameObject.scene == sc)).ToArray();
                Func<Texture2D[], Texture2D[]> keep = all => kept.SelectMany(i => all.Skip(i * (all.Length / maps.Length)).Take(all.Length / maps.Length)).ToArray(); // SH and RNM have several per lightmap
                store.lightmaps = keep(maps);
                store.directions = keep(dirMaps);
                store.harmonics = keep(axisMaps);
                store.shadowMasks = keep(masks);
                var meshes = receivers.Where(r => r.owner is Renderer && r.owner.gameObject.scene == sc).ToList();
                var terrains = receivers.Where(r => r.owner is Terrain && r.owner.gameObject.scene == sc).ToList();
                store.renderers = meshes.Select(r => (Renderer)r.owner).ToArray();
                store.indices = meshes.Select(r => Array.IndexOf(kept, r.atlas)).ToArray();
                store.scaleOffsets = meshes.Select(r => r.st).ToArray();
                store.terrains = terrains.Select(r => (Terrain)r.owner).ToArray();
                store.terrainIndices = terrains.Select(r => Array.IndexOf(kept, r.atlas)).ToArray();
                store.terrainScaleOffsets = terrains.Select(r => r.st).ToArray();
                // Tells Unity what is baked, so it is not also applied in realtime, and which shadowmask channel each light reads.
                var own = Enumerable.Range(0, bakedLights.Count).Where(i => bakedLights[i].gameObject.scene == sc).ToArray();
                store.lights = own.Select(i => bakedLights[i]).ToArray();
                store.lightOutputs = own.Select(i => outputs[i]).Select(o => new Vector4((int)o.lightmapBakeType, (int)o.mixedLightingMode, o.occlusionMaskChannel, o.probeOcclusionLightIndex)).ToArray();
                store.settings = JsonUtility.ToJson(s);
                store.volumes = volumes.Where(v => v.gameObject.scene == sc).ToArray();
                store.volumeTextures = store.volumes.SelectMany(v => new[] { v.bakedTexture0, v.bakedTexture1, v.bakedTexture2 }).ToArray();
                if (States(sc).Length > 0) SaveProbes(store, outDir);
                store.Apply();
                EditorSceneManager.MarkSceneDirty(sc);
            }
            if (lightmaps) BakeryImport.TellFormat(receivers.Select(r => r.owner).OfType<Renderer>(), s.Format);
            RenderReflectionProbes(reflection, outDir);

            if (BakesOnLoad) Debug.LogWarning("AnyBake: Unity is set to bake this scene when it opens and will drop these lightmaps. Turn it off in the AnyBake window, or set Lightmapping.bakeOnSceneLoad to Never.");
            int tail = atlasCount - 1;
            string sizeText = sizes.Take(sizes.Length - 1).Any(x => x < A) ? A + "px or less" : A + "px" + (tail < 0 || heights[tail] == A ? "" : " (the last one " + sizes[tail] + (heights[tail] < sizes[tail] ? " x " + heights[tail] : "") + "px)");
            LastSummary = string.Format("{0} lightmap(s) of {1}, {2} light probes in {3:0.0}s ({4}, denoiser: {5})",
                atlasCount, sizeText, probeCount + voxels, clock.Elapsed.TotalSeconds, LastBackend, LastDenoiser);
            Debug.Log(string.Format("AnyBake: {0} triangles ({11} alpha cutout), {1} renderers, {2} lightmap(s) of {3}, {10} light probes ({12} inside geometry, filled from neighbours), {4} samples, {5} bounces in {6:0.00}s on {7} ({8}, denoiser: {9})",
                triCount, receivers.Count, atlasCount, sizeText, s.samples, s.bounces, clock.Elapsed.TotalSeconds, SystemInfo.graphicsDeviceName, LastBackend, LastDenoiser, probeCount, triCount - cutStart, buriedProbes));
            if (s.Format > 2)
            {
                int blind = BakeryImport.NotReading(receivers.Select(r => r.owner).OfType<Renderer>(), s.Format);
                if (blind > 0) Debug.LogWarning("AnyBake: " + blind + " lightmapped material(s) are not set to read " + (s.Format == 3 ? "SH" : "RNM") + " lightmaps and will not look right. Turn it on in each, or bake with Directional set to MonoSH or Dominant Direction.");
                if (BakeryImport.VRChat) Debug.LogWarning("AnyBake: VRChat removes the script that binds SH and RNM lightmaps: set Directional to MonoSH for this world.");
            }
            LastOverlaps = overlaps.OrderByDescending(o => o.share).Select(o => o.owner).ToArray();
            if (overlaps.Count > 0)
                Debug.LogWarning(string.Format("AnyBake: the lightmap UVs of {0} object(s) overlap, so light and shadows of one part show on another. Turn on Generate Lightmap UVs on their models, or unwrap them again. Worst: {1}.",
                    overlaps.Count, string.Join(", ", overlaps.OrderByDescending(o => o.share).Take(5).Select(o => string.Format("{0} {1:0}%", o.owner.name, 100 * o.share)).ToArray())), LastOverlaps[0]);
            if (atlasCount > 0)
            {
                double area = sizes.Select((n, i) => (double)n * heights[i]).Sum(), used = receivers.Sum(r => (double)r.shape.count);
                Debug.Log(string.Format("AnyBake: the lightmaps take {0:0.0} MB in {1} builds, {2:0}% of their surface is used. Biggest: {3}. Lower Scale In Lightmap on what matters least to save memory.",
                    maps.Concat(dirMaps).Concat(axisMaps).Concat(masks).Sum(t => TextureBytes(t)) / 1048576, EditorUserBuildSettings.activeBuildTarget, 100 * used / area,
                    string.Join(", ", receivers.OrderByDescending(r => r.shape.count).Take(5).Select(r => string.Format("{0} {1:0.0}%", r.owner.name, 100 * (double)r.shape.count / area)).ToArray())));
            }
            if (Baked != null) Baked();
            return raw;
        }

        // Unity has no API for the probes' Shadowmask occlusion: it is written where Unity's bake keeps it, in the serialized
        // probe set (per probe 4 slots of light index, visibility and shadowmask channel; -1 for an empty slot). Through
        // the object's JSON: setting the values one SerializedProperty at a time is quadratic (44 s for 8000 probes, measured).
        static void WriteProbeOcclusion(LightProbes set, List<Vector3>[] occlusion)
        {
            string json = EditorJsonUtility.ToJson(set);
            const string key = "\"m_BakedLightOcclusion\":[";
            int start = json.IndexOf(key, StringComparison.Ordinal), end = start + key.Length;
            if (start < 0) { Debug.LogWarning("AnyBake: this Unity version stores light probe occlusion differently; moving objects get no Shadowmask shadows from probes."); return; }
            for (int depth = 1; depth > 0; end++) depth += json[end] == '[' ? 1 : json[end] == ']' ? -1 : 0; // only nested arrays and numbers inside
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            var sb = new System.Text.StringBuilder(json.Length + occlusion.Length * 140);
            sb.Append(json, 0, start + key.Length);
            for (int i = 0; i < occlusion.Length; i++)
            {
                var slots = new Vector3[4];
                for (int k = 0; k < 4; k++) slots[k] = occlusion[i] != null && k < occlusion[i].Count ? occlusion[i][k] : new Vector3(-1, 0, -1);
                if (i > 0) sb.Append(',');
                sb.Append("{\"m_ProbeOcclusionLightIndex\":[").Append(string.Join(",", slots.Select(v => ((int)v.x).ToString(inv))))
                  .Append("],\"m_Occlusion\":[").Append(string.Join(",", slots.Select(v => Mathf.Clamp01(v.y).ToString("R", inv))))
                  .Append("],\"m_OcclusionMaskChannel\":[").Append(string.Join(",", slots.Select(v => ((int)v.z).ToString(inv)))).Append("]}");
            }
            sb.Append(json, end - 1, json.Length - (end - 1)); // from the array's closing bracket on
            EditorJsonUtility.FromJsonOverwrite(sb.ToString(), set);
        }

        // Probes at the volume's voxel centers, stored as Bakery Volumes store them: L1 spherical harmonics in three half4
        // 3D textures, (L0.rgb, L1z.r) (L1x.rgb, L1z.g) (L1y.rgb, L1z.b), read by shaders as L0 + dot(normal, L1).
        // shortcut: a second scene setup for the volume probes (a few seconds on big scenes), upgrade by tracing them with the lightmaps.
        static Texture3D[] TraceVolume(BakeSettings s, AnyBakeVolume v)
        {
            var res = v.resolution;
            var b = v.bounds; var turn = v.turn;
            int n = res.x * res.y * res.z;
            var pos = new Vector3[n];
            for (int z = 0, i = 0; z < res.z; z++)
                for (int y = 0; y < res.y; y++)
                    for (int x = 0; x < res.x; x++, i++)
                        pos[i] = b.center + turn * Vector3.Scale(b.size, new Vector3((x + 0.5f) / res.x - 0.5f, (y + 0.5f) / res.y - 0.5f, (z + 0.5f) / res.z - 0.5f));
            SphericalHarmonicsL2[] direct;
            float[] validity;
            var sh = BakeProbesAt(s, pos, out direct, out validity);
            // The value a shader reads along each axis: L1 from opposite sides, L0 as the mean of all six (band 2 cancels).
            var axes = new[] { Vector3.right, Vector3.left, Vector3.up, Vector3.down, Vector3.forward, Vector3.back };
            var e = new Color[6];
            var l0 = new Color[n]; var lx = new Color[n]; var ly = new Color[n]; var lz = new Color[n];
            for (int i = 0; i < n; i++)
            {
                (sh[i] + direct[i]).Evaluate(axes, e);
                l0[i] = (e[0] + e[1] + e[2] + e[3] + e[4] + e[5]) / 6;
                lx[i] = (e[0] - e[1]) / 2; ly[i] = (e[2] - e[3]) / 2; lz[i] = (e[4] - e[5]) / 2;
            }
            // Voxels buried in geometry would leak darkness into the open: they take their open neighbours' average.
            var ok = validity.Select(x => x <= 0.25f).ToArray();
            int[] steps = { -1, 1, -res.x, res.x, -res.x * res.y, res.x * res.y };
            for (int pass = 0; pass < 16 && ok.Any(o => !o); pass++)
            {
                var now = (bool[])ok.Clone();
                for (int i = 0; i < n; i++)
                {
                    if (ok[i]) continue;
                    int x = i % res.x, y = i / res.x % res.y, z = i / (res.x * res.y), cnt = 0;
                    Color a0 = Color.clear, ax = Color.clear, ay = Color.clear, az = Color.clear;
                    for (int k = 0; k < 6; k++)
                    {
                        if ((k == 0 && x == 0) || (k == 1 && x == res.x - 1) || (k == 2 && y == 0) || (k == 3 && y == res.y - 1)
                            || (k == 4 && z == 0) || (k == 5 && z == res.z - 1)) continue;
                        int j = i + steps[k];
                        if (!ok[j]) continue;
                        a0 += l0[j]; ax += lx[j]; ay += ly[j]; az += lz[j]; cnt++;
                    }
                    if (cnt == 0) continue;
                    l0[i] = a0 / cnt; lx[i] = ax / cnt; ly[i] = ay / cnt; lz[i] = az / cnt;
                    now[i] = true;
                }
                ok = now;
            }
            var tex = new Texture3D[3];
            for (int t = 0; t < 3; t++)
            {
                var px = new Color[n];
                for (int i = 0; i < n; i++)
                {
                    var c = t == 0 ? l0[i] : t == 1 ? lx[i] : ly[i];
                    px[i] = new Color(c.r, c.g, c.b, t == 0 ? lz[i].r : t == 1 ? lz[i].g : lz[i].b);
                }
                tex[t] = new Texture3D(res.x, res.y, res.z, TextureFormat.RGBAHalf, false) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
                tex[t].SetPixels(px);
                tex[t].Apply(false);
            }
            return tex;
        }

        static void SaveVolume(AnyBakeVolume v, Texture3D[] tex, string path)
        {
            for (int t = 0; t < 3; t++)
            {
                string file = path + "-" + t + ".asset";
                // Rewritten in place: materials that hold the volume (AssignVolumeToMaterials) keep pointing at it.
                var old = AssetDatabase.LoadAssetAtPath<Texture3D>(file);
                if (old) { EditorUtility.CopySerialized(tex[t], old); Object.DestroyImmediate(tex[t]); tex[t] = old; EditorUtility.SetDirty(old); }
                else { AssetDatabase.DeleteAsset(file); AssetDatabase.CreateAsset(tex[t], file); }
            }
            var before = v.bakedTexture0; // Bakery's, the first time after a switch
            v.bakedTexture0 = tex[0]; v.bakedTexture1 = tex[1]; v.bakedTexture2 = tex[2];
            EditorUtility.SetDirty(v);
            PrefabUtility.RecordPrefabInstancePropertyModifications(v);
            foreach (var t in tex) AssetDatabase.SaveAssetIfDirty(t);
            v.Apply();
            AssignVolumeToMaterials(v, true, before); // materials already bound follow a moved or resized volume
        }

        // Writes a volume's textures and box into the materials of the renderers it lights, as Bakery's shader does with
        // "Assign volume". The binding then lives in the materials, so it works where scripts are stripped (VRChat worlds).
        // onlyBound: only materials that already hold this volume. Returns the number of materials written.
        // shortcut: a material shared by renderers in two local volumes takes the last one, upgrade with per-volume material copies.
        public static int AssignVolumeToMaterials(AnyBakeVolume v, bool onlyBound, Texture before = null)
        {
            if (!v.bakedTexture0) return 0;
            var b = v.bounds;
            var seen = new HashSet<Material>();
            int n = 0;
            foreach (var r in All<Renderer>())
            {
                if (!v.isGlobal && !v.Contains(r.bounds.center)) continue;
                foreach (var m in r.sharedMaterials)
                {
                    if (!m || !m.HasProperty("_Volume0") || !seen.Add(m)) continue;
                    if (onlyBound && m.GetTexture("_Volume0") != v.bakedTexture0 && (!before || m.GetTexture("_Volume0") != before)) continue;
                    Undo.RecordObject(m, "Assign AnyBake Volume");
                    m.SetTexture("_Volume0", v.bakedTexture0); m.SetTexture("_Volume1", v.bakedTexture1); m.SetTexture("_Volume2", v.bakedTexture2);
                    m.SetVector("_VolumeMin", v.corner);
                    if (v.rotateAroundY && !m.HasProperty("_VolumeRY") && !m.HasProperty("_BAKERY_VOLROTATIONY")) Debug.LogWarning("AnyBake: the shader of '" + m.name + "' has no property for a turned volume (_VolumeRY, a Vector) and will read it as if it were not turned.", m);
                    if (m.HasProperty("_VolumeRY")) m.SetVector("_VolumeRY", v.sinCos);
                    m.SetVector("_VolumeInvSize", new Vector3(1 / b.size.x, 1 / b.size.y, 1 / b.size.z));
                    if (m.HasProperty("_BAKERY_VOLUME")) { m.SetFloat("_BAKERY_VOLUME", 1); m.EnableKeyword("BAKERY_VOLUME"); } // Bakery's own shader toggle
                    if (m.HasProperty("_BAKERY_VOLROTATIONY")) { m.SetFloat("_BAKERY_VOLROTATIONY", v.rotateAroundY ? 1 : 0); if (v.rotateAroundY) m.EnableKeyword("BAKERY_VOLROTATIONY"); else m.DisableKeyword("BAKERY_VOLROTATIONY"); }
                    EditorUtility.SetDirty(m);
                    n++;
                }
            }
            return n;
        }
    }
}
