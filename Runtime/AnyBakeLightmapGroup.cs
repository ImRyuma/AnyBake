using UnityEngine;

namespace AnyBake
{
    // Put on an object: it and its children get lightmaps that no other object uses (a room that is loaded or shown apart, a hero object).
    // Read at the next bake only. The closest group above an object counts.
    [AddComponentMenu("AnyBake/Lightmap Group")]
    [DisallowMultipleComponent]
    public class AnyBakeLightmapGroup : MonoBehaviour
    {
        public enum Size { [InspectorName("As In The Window")] Window = 0, _64 = 64, _128 = 128, _256 = 256, _512 = 512, _1024 = 1024, _2048 = 2048, _4096 = 4096 }

        [Tooltip("Groups of the same name share their lightmaps. Empty: these objects only.")]
        public string group = "";
        [Tooltip("Size of this group's lightmaps, up to the Lightmap Size of the AnyBake window.")]
        public Size lightmapSize = Size.Window;
        [Tooltip("0: as many as it takes. Else its objects lose detail, by the same share, until they fit.")]
        [Min(0)] public int mostLightmaps = 0;
    }
}
