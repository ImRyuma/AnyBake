using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AnyBake
{
    // IES files (LM-63) hold how strongly a real lamp shines in each direction. Turned into a cubemap cookie for a point light, which every
    // pipeline shows in realtime and AnyBake bakes. The strongest direction is 1: the light's own intensity sets how bright it is.
    public static class IesCookie
    {
        const string MenuPath = "Assets/Create/AnyBake/Light Cookie From IES File";

        internal class Profile
        {
            public float[] down, around; // angles in degrees: from straight down (0) to straight up (180), and around the lamp
            public float[] candela;      // for each angle around, one per angle down

            // Share of the strongest direction, for a direction with y up; the angle around starts at +z and turns towards +x.
            public float At(Vector3 d)
            {
                float v = Vector3.Angle(Vector3.down, d), h = Mathf.Repeat(Mathf.Atan2(d.x, d.z) * Mathf.Rad2Deg, 360);
                if (v < down[0] - 0.01f || v > down[down.Length - 1] + 0.01f) return 0; // nothing measured there: no light
                // Only a half or a quarter of the turn is written for a symmetric lamp.
                float first = around[0], last = around[around.Length - 1];
                if (first == 90) h = h < 90 ? 180 - h : h > 270 ? 540 - h : h;
                else if (last <= 180 && h > 180) h = 360 - h;
                if (last == 90 && h > 90) h = 180 - h;
                float fv, fh;
                int a = Find(down, v, out fv), b = Find(around, h, out fh), n = down.Length;
                int a1 = Mathf.Min(a + 1, n - 1), b1 = Mathf.Min(b + 1, around.Length - 1);
                return Mathf.Lerp(Mathf.Lerp(candela[b * n + a], candela[b * n + a1], fv), Mathf.Lerp(candela[b1 * n + a], candela[b1 * n + a1], fv), fh);
            }
            static int Find(float[] angles, float x, out float part)
            {
                int i = 0;
                while (i < angles.Length - 2 && angles[i + 1] <= x) i++;
                part = angles.Length < 2 ? 0 : Mathf.Clamp01((x - angles[i]) / Mathf.Max(angles[i + 1] - angles[i], 1e-6f));
                return i;
            }
        }

        internal static Profile Read(string text)
        {
            var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            int tilt = Array.FindIndex(lines, l => l.TrimStart().StartsWith("TILT", StringComparison.OrdinalIgnoreCase));
            if (tilt < 0) throw new FormatException("not an IES file (no TILT line)");
            var n = new Queue<float>();
            foreach (var word in lines.Skip(tilt + 1).SelectMany(l => l.Split(new[] { ' ', '\t', ',' }, StringSplitOptions.RemoveEmptyEntries)))
            {
                float x;
                if (!float.TryParse(word, NumberStyles.Float, CultureInfo.InvariantCulture, out x) || float.IsNaN(x) || float.IsInfinity(x)) throw new FormatException("'" + word + "' is not a number");
                n.Enqueue(x);
            }
            Func<float> next = () => { if (n.Count == 0) throw new FormatException("the file ends too early"); return n.Dequeue(); };
            Func<int, float[]> many = count => { if (count > n.Count) throw new FormatException("the file ends too early"); return Enumerable.Range(0, count).Select(i => n.Dequeue()).ToArray(); };
            if (lines[tilt].Split('=').Last().Trim().Equals("INCLUDE", StringComparison.OrdinalIgnoreCase))
            {
                next(); // how the lamp sits: tilting it does not change the shape kept here
                int pairs = (int)next();
                many(Mathf.Clamp(pairs, 0, 1 << 20) * 2);
            }
            many(3); // lamps, lumens, multiplier: they only scale the light
            int v = (int)next(), h = (int)next(), type = (int)next();
            many(4 + 3); // units, size of the lamp, ballast, version, watts
            if (v < 1 || h < 1 || (long)v * h > 1 << 22) throw new FormatException(v + " x " + h + " angles");
            if (type != 1) throw new FormatException("its angles are of type " + (type == 2 ? "B" : type == 3 ? "A" : type.ToString()) + ", only type C is read");
            var p = new Profile { down = many(v), around = many(h), candela = many(v * h) };
            if (!Rising(p.down) || !Rising(p.around)) throw new FormatException("its angles are not in order");
            float most = p.candela.Max();
            if (most <= 0) throw new FormatException("it holds no light");
            for (int i = 0; i < p.candela.Length; i++) p.candela[i] = Mathf.Max(p.candela[i], 0) / most;
            return p;
        }
        static bool Rising(float[] a) { for (int i = 1; i < a.Length; i++) if (a[i] <= a[i - 1]) return false; return true; }

        // forward: the lamp shines along the light's blue axis instead of down.
        internal static Cubemap Draw(Profile p, bool forward, int size = 128)
        {
            var cube = new Cubemap(size, TextureFormat.RGBA32, true) { wrapMode = TextureWrapMode.Clamp };
            var px = new Color[size * size];
            for (int f = 0; f < 6; f++)
            {
                for (int y = 0; y < size; y++)
                    for (int x = 0; x < size; x++)
                    {
                        float s = (x + 0.5f) / size * 2 - 1, t = (y + 0.5f) / size * 2 - 1; // rows from the top
                        Vector3 d = f == 0 ? new Vector3(1, -t, -s) : f == 1 ? new Vector3(-1, -t, s) : f == 2 ? new Vector3(s, 1, t) : f == 3 ? new Vector3(s, -1, -t) : f == 4 ? new Vector3(s, -t, 1) : new Vector3(-s, -t, -1);
                        float light = p.At(forward ? new Vector3(d.x, -d.z, d.y) : d), shown = Mathf.LinearToGammaSpace(light);
                        px[y * size + x] = new Color(shown, shown, shown, light); // the built-in pipeline and the bake read alpha, URP and HDRP the color
                    }
                cube.SetPixels(px, (CubemapFace)f);
            }
            cube.Apply(true);
            return cube;
        }

        // Makes the cookie next to the file, or returns the one already there. folder: where to put it when the file's own cannot be written (packages).
        public static Cubemap Make(string iesPath, bool forward = false, string folder = null)
        {
            string dir = iesPath.StartsWith("Assets/") || folder == null ? Path.GetDirectoryName(iesPath).Replace('\\', '/') : folder;
            string path = dir + "/" + Path.GetFileNameWithoutExtension(iesPath) + (forward ? "_CookieForward.asset" : "_Cookie.asset");
            var old = AssetDatabase.LoadAssetAtPath<Cubemap>(path);
            string file = FileUtil.GetPhysicalPath(iesPath); // a package's files are not where their path says
            if (old && File.GetLastWriteTimeUtc(path) >= File.GetLastWriteTimeUtc(file)) return old;
            Cubemap cube;
            try { cube = Draw(Read(File.ReadAllText(file)), forward); }
            catch (Exception e) when (e is FormatException || e is IOException || e is UnauthorizedAccessException) { throw new InvalidOperationException("Cannot read " + iesPath + ": " + e.Message.TrimEnd('.') + "."); }
            cube.name = Path.GetFileNameWithoutExtension(path);
            if (old) { EditorUtility.CopySerialized(cube, old); UnityEngine.Object.DestroyImmediate(cube); cube = old; EditorUtility.SetDirty(old); } // lights keep pointing at it
            else AssetDatabase.CreateAsset(cube, path);
            AssetDatabase.SaveAssetIfDirty(cube);
            return cube;
        }

        static string[] Picked() { return Selection.objects.Select(AssetDatabase.GetAssetPath).Where(p => p.EndsWith(".ies", StringComparison.OrdinalIgnoreCase)).ToArray(); }
        [MenuItem(MenuPath, true)] static bool CanMake() { return Picked().Length > 0; }
        [MenuItem(MenuPath)]
        static void MakePicked()
        {
            var made = new List<UnityEngine.Object>();
            foreach (var p in Picked())
                try { made.Add(Make(p, false, "Assets")); }
                catch (InvalidOperationException e) { EditorUtility.DisplayDialog("AnyBake", e.Message, "OK"); }
            if (made.Count > 0) Selection.objects = made.ToArray();
        }
    }
}
