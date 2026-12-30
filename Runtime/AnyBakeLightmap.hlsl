// What AnyBake's own shaders do with a lightmap, in every format AnyBake and Bakery write. Define these before including it:
//   ANYBAKE_LIGHTMAP(uv)      float3, the lightmap's color, decoded         ANYBAKE_DIRECTION(uv)   float4, its direction map
//   ANYBAKE_AXIS(k, uv)       float4, _RNM0, _RNM1, _RNM2 as they are       ANYBAKE_DECODE(c)       float3, decodes an RNM map
//   ANYBAKE_SIZE              float4, 1 / width, 1 / height, width, height of the lightmap (only for _BICUBIC_LIGHTMAP)
#ifndef ANYBAKE_LIGHTMAP_INCLUDED
#define ANYBAKE_LIGHTMAP_INCLUDED

#include "Packages/com.imryuma.anybake/Runtime/AnyBakeMonoSH.hlsl"

// Smoothness lowered where the normal turns within a pixel, so that highlights do not flicker far away or in VR (Tokuyoshi and Kaplanyan 2019).
float AnyBakeSteady(float3 normalWS, float smoothness)
{
    float3 x = ddx(normalWS), y = ddy(normalWS);
    float rough = (1 - smoothness) * (1 - smoothness), wide = min(0.5 * (dot(x, x) + dot(y, y)), 0.18);
    return 1 - sqrt(sqrt(saturate(rough * rough + wide)));
}

#ifdef LIGHTMAP_ON
// Cubic B-spline filtering with four bilinear reads: no staircase on coarse lightmaps.
struct AnyBakeTaps { float4 x01, x23; float4 weight; };
AnyBakeTaps AnyBakeBicubic(float2 uv, float4 size)
{
    float2 at = uv * size.zw - 0.5, f = frac(at), i = at - f + 0.5, f2 = f * f, f3 = f2 * f;
    float2 w0 = (1 - 3 * f + 3 * f2 - f3) / 6, w1 = (4 - 6 * f2 + 3 * f3) / 6, w3 = f3 / 6, w2 = 1 - w0 - w1 - w3;
    float2 g0 = w0 + w1, g1 = w2 + w3, p0 = (i - 1 + w1 / g0) * size.xy, p1 = (i + 1 + w3 / g1) * size.xy;
    AnyBakeTaps t;
    t.x01 = float4(p0.x, p0.y, p1.x, p0.y); t.x23 = float4(p0.x, p1.y, p1.x, p1.y);
    t.weight = float4(g0.x * g0.y, g1.x * g0.y, g0.x * g1.y, g1.x * g1.y);
    return t;
}
#ifdef _BICUBIC_LIGHTMAP
#define ANYBAKE_READ(f) (f(t.x01.xy) * t.weight.x + f(t.x01.zw) * t.weight.y + f(t.x23.xy) * t.weight.z + f(t.x23.zw) * t.weight.w)
#else
#define ANYBAKE_READ(f) f(uv)
#endif

// Projects in gamma color space hand lightmaps over as they show: light only adds up once turned back.
#ifdef UNITY_COLORSPACE_GAMMA
float3 AnyBakeLinear(float3 c) { return pow(max(c, 0), 2.2); }
float3 AnyBakeShown(float3 c) { return pow(max(c, 0), 1 / 2.2); }
#else
#define AnyBakeLinear(c) (c)
#define AnyBakeShown(c) (c)
#endif

float3 AnyBakeColor0(float2 uv) { return AnyBakeLinear(ANYBAKE_LIGHTMAP(uv)); }
#if defined(DIRLIGHTMAP_COMBINED)
float4 AnyBakeColor1(float2 uv) { return ANYBAKE_DIRECTION(uv); }
#endif
#if defined(BAKERY_SH) || defined(BAKERY_RNM)
float bakeryLightmapMode; // set on each renderer by the AnyBake Storage: 3 SH, 2 RNM, 0 another format
float3 AnyBakeAxis0(float2 uv) { return ANYBAKE_AXIS(0, uv).rgb; }
float3 AnyBakeAxis1(float2 uv) { return ANYBAKE_AXIS(1, uv).rgb; }
float3 AnyBakeAxis2(float2 uv) { return ANYBAKE_AXIS(2, uv).rgb; }
float3 AnyBakeRnm0(float2 uv) { return AnyBakeLinear(ANYBAKE_DECODE(ANYBAKE_AXIS(0, uv))); }
float3 AnyBakeRnm1(float2 uv) { return AnyBakeLinear(ANYBAKE_DECODE(ANYBAKE_AXIS(1, uv))); }
float3 AnyBakeRnm2(float2 uv) { return AnyBakeLinear(ANYBAKE_DECODE(ANYBAKE_AXIS(2, uv))); }
#endif

