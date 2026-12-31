// AnyBake's own shader for URP 12 and newer: URP's Lit, with everything AnyBake bakes. Same property names, so that a material keeps its look when
// it changes shader (but for its specular workflow, which is left out). For the built-in pipeline: AnyBakeStandard.shader.
Shader "AnyBake/URP Lit"
{
    Properties
    {
        [MainTexture] _BaseMap ("Albedo", 2D) = "white" {}
        [MainColor] _BaseColor ("Color", Color) = (1, 1, 1, 1)
        _Cutoff ("Alpha Cutoff", Range(0, 1)) = 0.5
        _Smoothness ("Smoothness", Range(0, 1)) = 0.5
        [Enum(Metallic Alpha, 0, Albedo Alpha, 1)] _SmoothnessTextureChannel ("Smoothness From", Float) = 0
        _Metallic ("Metallic", Range(0, 1)) = 0
        _MetallicGlossMap ("Metallic", 2D) = "white" {}
        _BumpScale ("Scale", Float) = 1
        [Normal] _BumpMap ("Normal Map", 2D) = "bump" {}
        _Parallax ("Height Scale", Range(0.005, 0.08)) = 0.005
        _ParallaxMap ("Height Map", 2D) = "black" {}
        _OcclusionStrength ("Strength", Range(0, 1)) = 1
        _OcclusionMap ("Occlusion", 2D) = "white" {}
        [HDR] _EmissionColor ("Color", Color) = (0, 0, 0)
        _EmissionMap ("Emission", 2D) = "white" {}
        _DetailMask ("Detail Mask", 2D) = "white" {}
        _DetailAlbedoMapScale ("Scale", Range(0, 2)) = 1
        _DetailAlbedoMap ("Detail Albedo x2", 2D) = "linearGrey" {}
        _DetailNormalMapScale ("Scale", Range(0, 2)) = 1
        [Normal] _DetailNormalMap ("Detail Normal", 2D) = "bump" {}

        [HideInInspector] _SpecularHighlights ("Specular Highlights", Float) = 1
        [HideInInspector] _EnvironmentReflections ("Reflections", Float) = 1
        [HideInInspector] _BakeryMode ("Directional", Float) = 0 // 0 none or Dominant Direction, 1 SH, 2 RNM, 3 MonoSH
        [HideInInspector] _BakedSpecular ("Highlights From Baked Light", Float) = 1
        [HideInInspector] _BicubicLightmap ("Smooth Lightmap", Float) = 0
        [HideInInspector] _DimReflections ("Dim Reflections In The Dark", Float) = 0
        [HideInInspector] _SteadyHighlights ("Steady Highlights", Float) = 1
        [HideInInspector] _BAKERY_VOLUME ("Volume", Float) = 0

        [HideInInspector] _Surface ("Surface", Float) = 0
        [HideInInspector] _Blend ("Blend", Float) = 0
        [HideInInspector] _AlphaClip ("Alpha Clip", Float) = 0
        [HideInInspector] _SrcBlend ("Src", Float) = 1
        [HideInInspector] _DstBlend ("Dst", Float) = 0
        [HideInInspector] _ZWrite ("ZWrite", Float) = 1
        [HideInInspector] _Cull ("Cull", Float) = 2
        [HideInInspector] _ReceiveShadows ("Receive Shadows", Float) = 1

        // Read by URP's own code, which this shader shares.
        [HideInInspector] _SpecColor ("Specular", Color) = (0.2, 0.2, 0.2)
        [HideInInspector] _ClearCoatMask ("", Float) = 0
        [HideInInspector] _ClearCoatSmoothness ("", Float) = 0
        [HideInInspector] [NoScaleOffset] unity_Lightmaps ("unity_Lightmaps", 2DArray) = "" {}
        [HideInInspector] [NoScaleOffset] unity_LightmapsInd ("unity_LightmapsInd", 2DArray) = "" {}
        [HideInInspector] [NoScaleOffset] unity_ShadowMasks ("unity_ShadowMasks", 2DArray) = "" {}
    }
    SubShader
    {
        PackageRequirements { "com.unity.render-pipelines.universal" : "12.0" }
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "UniversalMaterialType" = "Lit" "IgnoreProjector" = "True" }
        LOD 300

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForwardOnly" } // in the deferred renderer too: its G-buffer has no room for the highlights
            Blend [_SrcBlend] [_DstBlend]
            ZWrite [_ZWrite]
            Cull [_Cull]

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex LitPassVertex
            #pragma fragment Frag

            #pragma shader_feature_local _NORMALMAP
            #pragma shader_feature_local _RECEIVE_SHADOWS_OFF
            #pragma shader_feature_local _PARALLAXMAP
            #pragma shader_feature_local _ _DETAIL_MULX2 _DETAIL_SCALED
            #pragma shader_feature_local_fragment _SURFACE_TYPE_TRANSPARENT
            #pragma shader_feature_local_fragment _ALPHATEST_ON
            #pragma shader_feature_local_fragment _ _ALPHAPREMULTIPLY_ON _ALPHAMODULATE_ON
            #pragma shader_feature_local_fragment _EMISSION
            #pragma shader_feature_local_fragment _METALLICSPECGLOSSMAP
            #pragma shader_feature_local_fragment _SMOOTHNESS_TEXTURE_ALBEDO_CHANNEL_A
            #pragma shader_feature_local_fragment _OCCLUSIONMAP
            #pragma shader_feature_local_fragment _SPECULARHIGHLIGHTS_OFF
            #pragma shader_feature_local_fragment _ENVIRONMENTREFLECTIONS_OFF
            #pragma shader_feature_local_fragment _ BAKERY_MONOSH BAKERY_SH BAKERY_RNM
            #pragma shader_feature_local_fragment _BAKED_SPECULAR
            #pragma shader_feature_local_fragment _BICUBIC_LIGHTMAP
            #pragma shader_feature_local_fragment _DIM_REFLECTIONS
            #pragma shader_feature_local_fragment _STEADY_HIGHLIGHTS
            #pragma shader_feature_local_fragment BAKERY_VOLUME

            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BLENDING
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BOX_PROJECTION
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile _ _LIGHT_LAYERS
            #pragma multi_compile _ LOD_FADE_CROSSFADE
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
            #pragma multi_compile_fragment _ _DBUFFER_MRT1 _DBUFFER_MRT2 _DBUFFER_MRT3
            #pragma multi_compile_fragment _ _LIGHT_COOKIES
            #pragma multi_compile _ _FORWARD_PLUS _CLUSTER_LIGHT_LOOP
            #pragma multi_compile _ LIGHTMAP_SHADOW_MIXING
            #pragma multi_compile _ SHADOWS_SHADOWMASK
            #pragma multi_compile _ DIRLIGHTMAP_COMBINED
            #pragma multi_compile _ LIGHTMAP_ON
            #pragma multi_compile_fragment _ PROBE_VOLUMES_L1 PROBE_VOLUMES_L2
            #pragma multi_compile_fog
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/Shaders/LitInput.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/LitForwardPass.hlsl"

            #ifdef LIGHTMAP_ON
                float3 AnyBakeDecode(float4 c)
                {
                    #ifdef UNITY_LIGHTMAP_FULL_HDR
                    return c.rgb;
                    #else
                    return DecodeLightmap(c, half4(LIGHTMAP_HDR_MULTIPLIER, LIGHTMAP_HDR_EXPONENT, 0, 0));
                    #endif
                }
                float4 AnyBakeSize() { float w, h; unity_Lightmap.GetDimensions(w, h); return float4(1 / w, 1 / h, w, h); }
                #define ANYBAKE_LIGHTMAP(uv) AnyBakeDecode(SAMPLE_TEXTURE2D(unity_Lightmap, samplerunity_Lightmap, uv))
                #define ANYBAKE_DIRECTION(uv) SAMPLE_TEXTURE2D(unity_LightmapInd, samplerunity_Lightmap, uv)
                #define ANYBAKE_AXIS(k, uv) SAMPLE_TEXTURE2D(_RNM##k, samplerunity_Lightmap, uv)
                #define ANYBAKE_DECODE(c) AnyBakeDecode(c)
                #define ANYBAKE_SIZE AnyBakeSize()
                #if defined(BAKERY_SH) || defined(BAKERY_RNM)
                TEXTURE2D(_RNM0); TEXTURE2D(_RNM1); TEXTURE2D(_RNM2);
                #endif
            #elif defined(BAKERY_VOLUME)
                #include "Packages/com.imryuma.anybake/Runtime/AnyBakeVolume.hlsl"
            #endif
            #include "Packages/com.imryuma.anybake/Runtime/AnyBakeLightmap.hlsl"

            half4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                #if defined(LOD_FADE_CROSSFADE) && UNITY_VERSION >= 202220
                LODFadeCrossFade(input.positionCS);
                #endif
                #ifdef _PARALLAXMAP
                    #ifdef REQUIRES_TANGENT_SPACE_VIEW_DIR_INTERPOLATOR
                    half3 viewTS = input.viewDirTS;
                    #else
                    half3 viewTS = GetViewDirectionTangentSpace(input.tangentWS, input.normalWS, GetWorldSpaceNormalizeViewDir(input.positionWS));
                    #endif
                ApplyPerPixelDisplacement(viewTS, input.uv);
                #endif
                SurfaceData surface;
                InitializeStandardLitSurfaceData(input.uv, surface);
                InputData data;
                InitializeInputData(input, surface.normalTS, data);
                #ifdef _DBUFFER
                ApplyDecalToSurfaceData(input.positionCS, surface, data);
                #endif
                #if UNITY_VERSION >= 600000
                InitializeBakedGIData(input, data);
                #endif

                #ifdef _STEADY_HIGHLIGHTS
                surface.smoothness = AnyBakeSteady(data.normalWS, surface.smoothness);
                #endif

                #ifdef LIGHTMAP_ON
                float3 diffuse, specular;
                AnyBakeBaked(input.staticLightmapUV, data.normalWS, surface.normalTS, data.viewDirectionWS, surface.smoothness, diffuse, specular);
                data.bakedGI = diffuse;
                surface.emission += specular * lerp(0.04, surface.albedo, surface.metallic) * surface.occlusion;
                    #if defined(_DIM_REFLECTIONS) && (!defined(LIGHTMAP_SHADOW_MIXING) || defined(SHADOWS_SHADOWMASK)) // not in Subtractive: URP takes the sun's shadow out of bakedGI
                    // URP darkens baked light and reflections by the same factor: the baked light gets back what only the reflections should lose.
                    half before = CreateAmbientOcclusionFactor(data.normalizedScreenSpaceUV, surface.occlusion).indirectAmbientOcclusion;
                    surface.occlusion *= max(AnyBakeReflectionOcclusion(diffuse), 0.02);
                    data.bakedGI *= before / max(CreateAmbientOcclusionFactor(data.normalizedScreenSpaceUV, surface.occlusion).indirectAmbientOcclusion, 1e-3);
                    #endif
                #elif defined(BAKERY_VOLUME)
                data.bakedGI = AnyBakeVolumeIrradiance(data.positionWS, data.normalWS);
                #endif

                #if UNITY_VERSION >= 70000000 && (defined(LIGHTMAP_ON) || defined(BAKERY_VOLUME)) // Unity 7's URP divides every diffuse light by pi
                data.bakedGI *= PI;
                #endif
                half4 color = UniversalFragmentPBR(data, surface);
                color.rgb = MixFog(color.rgb, data.fogCoord);
                color.a = _Surface > 0.5 ? color.a : 1;
                return color;
            }
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            ZWrite On ZTest LEqual ColorMask 0
            Cull [_Cull]

            HLSLPROGRAM
            #pragma vertex ShadowPassVertex
            #pragma fragment ShadowPassFragment
            #pragma shader_feature_local _ALPHATEST_ON
            #pragma shader_feature_local_fragment _SMOOTHNESS_TEXTURE_ALBEDO_CHANNEL_A
            #pragma multi_compile _ LOD_FADE_CROSSFADE
            #pragma multi_compile_instancing
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            #include "Packages/com.unity.render-pipelines.universal/Shaders/LitInput.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/ShadowCasterPass.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ZWrite On ColorMask R
            Cull [_Cull]

            HLSLPROGRAM
            #pragma vertex DepthOnlyVertex
            #pragma fragment DepthOnlyFragment
            #pragma shader_feature_local _ALPHATEST_ON
            #pragma shader_feature_local_fragment _SMOOTHNESS_TEXTURE_ALBEDO_CHANNEL_A
            #pragma multi_compile _ LOD_FADE_CROSSFADE
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/Shaders/LitInput.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/DepthOnlyPass.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormalsOnly" }
            ZWrite On
            Cull [_Cull]

            HLSLPROGRAM
            #pragma vertex DepthNormalsVertex
            #pragma fragment DepthNormalsFragment
            #pragma shader_feature_local _NORMALMAP
            #pragma shader_feature_local _ALPHATEST_ON
            #pragma shader_feature_local_fragment _SMOOTHNESS_TEXTURE_ALBEDO_CHANNEL_A
            #pragma multi_compile _ LOD_FADE_CROSSFADE
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/Shaders/LitInput.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/LitDepthNormalsPass.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "Meta"
            Tags { "LightMode" = "Meta" }
            Cull Off

            HLSLPROGRAM
            #pragma vertex UniversalVertexMeta
            #pragma fragment UniversalFragmentMetaLit
            #pragma shader_feature_local_fragment _EMISSION
            #pragma shader_feature_local_fragment _METALLICSPECGLOSSMAP
            #pragma shader_feature_local_fragment _ALPHATEST_ON
            #pragma shader_feature_local_fragment _SMOOTHNESS_TEXTURE_ALBEDO_CHANNEL_A
            #pragma shader_feature EDITOR_VISUALIZATION
            #include "Packages/com.unity.render-pipelines.universal/Shaders/LitInput.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/LitMetaPass.hlsl"
            ENDHLSL
        }
    }
    FallBack "Hidden/InternalErrorShader"
    CustomEditor "AnyBake.LitShaderGUI"
}
