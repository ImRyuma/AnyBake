using UnityEngine;
using UnityEngine.Rendering;

namespace AnyBake
{
    // The light probes of a lighting state (see AnyBakeStorage.Show): 27 numbers each, in the order of the scene's probe set.
    [PreferBinarySerialization]
    public class AnyBakeProbes : ScriptableObject
    {
        [HideInInspector] public float[] values = new float[0];

        public void Set(SphericalHarmonicsL2[] probes)
        {
            values = new float[probes.Length * 27];
            for (int i = 0; i < values.Length; i++) values[i] = probes[i / 27][i / 9 % 3, i % 9];
        }

        // Puts them in the loaded probe set. False when that set has other probes (moved since, or more scenes loaded).
        public bool Apply()
        {
            var set = LightmapSettings.lightProbes;
            if (!set || set.count * 27 != values.Length) return false;
            var probes = new SphericalHarmonicsL2[set.count];
            for (int i = 0; i < values.Length; i++) probes[i / 27][i / 9 % 3, i % 9] = values[i];
            set.bakedProbes = probes;
            return true;
        }
    }
}
