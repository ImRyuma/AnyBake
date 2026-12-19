using UnityEditor;
using UnityEngine;

namespace AnyBake
{
    [CustomEditor(typeof(AnyBakeVolume))]
    public class AnyBakeVolumeEditor : Editor
    {
        public override void OnInspectorGUI()
        {
            DrawDefaultInspector();
            var v = (AnyBakeVolume)target;
            EditorGUILayout.Space();
            EditorGUILayout.HelpBox("Where scripts are stripped (VRChat worlds), this component cannot bind the volume at runtime. " +
                "Assign To Materials writes it into the materials of the renderers it lights (shaders with Bakery volume support), " +
                "as Bakery's 'Assign volume' does. Later bakes keep those materials up to date.", MessageType.None);
            using (new EditorGUI.DisabledScope(!v.bakedTexture0))
                if (GUILayout.Button(v.bakedTexture0 ? "Assign To Materials" : "Assign To Materials (bake first)"))
                {
                    int n = Baker.AssignVolumeToMaterials(v, false);
                    Debug.Log("AnyBake: volume written into " + n + " material(s)" + (n == 0 ? ": none of the renderers it lights uses a shader with Bakery volume support (_Volume0)." : "."), v);
                }
        }
    }
}
