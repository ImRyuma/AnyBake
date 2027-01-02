// AnyBake's own shader for the built-in pipeline (VRChat worlds): Unity's Standard, with everything AnyBake bakes. Same property names, so that a
// material keeps its look when it changes shader. For URP: AnyBakeURPLit.shader.
Shader "AnyBake/Standard"
{
    Properties
    {
        _Color ("Color", Color) = (1, 1, 1, 1)
        _MainTex ("Albedo", 2D) = "white" {}
        _Cutoff ("Alpha Cutoff", Range(0, 1)) = 0.5
        _Glossiness ("Smoothness", Range(0, 1)) = 0.5
        _GlossMapScale ("Smoothness Scale", Range(0, 1)) = 1
        [Enum(Metallic Alpha, 0, Albedo Alpha, 1)] _SmoothnessTextureChannel ("Smoothness From", Float) = 0
        [Gamma] _Metallic ("Metallic", Range(0, 1)) = 0
        _MetallicGlossMap ("Metallic", 2D) = "white" {}
        _BumpScale ("Scale", Float) = 1
        [Normal] _BumpMap ("Normal Map", 2D) = "bump" {}
        _Parallax ("Height Scale", Range(0.005, 0.08)) = 0.02
        _ParallaxMap ("Height Map", 2D) = "black" {}
        _OcclusionStrength ("Strength", Range(0, 1)) = 1
        _OcclusionMap ("Occlusion", 2D) = "white" {}
        _EmissionColor ("Color", Color) = (0, 0, 0)
        _EmissionMap ("Emission", 2D) = "white" {}
        _DetailMask ("Detail Mask", 2D) = "white" {}
        _DetailAlbedoMap ("Detail Albedo x2", 2D) = "grey" {}
        _DetailNormalMapScale ("Scale", Float) = 1
        [Normal] _DetailNormalMap ("Detail Normal", 2D) = "bump" {}
        [Enum(UV0, 0, UV1, 1)] _UVSec ("Detail UVs", Float) = 0

        [HideInInspector] _SpecularHighlights ("Specular Highlights", Float) = 1
        [HideInInspector] _GlossyReflections ("Reflections", Float) = 1
        [HideInInspector] _BakeryMode ("Directional", Float) = 0 // 0 none or Dominant Direction, 1 SH, 2 RNM, 3 MonoSH
        [HideInInspector] _BakedSpecular ("Highlights From Baked Light", Float) = 1
        [HideInInspector] _BicubicLightmap ("Smooth Lightmap", Float) = 0
        [HideInInspector] _DimReflections ("Dim Reflections In The Dark", Float) = 0
        [HideInInspector] _SteadyHighlights ("Steady Highlights", Float) = 1
        [HideInInspector] _BAKERY_VOLUME ("Volume", Float) = 0
        [HideInInspector] _Volume0 ("Volume 0", 3D) = "black" {}
        [HideInInspector] _Volume1 ("Volume 1", 3D) = "black" {}
        [HideInInspector] _Volume2 ("Volume 2", 3D) = "black" {}
        [HideInInspector] _VolumeMin ("Volume Min", Vector) = (0, 0, 0, 0)
        [HideInInspector] _VolumeInvSize ("Volume Inv Size", Vector) = (1000001, 1000001, 1000001, 0)
        [HideInInspector] _VolumeRY ("Volume Turn", Vector) = (0, 1, 0, 0)

        [HideInInspector] _Mode ("Mode", Float) = 0 // 0 opaque, 1 cutout, 2 fade, 3 transparent
        [HideInInspector] _SrcBlend ("Src", Float) = 1
        [HideInInspector] _DstBlend ("Dst", Float) = 0
        [HideInInspector] _ZWrite ("ZWrite", Float) = 1
        [HideInInspector] _Cull ("Cull", Float) = 2
    }
    CGINCLUDE
    #define UNITY_SETUP_BRDF_INPUT MetallicSetup
    ENDCG

    SubShader
    {
        Tags { "RenderType" = "Opaque" "PerformanceChecks" = "False" }
        LOD 300
        Cull [_Cull]

        // Unity's own code, but for the light of lightmaps and volumes.
        Pass
        {
            Name "FORWARD"
            Tags { "LightMode" = "ForwardBase" }
            Blend [_SrcBlend] [_DstBlend]
            ZWrite [_ZWrite]

            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vertForwardBase
            #pragma fragment Frag
            #pragma shader_feature_local _NORMALMAP
            #pragma shader_feature_local _ _ALPHATEST_ON _ALPHABLEND_ON _ALPHAPREMULTIPLY_ON
            #pragma shader_feature_local _METALLICGLOSSMAP
            #pragma shader_feature_local_fragment _SMOOTHNESS_TEXTURE_ALBEDO_CHANNEL_A
            #pragma shader_feature_local_fragment _DETAIL_MULX2
            #pragma shader_feature_local _PARALLAXMAP
            #pragma shader_feature_local_fragment _SPECULARHIGHLIGHTS_OFF
            #pragma shader_feature_fragment _EMISSION
            #pragma shader_feature_local_fragment _GLOSSYREFLECTIONS_OFF
            #pragma shader_feature_local_fragment _ BAKERY_MONOSH BAKERY_SH BAKERY_RNM
            #pragma shader_feature_local_fragment _BAKED_SPECULAR
            #pragma shader_feature_local_fragment _BICUBIC_LIGHTMAP
            #pragma shader_feature_local_fragment _DIM_REFLECTIONS
            #pragma shader_feature_local_fragment _STEADY_HIGHLIGHTS
            #pragma shader_feature_local_fragment BAKERY_VOLUME
            #pragma multi_compile_fwdbase
            #pragma multi_compile_fog
            #pragma multi_compile_instancing

            #define UNITY_REQUIRE_FRAG_WORLDPOS 1
            #include "UnityStandardCore.cginc"

            #ifdef LIGHTMAP_ON
                float4 AnyBakeSize() { float w, h; unity_Lightmap.GetDimensions(w, h); return float4(1 / w, 1 / h, w, h); }
                #define ANYBAKE_LIGHTMAP(uv) DecodeLightmap(UNITY_SAMPLE_TEX2D(unity_Lightmap, uv))
                #define ANYBAKE_DIRECTION(uv) UNITY_SAMPLE_TEX2D_SAMPLER(unity_LightmapInd, unity_Lightmap, uv)
                #define ANYBAKE_AXIS(k, uv) UNITY_SAMPLE_TEX2D_SAMPLER(_RNM##k, unity_Lightmap, uv)
                #define ANYBAKE_DECODE(c) DecodeLightmap(c)
                #define ANYBAKE_SIZE AnyBakeSize()
                #if defined(BAKERY_SH) || defined(BAKERY_RNM)
                UNITY_DECLARE_TEX2D_NOSAMPLER(_RNM0); UNITY_DECLARE_TEX2D_NOSAMPLER(_RNM1); UNITY_DECLARE_TEX2D_NOSAMPLER(_RNM2);
                #endif
            #elif defined(BAKERY_VOLUME)
                #include "Packages/com.imryuma.anybake/Runtime/AnyBakeVolume.hlsl"
            #endif
            #include "Packages/com.imryuma.anybake/Runtime/AnyBakeLightmap.hlsl"

            half4 Frag(VertexOutputForwardBase i) : SV_Target
            {
                FRAGMENT_SETUP(s)
                UNITY_SETUP_INSTANCE_ID(i);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                #ifdef _STEADY_HIGHLIGHTS
                s.smoothness = AnyBakeSteady(s.normalWorld, s.smoothness);
                #endif
                UnityLight sun = MainLight();
                UNITY_LIGHT_ATTENUATION(atten, i, s.posWorld);
                half occlusion = Occlusion(i.tex.xy);
                UnityGI gi = FragmentGI(s, occlusion, i.ambientOrLightmapUV, atten, sun);

                #ifdef LIGHTMAP_ON
                half3 normalTS = half3(0, 0, 1);
                    #ifdef _NORMALMAP
                    normalTS = NormalInTangentSpace(i.tex);
                    #endif
                float3 diffuse, specular;
                AnyBakeBaked(i.ambientOrLightmapUV.xy, s.normalWorld, normalTS, -s.eyeVec, s.smoothness, diffuse, specular);
                    #if !defined(LIGHTMAP_SHADOW_MIXING) || defined(SHADOWS_SHADOWMASK) || !defined(SHADOWS_SCREEN) // Subtractive: Unity takes the sun's shadow out of the lightmap itself
                    gi.indirect.diffuse = diffuse * occlusion;
                        #ifdef DYNAMICLIGHTMAP_ON
                        gi.indirect.diffuse += DecodeRealtimeLightmap(UNITY_SAMPLE_TEX2D(unity_DynamicLightmap, i.ambientOrLightmapUV.zw)) * occlusion;
                        #endif
                    #endif
                    #ifdef _DIM_REFLECTIONS
                    gi.indirect.specular *= AnyBakeReflectionOcclusion(diffuse);
                    #endif
                gi.indirect.specular += specular * occlusion;
                #elif defined(BAKERY_VOLUME)
                gi.indirect.diffuse = AnyBakeVolumeIrradiance(s.posWorld, s.normalWorld) * occlusion;
                #endif

                half4 c = UNITY_BRDF_PBS(s.diffColor, s.specColor, s.oneMinusReflectivity, s.smoothness, s.normalWorld, -s.eyeVec, gi.light, gi.indirect);
                c.rgb += Emission(i.tex.xy);
                UNITY_EXTRACT_FOG_FROM_EYE_VEC(i);
                UNITY_APPLY_FOG(_unity_fogCoord, c.rgb);
                return OutputForward(c, s.alpha);
            }
            ENDCG
        }

        Pass
        {
            Name "FORWARD_DELTA"
            Tags { "LightMode" = "ForwardAdd" }
            Blend [_SrcBlend] One
            Fog { Color (0, 0, 0, 0) }
            ZWrite Off
            ZTest LEqual

            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vertForwardAdd
            #pragma fragment fragForwardAdd
            #pragma shader_feature_local _NORMALMAP
            #pragma shader_feature_local _ _ALPHATEST_ON _ALPHABLEND_ON _ALPHAPREMULTIPLY_ON
            #pragma shader_feature_local _METALLICGLOSSMAP
            #pragma shader_feature_local_fragment _SMOOTHNESS_TEXTURE_ALBEDO_CHANNEL_A
            #pragma shader_feature_local_fragment _DETAIL_MULX2
            #pragma shader_feature_local _PARALLAXMAP
            #pragma shader_feature_local_fragment _SPECULARHIGHLIGHTS_OFF
            #pragma multi_compile_fwdadd_fullshadows
            #pragma multi_compile_fog
            #include "UnityStandardCore.cginc"
            ENDCG
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            ZWrite On ZTest LEqual

            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vertShadowCaster
            #pragma fragment fragShadowCaster
            #pragma shader_feature_local _ _ALPHATEST_ON _ALPHABLEND_ON _ALPHAPREMULTIPLY_ON
            #pragma shader_feature_local _METALLICGLOSSMAP
            #pragma shader_feature_local_fragment _SMOOTHNESS_TEXTURE_ALBEDO_CHANNEL_A
            #pragma multi_compile_shadowcaster
            #pragma multi_compile_instancing
            #include "UnityStandardShadow.cginc"
            ENDCG
        }

        Pass
        {
            Name "META"
            Tags { "LightMode" = "Meta" }
            Cull Off

            CGPROGRAM
            #pragma vertex vert_meta
            #pragma fragment frag_meta
            #pragma shader_feature_fragment _EMISSION
            #pragma shader_feature_local _METALLICGLOSSMAP
            #pragma shader_feature_local_fragment _SMOOTHNESS_TEXTURE_ALBEDO_CHANNEL_A
            #pragma shader_feature_local_fragment _DETAIL_MULX2
            #pragma shader_feature EDITOR_VISUALIZATION
            #include "UnityStandardMeta.cginc"
            ENDCG
        }
    }
    FallBack "VertexLit"
    CustomEditor "AnyBake.LitShaderGUI"
}
