using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace AnyBake
{
    // Puts the light probes of a scene in new places without Unity's bake, which takes its time on a big scene. Unity cuts the space between the
    // probes into tetrahedra, but keeps what it derives from them to itself: it is worked out here as Unity does (compared with its own files in
    // 2021.3, 2022.3 and 6000.0: equal but for rounding).
    static class ProbePlacer
    {
        // own: where the scene's own lighting data goes. A copied scene still uses the first one's, which must stay as it is.
        // False: Unity's bake has to do it, which replaces that file.
        public static bool Place(LightProbes set, Vector3[] wanted, string own)
        {
            var asset = Lightmapping.lightingDataAsset;
            if (SceneManager.sceneCount != 1 || !asset || !set || AssetDatabase.GetAssetPath(asset) != own || AssetDatabase.GetAssetPath(set) != own) return false; // several scenes: Unity shows their probes as one set
            var so = new SerializedObject(set);
            var sets = so.FindProperty("m_Data.m_ProbeSets"); var places = so.FindProperty("m_Data.m_Positions");
            var light = so.FindProperty("m_BakedCoefficients"); var occlusion = so.FindProperty("m_BakedLightOcclusion");
            if (sets == null || sets.arraySize == 0 || places == null || light == null || occlusion == null) return false;
            int[] corners; Vector3[] at;
            Lightmapping.Tetrahedralize(wanted, out corners, out at); // leaves out probes in the same place
            string cells = Cells(corners, at);
            if (cells == null || !AssetDatabase.MakeEditable(own)) return false;

            // The light there now, so that a canceled bake does not leave them black.
            var sh = new SphericalHarmonicsL2[at.Length];
            for (int i = 0; i < at.Length; i++) LightProbes.GetInterpolatedProbe(at[i], null, out sh[i]);
            sets.arraySize = 1; // Unity keeps a stretch of the list for each probe group, only to put scenes together: one holds them all
            sets.GetArrayElementAtIndex(0).FindPropertyRelative("m_Offset").intValue = 0;
            sets.GetArrayElementAtIndex(0).FindPropertyRelative("m_Size").intValue = at.Length;
            // shortcut: until the bake ends, moved probes keep the shadowmask values of the ones before them, upgrade if canceled bakes matter there.
            places.arraySize = light.arraySize = occlusion.arraySize = at.Length;
            so.ApplyModifiedPropertiesWithoutUndo();
            EditorJsonUtility.FromJsonOverwrite("{\"LightProbes\":{\"m_Data\":{\"m_Tetrahedralization\":{" + cells + "},\"m_Positions\":[" + string.Join(",", at.Select(Text)) + "]}}}", set);
            EditorUtility.SetDirty(set); EditorUtility.SetDirty(asset);
            AssetDatabase.SaveAssetIfDirty(asset);
            Lightmapping.lightingDataAsset = null; Lightmapping.lightingDataAsset = asset; // Unity reads the set again
            var now = LightmapSettings.lightProbes;
            if (!now || now.count != at.Length || now.cellCount == 0) return false;
            now.bakedProbes = sh;
            return true;
        }

        static string Text(float v) { return v.ToString("R", CultureInfo.InvariantCulture); }
        static string Text(Vector3 v) { return "{\"x\":" + Text(v.x) + ",\"y\":" + Text(v.y) + ",\"z\":" + Text(v.z) + "}"; }

        // Tetrahedra, then one open cell outside each face of the hull; null when there are none (probes in a plane) or they do not close.
        internal static string Cells(int[] corners, Vector3[] at)
        {
            int inner = corners.Length / 4;
            if (inner == 0) return null;
            var cell = new List<int[]>(); var beside = new List<int[]>();
            for (int i = 0; i < inner; i++) { cell.Add(new[] { corners[i * 4], corners[i * 4 + 1], corners[i * 4 + 2], corners[i * 4 + 3] }); beside.Add(new[] { -1, -1, -1, -1 }); }
            // The neighbor across from corner k shares the three others.
            var faces = new Dictionary<(int, int, int), (int cell, int k)>();
            for (int i = 0; i < inner; i++)
                for (int k = 0; k < 4; k++)
                {
                    var key = Key(cell[i][(k + 1) % 4], cell[i][(k + 2) % 4], cell[i][(k + 3) % 4]);
                    (int cell, int k) other;
                    if (!faces.TryGetValue(key, out other)) { faces[key] = (i, k); continue; }
                    if (beside[other.cell][other.k] >= 0) return null;
                    beside[i][k] = other.cell; beside[other.cell][other.k] = i;
                }
            // Out of each face without a neighbor. A probe of the hull looks out along the mean of its faces, weighted by their angles.
            var rays = new Vector3[at.Length];
            for (int i = 0; i < inner; i++)
                for (int k = 0; k < 4; k++)
                {
                    if (beside[i][k] >= 0) continue;
                    var f = new[] { cell[i][(k + 1) % 4], cell[i][(k + 2) % 4], cell[i][(k + 3) % 4] };
                    var n = Vector3.Cross(at[f[1]] - at[f[0]], at[f[2]] - at[f[0]]);
                    if (Vector3.Dot(n, at[cell[i][k]] - at[f[0]]) < 0) { int swap = f[1]; f[1] = f[2]; f[2] = swap; } // Unity's order: clockwise from outside
                    else n = -n;
                    n /= Mathf.Max(n.magnitude, 1e-20f);
                    for (int j = 0; j < 3; j++) rays[f[j]] += n * (Vector3.Angle(at[f[(j + 1) % 3]] - at[f[j]], at[f[(j + 2) % 3]] - at[f[j]]) * Mathf.Deg2Rad);
                    beside[i][k] = cell.Count;
                    cell.Add(new[] { f[0], f[1], f[2], -1 }); beside.Add(new[] { -1, -1, -1, i });
                }
            for (int i = 0; i < rays.Length; i++) if (rays[i].sqrMagnitude > 1e-12f) rays[i].Normalize(); else rays[i] = Vector3.zero;
            var edges = new Dictionary<(int, int, int), (int cell, int k)>();
            for (int i = inner; i < cell.Count; i++)
                for (int k = 0; k < 3; k++)
                {
                    var key = Key(cell[i][(k + 1) % 3], cell[i][(k + 2) % 3], -1);
                    (int cell, int k) other;
                    if (!edges.TryGetValue(key, out other)) { edges[key] = (i, k); continue; }
                    if (beside[other.cell][other.k] >= 0) return null;
                    beside[i][k] = other.cell; beside[other.cell][other.k] = i;
                }
            if (beside.Any(b => b.Any(x => x < 0))) return null;

            var text = new StringBuilder("\"m_Tetrahedra\":[");
            for (int i = 0; i < cell.Count; i++)
            {
                var c = cell[i];
                Vector3 last = at[c[i < inner ? 3 : 2]];
                Vector4[] rows;
                if (i < inner)
                {
                    // From a place, counted from the last corner, to its shares of the three others.
                    Vector3 x = at[c[0]] - last, y = at[c[1]] - last, z = at[c[2]] - last;
                    double det = Det(x, y, z);
                    if (det == 0) return null;
                    rows = new[] { Row(Vector3.Cross(y, z), 0, det), Row(Vector3.Cross(z, x), 0, det), Row(Vector3.Cross(x, y), 0, det) };
                }
                else
                {
                    // The face moved out along its corners' rays passes through a place at the root of a cubic: its three lower terms, by place.
                    Vector3 a = at[c[0]] - last, b = at[c[1]] - last, away = -rays[c[2]], u = rays[c[0]] + away, v = rays[c[1]] + away;
                    double cube = Det(u, v, away);
                    if (System.Math.Abs(cube) < 1e-5) { c[3] = -2; cube = 1; } // parallel rays: Unity marks these, which have no cube
                    Vector3 two = Vector3.Cross(u, v), one = Vector3.Cross(u, b) + Vector3.Cross(a, v), none = Vector3.Cross(a, b);
                    rows = new[] { Row(two, Det(u, b, away) + Det(a, v, away) - Dot(two, last), cube), Row(one, Det(a, b, away) - Dot(one, last), cube), Row(none, -Dot(none, last), cube) };
                }
                if (i > 0) text.Append(',');
                text.Append('{');
                for (int k = 0; k < 4; k++) text.Append("\"indices[" + k + "]\":" + c[k] + ",");
                for (int k = 0; k < 4; k++) text.Append("\"neighbors[" + k + "]\":" + beside[i][k] + ",");
                text.Append("\"matrix\":{");
                for (int r = 0; r < 3; r++) for (int k = 0; k < 4; k++) text.Append((r + k > 0 ? "," : "") + "\"e" + r + k + "\":" + Text(rows[r][k]));
                text.Append("},\"isValid\":true}");
            }
            return text.Append("],\"m_HullRays\":[" + string.Join(",", rays.Select(Text)) + "]").ToString();
        }

        static (int, int, int) Key(int a, int b, int c) { int low = Mathf.Min(a, Mathf.Min(b, c)), high = Mathf.Max(a, Mathf.Max(b, c)); return (low, a + b + c - low - high, high); }
        static double Dot(Vector3 a, Vector3 b) { return (double)a.x * b.x + (double)a.y * b.y + (double)a.z * b.z; }
        static double Det(Vector3 a, Vector3 b, Vector3 c) { return a.x * ((double)b.y * c.z - (double)b.z * c.y) + a.y * ((double)b.z * c.x - (double)b.x * c.z) + a.z * ((double)b.x * c.y - (double)b.y * c.x); }
        static Vector4 Row(Vector3 v, double w, double by) { return new Vector4((float)(v.x / by), (float)(v.y / by), (float)(v.z / by), (float)(w / by)); }
    }
}
