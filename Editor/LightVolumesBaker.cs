using System;
#if ANYBAKE_LIGHT_VOLUMES
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using VRCLightVolumes;
using VRCLightVolumes.Editor;
#endif

namespace AnyBake
{
    // VRC Light Volumes (3.0 and newer, github.com/REDSIM/VRCLightVolumes): they place their voxels and store the result, AnyBake lights
    // them, through what they offer to outside lightmappers. Compiled only where that package is (asmdef define).
    static class LightVolumesBaker
    {
#if ANYBAKE_LIGHT_VOLUMES
        const int Custom = 2; // LightVolumeManager.BakingMode: Custom Lightmapper

        // Lights the voxels of the open scenes' volumes. save: hands them over, null when there are none. Returns how many there are.
        internal static int Trace(BakeSettings s, out Action save)
        {
            save = null;
            var manager = Baker.All<LightVolumeManager>().FirstOrDefault(m => m.isActiveAndEnabled);
            int count = manager ? manager.Editor.GetCustomProbesCount() : 0;
            if (count == 0) return 0;
            if (manager.BakingMode != Custom)
            {
                Debug.LogWarning("AnyBake: this scene's VRC Light Volumes keep their light. To bake them with AnyBake, set Baking Mode to Custom Lightmapper on the Light Volume Manager.", manager);
                return 0;
            }
            var places = Enumerable.Range(0, count).Select(i => manager.Editor.GetCustomProbes(i)).ToArray();
            SphericalHarmonicsL2[] direct;
            float[] validity;
            var sh = Baker.BakeProbesAt(s, places.SelectMany(p => p).ToArray(), out direct, out validity);
            save = () =>
            {
                for (int id = 0, start = 0; id < count; start += places[id++].Length)
                {
                    int n = places[id].Length;
                    var l0 = new Vector3[n];
                    var l1 = new[] { new Vector3[n], new Vector3[n], new Vector3[n] }; // red, green, blue
                    for (int i = 0; i < n; i++)
                    {
                        // Light Volumes scale the directions by 1.65, made for probes from Unity's bake, which softens them.
                        var v = Baker.RemoveRinging(direct[start + i], sh[start + i]);
                        l0[i] = new Vector3(v[0, 0], v[1, 0], v[2, 0]);
                        for (int c = 0; c < 3; c++) l1[c][i] = new Vector3(v[c, 3], v[c, 1], v[c, 2]);
                    }
                    var own = new float[n];
                    Array.Copy(validity, start, own, 0, n);
                    manager.Editor.SetCustomProbesBaked(id, l0, l1[0], l1[1], l1[2], own);
                }
            };
            return sh.Length;
        }

        // Runs a bake of Unity's that only places probes: in Progressive mode, the volumes would take its rough light.
        internal static void KeepThrough(Action bake)
        {
            var progressive = Baker.All<LightVolumeManager>().Where(m => m.BakingMode == 0).ToArray();
            foreach (var m in progressive) m.BakingMode = Custom;
            try { bake(); }
            finally { foreach (var m in progressive) if (m) m.BakingMode = 0; }
        }
#else
        internal static int Trace(BakeSettings s, out Action save) { save = null; return 0; }
        internal static void KeepThrough(Action bake) { bake(); }
#endif
    }
}
