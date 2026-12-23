// Reads MonoSH lightmaps (AnyBake's Directional: MonoSH, and Bakery's) in your own shaders: light with relief, and highlights.
//   Hand-written shader:  #include "Packages/com.imryuma.anybake/Runtime/AnyBakeMonoSH.hlsl"   after the pipeline's own includes
//                         AnyBakeMonoSH(lightmapColor, directionMap.rgb, normalWS, viewDirWS, smoothness, diffuse, specular);
//   Shader Graph (URP):   Custom Function node, Type File, this file, Name AnyBakeMonoSH, inputs LightmapUV (Vector2, UV1), NormalWS, ViewDirWS
//                         (Vector3, world space), Smoothness (Float), outputs Diffuse, Specular (Vector3).
// A Lit shader already shows the diffuse part: add Specular x the material's reflectance (0.04 for non-metals, the base color for metals)
// to its Emission. An Unlit one: Diffuse x base color + that. Units as the pipeline's own lights (a surface facing light 1 shows its color).
#ifndef ANYBAKE_MONOSH_INCLUDED
#define ANYBAKE_MONOSH_INCLUDED

// L1 spherical harmonics towards n, without the dark ringing of the linear form (Geomerics). ratio: L1 / (2 L0), as the map holds it.
float AnyBakeMonoSHLight(float3 ratio, float3 n)
{
    float r = min(length(ratio), 0.999);
    if (r < 1e-4) return 1;
    float q = saturate(dot(ratio, n) / length(ratio) * 0.5 + 0.5), p = 1 + 2 * r, a = (1 - r) / (1 + r);
    return a + (1 - a) * (p + 1) * pow(q, p);
}

void AnyBakeMonoSH(float3 lightmap, float3 direction, float3 normalWS, float3 viewDirWS, float smoothness, out float3 diffuse, out float3 specular)
{
    float3 n = normalize(normalWS), ratio = direction * 2 - 1;
    diffuse = lightmap * AnyBakeMonoSHLight(ratio, n);
    // Highlight of one light where most of it comes from, blurred by how spread out it is, shaped as URP's.
    float focus = saturate(length(ratio));
    float3 l = ratio / max(length(ratio), 1e-4), h = normalize(l + normalize(viewDirWS));
    float rough = 1 - smoothness * sqrt(focus);
    rough = max(rough * rough, 0.01);
    float nh = saturate(dot(n, h)), lh = saturate(dot(l, h)), d = nh * nh * (rough * rough - 1) + 1.00001;
    float shape = rough * rough / (d * d * max(0.1, lh * lh) * (rough * 4 + 2));
    specular = lightmap * AnyBakeMonoSHLight(ratio, l) * focus * saturate(dot(n, l)) * min(shape, 100);
}

// Shader Graph entry points.
void AnyBakeMonoSH_float(float2 LightmapUV, float3 NormalWS, float3 ViewDirWS, float Smoothness, out float3 Diffuse, out float3 Specular)
{
    Diffuse = 0; Specular = 0;
#if defined(LIGHTMAP_ON) && defined(DIRLIGHTMAP_COMBINED) && defined(UNIVERSAL_PIPELINE_CORE_INCLUDED) && !defined(SHADERGRAPH_PREVIEW)
    float2 uv = LightmapUV * unity_LightmapST.xy + unity_LightmapST.zw;
    float4 color = SAMPLE_TEXTURE2D(unity_Lightmap, samplerunity_Lightmap, uv);
    #ifdef UNITY_LIGHTMAP_FULL_HDR
    float3 lightmap = color.rgb;
    #else
    float3 lightmap = DecodeLightmap(color, float4(LIGHTMAP_HDR_MULTIPLIER, LIGHTMAP_HDR_EXPONENT, 0, 0));
    #endif
    AnyBakeMonoSH(lightmap, SAMPLE_TEXTURE2D(unity_LightmapInd, samplerunity_Lightmap, uv).rgb, NormalWS, ViewDirWS, Smoothness, Diffuse, Specular);
#endif
}
void AnyBakeMonoSH_half(half2 LightmapUV, half3 NormalWS, half3 ViewDirWS, half Smoothness, out half3 Diffuse, out half3 Specular)
{
    float3 d, s;
    AnyBakeMonoSH_float(LightmapUV, NormalWS, ViewDirWS, Smoothness, d, s);
    Diffuse = (half3)d; Specular = (half3)s;
}

#endif
