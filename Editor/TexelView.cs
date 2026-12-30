using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AnyBake
{
    // Shows in the Scene view, before a bake, the lightmap texels every object would get: squares of one texel, colored by how many fit in a meter.
    static class TexelView
    {
        static List<Baker.Texels> plan;
        static BakeSettings settings;
        static Material mat;
        public static int Lightmaps { get; private set; }
        public static float Detail { get; private set; } // texels per unit, less than asked with a limit on the lightmaps
        public static int Short { get; private set; } // objects too big for one lightmap, which get less than asked
        public static bool On { get { return plan != null; } }

        public static void Show(BakeSettings s)
        {
            int count; float share;
            Drop();
            plan = Baker.Plan(s, out count, out share); settings = s; Lightmaps = count; Detail = s.texelsPerUnit * share;
            Short = plan.Count(t => t.detail < Detail * Baker.LightmapScale(t.renderer) * 0.99f);
            SceneView.duringSceneGui -= Paint; SceneView.duringSceneGui += Paint;
            SceneView.RepaintAll();
        }
        public static void Hide()
        {
            Drop();
            SceneView.duringSceneGui -= Paint;
            if (mat) Object.DestroyImmediate(mat);
            SceneView.RepaintAll();
        }

        static void Drop()
        {
            if (plan != null) foreach (var t in plan) if (t.posed && t.mesh) Object.DestroyImmediate(t.mesh);
            plan = null;
        }

        static void Paint(SceneView view) { if (Event.current.type == EventType.Repaint) Draw(GeometryUtility.CalculateFrustumPlanes(view.camera)); }

        // Green: the detail asked. Towards red: less, towards blue: more (Scale In Lightmap, or an object that does not fit in a lightmap).
        internal static Color Shade(float detail, float asked)
        {
            float steps = Mathf.Clamp(Mathf.Log(detail / asked, 2) / 2, -1, 1); // a quarter of the detail or less is all red, four times or more all blue
            Color right = new Color(0.35f, 0.85f, 0.35f);
            return steps < 0 ? Color.Lerp(right, new Color(1, 0.2f, 0.1f), -steps) : Color.Lerp(right, new Color(0.2f, 0.45f, 1), steps);
        }

        internal static void Draw(Plane[] inside)
        {
            if (!mat) mat = new Material(Shader.Find("Hidden/AnyBake/TexelView")) { hideFlags = HideFlags.HideAndDontSave };
            GL.Clear(true, false, Color.clear); // the depth of the scene is not there in every pipeline
            foreach (var t in plan)
            {
                if (!t.renderer || !t.mesh || inside != null && !GeometryUtility.TestPlanesAABB(inside, t.renderer.bounds)) continue;
                mat.SetVector("_Texels", new Vector4(t.scale.x, t.scale.y, -t.uvMin.x * t.scale.x, -t.uvMin.y * t.scale.y));
                mat.SetColor("_Shade", Shade(t.detail, settings.texelsPerUnit));
                mat.SetFloat("_UseUV0", t.mesh.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.TexCoord1) ? 0 : 1);
                mat.SetPass(0);
                for (int sub = 0; sub < t.mesh.subMeshCount; sub++) Graphics.DrawMeshNow(t.mesh, t.renderer.localToWorldMatrix, sub);
            }
        }
    }
}