// uv: in the lightmap. normalTS: from the normal map, for RNM. diffuse: the light, to multiply by the base color. specular: a highlight, to
// multiply by the reflectance.
void AnyBakeBaked(float2 uv, float3 normalWS, float3 normalTS, float3 viewDirWS, float smoothness, out float3 diffuse, out float3 specular)
{
    #ifdef _BICUBIC_LIGHTMAP
    AnyBakeTaps t = AnyBakeBicubic(uv, ANYBAKE_SIZE);
    #endif
    float3 n = normalize(normalWS), light = ANYBAKE_READ(AnyBakeColor0), ratio = 0;
    diffuse = light; specular = 0;
    bool read = false; // by its own maps; else the material is set to a format this object was not baked in
    #if defined(BAKERY_SH)
    if (bakeryLightmapMode == 3)
    {
        read = true;
        // The direction of each color's light: where it comes from, on average, along x, y and z.
        float3 x = ANYBAKE_READ(AnyBakeAxis0) * 2 - 1, y = ANYBAKE_READ(AnyBakeAxis1) * 2 - 1, z = ANYBAKE_READ(AnyBakeAxis2) * 2 - 1;
        diffuse = light * float3(AnyBakeMonoSHLight(float3(x.r, y.r, z.r), n), AnyBakeMonoSHLight(float3(x.g, y.g, z.g), n), AnyBakeMonoSHLight(float3(x.b, y.b, z.b), n));
        float3 share = light * float3(0.2126, 0.7152, 0.0722);
        ratio = float3(dot(x, share), dot(y, share), dot(z, share)) / max(share.r + share.g + share.b, 1e-6);
    }
    #elif defined(BAKERY_RNM)
    if (bakeryLightmapMode == 2)
    {
        read = true;
        // Half-Life 2's three directions, in tangent space.
        float3 w = saturate(float3(dot(float3(0.81649658, 0, 0.57735027), normalTS), dot(float3(-0.40824829, 0.70710678, 0.57735027), normalTS), dot(float3(-0.40824829, -0.70710678, 0.57735027), normalTS)));
        diffuse = ANYBAKE_READ(AnyBakeRnm0) * w.x + ANYBAKE_READ(AnyBakeRnm1) * w.y + ANYBAKE_READ(AnyBakeRnm2) * w.z;
    }
    #endif
    #ifdef DIRLIGHTMAP_COMBINED
    if (!read)
    {
        float4 d = ANYBAKE_READ(AnyBakeColor1);
        ratio = d.xyz * 2 - 1;
        #ifdef BAKERY_MONOSH
        diffuse = light * AnyBakeMonoSHLight(ratio, n);
        #else
        diffuse = light * (dot(n, d.xyz - 0.5) + 0.5) / max(1e-4, d.w); // Unity's own decoding
        #endif
    }
    #endif
    #if defined(_BAKED_SPECULAR) && !defined(_SPECULARHIGHLIGHTS_OFF)
    float3 flat;
    if (dot(ratio, ratio) > 1e-6) AnyBakeMonoSH(light, ratio * 0.5 + 0.5, n, viewDirWS, smoothness, flat, specular);
    #endif
    diffuse = AnyBakeShown(diffuse); specular = AnyBakeShown(specular);
}

// Reflections are dimmed where little light arrives: a probe seen from the middle of a room otherwise shines in its dark corners.
float AnyBakeReflectionOcclusion(float3 diffuse) { return saturate(sqrt(max(dot(diffuse, float3(0.2126, 0.7152, 0.0722)), 0) * 4)); }

#endif

#endif
