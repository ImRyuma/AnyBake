using System;
using UnityEngine;

namespace AnyBake
{
    // What Switch from Bakery changed in a scene, so that Go Back to Bakery puts it back. Its object is tagged EditorOnly: builds leave it out.
    [AddComponentMenu("")]
    public class AnyBakeSwitchRecord : MonoBehaviour
    {
        [Serializable] public struct LightWas
        {
            public Light light; public bool added; // by the switch: it goes
            public bool enabled, useColorTemperature; public Color color; public float intensity, bounceIntensity, range, spotAngle, innerSpotAngle, shadowRadius, shadowAngle;
            public LightType type; public LightShadows shadows; public int bakeType; public Texture cookie;
        }
        [Serializable] public struct MaterialWas
        {
            public Material material; public string[] keywords, names; public float[] values;
            public Texture volume0, volume1, volume2; public Vector4 volumeMin, volumeInvSize, volumeTurn; // null: not bound to a volume of Bakery's
        }
        public LightWas[] lights = new LightWas[0];
        public MaterialWas[] materials = new MaterialWas[0];
        public Behaviour[] off = new Behaviour[0]; // components of Bakery's that were on
        public GameObject[] storages = new GameObject[0]; public string[] storageNames = new string[0];
        public UnityEngine.Object[] made = new UnityEngine.Object[0]; // volumes and lightmap groups the switch added
        public ReflectionProbe[] probes = new ReflectionProbe[0]; public Texture[] probeTextures = new Texture[0];
        public UnityEngine.Object lighting; // a copy of Unity's lighting data with Bakery's light probes, which AnyBake's bakes write over
        public string lightingPath = "";
    }
}
