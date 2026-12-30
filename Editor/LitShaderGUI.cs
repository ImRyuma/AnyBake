using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace AnyBake
{
    // Inspector of AnyBake's own shaders: the same for the built-in one and URP's, whose properties have Standard's and Lit's names.
    public class LitShaderGUI : ShaderGUI
    {
        static readonly string[] Modes = { "Opaque", "Cutout", "Fade", "Transparent" };
        // In the order of _BakeryMode, which Bakery's and other shaders use too.
        static readonly string[] Formats = { "None or Dominant Direction", "SH", "RNM", "MonoSH" };
        static bool Urp(Material m) { return m.HasProperty("_BaseMap"); }

        static int ModeOf(Material m)
        {
            if (!Urp(m)) return (int)m.GetFloat("_Mode");
            return m.GetFloat("_Surface") > 0 ? (m.IsKeywordEnabled("_ALPHAPREMULTIPLY_ON") ? 3 : 2) : m.GetFloat("_AlphaClip") > 0 ? 1 : 0;
        }

        // Blending, draw order and tag of a rendering mode.
        static void SetMode(Material m, int mode)
        {
            bool blends = mode > 1;
            if (Urp(m)) { m.SetFloat("_Surface", blends ? 1 : 0); m.SetFloat("_AlphaClip", mode == 1 ? 1 : 0); m.SetFloat("_Blend", 0); }
            else m.SetFloat("_Mode", mode);
            m.SetFloat("_SrcBlend", (float)(mode == 2 ? BlendMode.SrcAlpha : BlendMode.One));
            m.SetFloat("_DstBlend", (float)(blends ? BlendMode.OneMinusSrcAlpha : BlendMode.Zero));
            m.SetFloat("_ZWrite", blends ? 0 : 1);
            m.SetOverrideTag("RenderType", blends ? "Transparent" : mode == 1 ? "TransparentCutout" : "");
            m.renderQueue = blends ? (int)RenderQueue.Transparent : mode == 1 ? (int)RenderQueue.AlphaTest : -1;
            if (Urp(m)) m.SetShaderPassEnabled("ShadowCaster", !blends); // the built-in one draws their shadow by their opacity
            Key(m, "_ALPHAPREMULTIPLY_ON", mode == 3);
        }

        static void Key(Material m, string keyword, bool on) { if (on) m.EnableKeyword(keyword); else m.DisableKeyword(keyword); }
        static bool Has(Material m, string texture) { return m.GetTexture(texture); }

        // Keywords follow the properties, whoever changed them.
        internal static void SetKeywords(Material m)
        {
            bool urp = Urp(m);
            if (urp)
            {
                Key(m, "_SURFACE_TYPE_TRANSPARENT", m.GetFloat("_Surface") > 0);
                Key(m, "_ALPHATEST_ON", m.GetFloat("_AlphaClip") > 0);
                Key(m, "_OCCLUSIONMAP", Has(m, "_OcclusionMap"));
                Key(m, "_RECEIVE_SHADOWS_OFF", m.GetFloat("_ReceiveShadows") == 0);
            }
            else
            {
                Key(m, "_ALPHATEST_ON", ModeOf(m) == 1); Key(m, "_ALPHABLEND_ON", ModeOf(m) == 2); Key(m, "_ALPHAPREMULTIPLY_ON", ModeOf(m) == 3);
            }
            Key(m, urp ? "_METALLICSPECGLOSSMAP" : "_METALLICGLOSSMAP", Has(m, "_MetallicGlossMap"));
            bool detail = Has(m, "_DetailAlbedoMap") || Has(m, "_DetailNormalMap"), scaled = urp && m.GetFloat("_DetailAlbedoMapScale") != 1;
            Key(m, "_DETAIL_MULX2", detail && !scaled);
            if (urp) Key(m, "_DETAIL_SCALED", detail && scaled);
            Key(m, "_NORMALMAP", Has(m, "_BumpMap") || Has(m, "_DetailNormalMap"));
            Key(m, "_PARALLAXMAP", Has(m, "_ParallaxMap"));
            Key(m, "_SMOOTHNESS_TEXTURE_ALBEDO_CHANNEL_A", m.GetFloat("_SmoothnessTextureChannel") > 0);
            MaterialEditor.FixupEmissiveFlag(m);
            Key(m, "_EMISSION", (m.globalIlluminationFlags & MaterialGlobalIlluminationFlags.EmissiveIsBlack) == 0);
            Key(m, "_SPECULARHIGHLIGHTS_OFF", m.GetFloat("_SpecularHighlights") == 0);
            Key(m, urp ? "_ENVIRONMENTREFLECTIONS_OFF" : "_GLOSSYREFLECTIONS_OFF", m.GetFloat(urp ? "_EnvironmentReflections" : "_GlossyReflections") == 0);
            int format = (int)m.GetFloat("_BakeryMode");
            Key(m, "BAKERY_SH", format == 1); Key(m, "BAKERY_RNM", format == 2); Key(m, "BAKERY_MONOSH", format == 3);
            Key(m, "_BAKED_SPECULAR", m.GetFloat("_BakedSpecular") > 0);
            Key(m, "_BICUBIC_LIGHTMAP", m.GetFloat("_BicubicLightmap") > 0);
            Key(m, "_DIM_REFLECTIONS", m.GetFloat("_DimReflections") > 0);
            Key(m, "_STEADY_HIGHLIGHTS", m.GetFloat("_SteadyHighlights") > 0);
            Key(m, "BAKERY_VOLUME", m.GetFloat("_BAKERY_VOLUME") > 0);
        }

        public override void ValidateMaterial(Material m) { SetKeywords(m); }

        public override void AssignNewShaderToMaterial(Material m, Shader oldShader, Shader newShader)
        {
            bool glows = m.IsKeywordEnabled("_EMISSION");
            base.AssignNewShaderToMaterial(m, oldShader, newShader);
            if (!glows) m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.EmissiveIsBlack; // a color left in a material whose glow is off
            SetKeywords(m);
        }

        // The materials of the open scenes' lightmapped objects that use Unity's lit shader and could use AnyBake's: files of the project's own, not in a specular setup.
        internal static Material[] CouldTake()
        {
            return Baker.All<MeshRenderer>().Where(r => GameObjectUtility.AreStaticEditorFlagsSet(r.gameObject, StaticEditorFlags.ContributeGI) && r.receiveGI == ReceiveGI.Lightmaps)
                .SelectMany(r => r.sharedMaterials).Where(m => m).Distinct()
                .Where(m => m.shader.name == "Standard" && !GraphicsSettings.currentRenderPipeline || m.shader.name == "Universal Render Pipeline/Lit" && GraphicsSettings.currentRenderPipeline && m.GetFloat("_WorkflowMode") > 0)
                .Where(m => AssetDatabase.GetAssetPath(m).StartsWith("Assets/") && AssetDatabase.IsOpenForEdit(m) && AssetDatabase.IsMainAsset(m)).ToArray();
        }

        // Their look stays: same names, same values.
        internal static void Take(Material[] materials)
        {
            var gui = new LitShaderGUI(); var shader = Shader.Find(GraphicsSettings.currentRenderPipeline ? "AnyBake/URP Lit" : "AnyBake/Standard");
            Undo.RecordObjects(materials, "Use AnyBake's Shaders");
            foreach (var m in materials) { gui.AssignNewShaderToMaterial(m, m.shader, shader); EditorUtility.SetDirty(m); }
        }

        public override void OnGUI(MaterialEditor editor, MaterialProperty[] props)
        {
            var m = (Material)editor.target;
            bool urp = Urp(m);
            System.Func<string, MaterialProperty> p = n => FindProperty(n, props);
            EditorGUI.BeginChangeCheck();
            bool mixed = false;
            foreach (Material t in editor.targets) mixed |= ModeOf(t) != ModeOf(m);
            EditorGUI.showMixedValue = mixed;
            EditorGUI.BeginChangeCheck();
            int mode = EditorGUILayout.Popup("Rendering Mode", ModeOf(m), Modes);
            if (EditorGUI.EndChangeCheck())
            {
                editor.RegisterPropertyChangeUndo("Rendering Mode");
                foreach (Material t in editor.targets) SetMode(t, mode);
            }
            EditorGUI.showMixedValue = false;
            if (mode == 1) editor.ShaderProperty(p("_Cutoff"), "Alpha Cutoff");
            Toggle(p("_Cull"), new GUIContent("Both Sides", "Draws the back faces too."), 0, 2);

            EditorGUILayout.Space();
            GUILayout.Label("Surface", EditorStyles.boldLabel);
            editor.TexturePropertySingleLine(new GUIContent("Albedo"), p(urp ? "_BaseMap" : "_MainTex"), p(urp ? "_BaseColor" : "_Color"));
            bool map = p("_MetallicGlossMap").textureValue, fromAlbedo = p("_SmoothnessTextureChannel").floatValue > 0;
            editor.TexturePropertySingleLine(new GUIContent("Metallic", "Metallic in red, smoothness in alpha."), p("_MetallicGlossMap"), map ? null : p("_Metallic"));
            EditorGUI.indentLevel += 2;
            editor.ShaderProperty(p(urp ? "_Smoothness" : map || fromAlbedo ? "_GlossMapScale" : "_Glossiness"), "Smoothness");
            editor.ShaderProperty(p("_SmoothnessTextureChannel"), "From");
            EditorGUI.indentLevel -= 2;
            editor.TexturePropertySingleLine(new GUIContent("Normal Map"), p("_BumpMap"), p("_BumpMap").textureValue ? p("_BumpScale") : null);
            editor.TexturePropertySingleLine(new GUIContent("Height Map"), p("_ParallaxMap"), p("_ParallaxMap").textureValue ? p("_Parallax") : null);
            editor.TexturePropertySingleLine(new GUIContent("Occlusion"), p("_OcclusionMap"), p("_OcclusionMap").textureValue ? p("_OcclusionStrength") : null);
            if (editor.EmissionEnabledProperty())
            {
                editor.TexturePropertyWithHDRColor(new GUIContent("Emission"), p("_EmissionMap"), p("_EmissionColor"), false);
                editor.LightmapEmissionFlagsProperty(2, true);
            }
            editor.TextureScaleOffsetProperty(p(urp ? "_BaseMap" : "_MainTex"));

            EditorGUILayout.Space();
            GUILayout.Label("Detail", EditorStyles.boldLabel);
            editor.TexturePropertySingleLine(new GUIContent("Detail Mask", "In alpha."), p("_DetailMask"));
            editor.TexturePropertySingleLine(new GUIContent("Detail Albedo x2"), p("_DetailAlbedoMap"), urp && p("_DetailAlbedoMap").textureValue ? p("_DetailAlbedoMapScale") : null);
            editor.TexturePropertySingleLine(new GUIContent("Detail Normal"), p("_DetailNormalMap"), p("_DetailNormalMap").textureValue ? p("_DetailNormalMapScale") : null);
            editor.TextureScaleOffsetProperty(p("_DetailAlbedoMap"));
            if (!urp) editor.ShaderProperty(p("_UVSec"), "Detail UVs");

            EditorGUILayout.Space();
            GUILayout.Label("Baked Light", EditorStyles.boldLabel);
            var format = p("_BakeryMode");
            EditorGUI.showMixedValue = format.hasMixedValue;
            EditorGUI.BeginChangeCheck();
            int f = EditorGUILayout.Popup(new GUIContent("Directional", "The format of the lightmaps. AnyBake sets it at each bake."), (int)format.floatValue, System.Array.ConvertAll(Formats, n => new GUIContent(n)));
            if (EditorGUI.EndChangeCheck()) format.floatValue = f;
            EditorGUI.showMixedValue = false;
            Toggle(p("_BakedSpecular"), new GUIContent("Highlights", "Baked lights shine on smooth surfaces. Needs lightmaps with a direction (Directional: any but None, RNM)."), 1, 0);
            Toggle(p("_BicubicLightmap"), new GUIContent("Smooth Lightmap", "Softer filtering of coarse lightmaps, for four times the texture reads. It reads further around each point: if light leaks along edges, raise Margin in the model's lightmap UV settings."), 1, 0);
            Toggle(p("_DimReflections"), new GUIContent("Dim Reflections In The Dark", "Weakens reflections where little baked light arrives."), 1, 0);
            Toggle(p("_SteadyHighlights"), new GUIContent("Steady Highlights", "Highlights on small or bumpy shapes no longer flicker from afar, in VR above all."), 1, 0);
            Toggle(p("_BAKERY_VOLUME"), new GUIContent("AnyBake Volume", "Objects without a lightmap read their light from the AnyBake Volume they are in, instead of light probes. Only turn it on in scenes that have one."), 1, 0);

            EditorGUILayout.Space();
            GUILayout.Label("Advanced", EditorStyles.boldLabel);
            Toggle(p("_SpecularHighlights"), new GUIContent("Specular Highlights", "Highlights of all lights, realtime and baked."), 1, 0);
            Toggle(p(urp ? "_EnvironmentReflections" : "_GlossyReflections"), new GUIContent("Reflections", "Of reflection probes and the sky."), 1, 0);
            if (urp) Toggle(p("_ReceiveShadows"), new GUIContent("Receive Shadows"), 1, 0);
            editor.RenderQueueField();
            editor.EnableInstancingField();
            editor.DoubleSidedGIField();
            if (EditorGUI.EndChangeCheck()) foreach (Material t in editor.targets) SetKeywords(t);
        }

        static void Toggle(MaterialProperty p, GUIContent label, float on, float off)
        {
            EditorGUI.showMixedValue = p.hasMixedValue;
            EditorGUI.BeginChangeCheck();
            bool set = EditorGUILayout.Toggle(label, p.floatValue == on);
            if (EditorGUI.EndChangeCheck()) p.floatValue = set ? on : off;
            EditorGUI.showMixedValue = false;
        }
    }
}
