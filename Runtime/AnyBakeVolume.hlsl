// Reads AnyBake Volumes (and Bakery Volumes: same layout and names) in your own shaders.
//   Hand-written shader:  #include "Packages/com.imryuma.anybake/Runtime/AnyBakeVolume.hlsl"
//                         float3 irradiance = AnyBakeVolumeIrradiance(positionWS, normalWS);  // multiply by albedo
//                         (HDRP's positions are relative to the camera: pass GetAbsolutePositionWS(positionWS))
//   Shader Graph:         Custom Function node, Type File, this file, Name AnyBakeVolume,
//                         inputs PositionWS (Vector3, a Position node set to Absolute World), NormalWS (Vector3), output Irradiance (Vector3).
// A renderer bound to a local volume reads it; everything else reads the global volume. Linear color space.
#ifndef ANYBAKE_VOLUME_INCLUDED
#define ANYBAKE_VOLUME_INCLUDED

Texture3D _Volume0, _Volume1, _Volume2;
SamplerState sampler_Volume0;
float3 _VolumeMin, _VolumeInvSize, _GlobalVolumeMin, _GlobalVolumeInvSize;
float2 _VolumeRY, _GlobalVolumeRY; // sine and cosine of a turned volume's angle; 0, 0 where nothing set them

// L1 spherical harmonics evaluated without the dark ringing of the linear form (Geomerics), as Bakery's shaders do.
float AnyBakeVolumeL1(float l0, float3 l1, float3 n)
{
    if (l0 <= 0) return 0;
    float len = 0.5 * length(l1);
    if (len <= 1e-6) return l0;
    float ratio = len / l0;
    float q = saturate(dot(l1 / (2 * len), n) * 0.5 + 0.5);
    float p = 1 + 2 * ratio;
    float a = (1 - ratio) / (1 + ratio);
    return l0 * (a + (1 - a) * (p + 1) * pow(q, p));
}

float3 AnyBakeVolumeIrradiance(float3 positionWS, float3 normalWS)
{
    // Unbound renderers have 0 here (Bakery's own materials default to a huge value): both mean "use the global volume".
    bool global = _VolumeInvSize.x <= 0 || _VolumeInvSize.x > 1000000;
    float3 from = positionWS - (global ? _GlobalVolumeMin : _VolumeMin);
    float2 sc = global ? _GlobalVolumeRY : _VolumeRY;
    if (any(sc)) from.xz = float2(sc.y * from.x - sc.x * from.z, sc.x * from.x + sc.y * from.z);
    float3 uvw = from * (global ? _GlobalVolumeInvSize : _VolumeInvSize);
    float4 t0 = _Volume0.SampleLevel(sampler_Volume0, uvw, 0);
    float4 t1 = _Volume1.SampleLevel(sampler_Volume0, uvw, 0);
    float4 t2 = _Volume2.SampleLevel(sampler_Volume0, uvw, 0);
    float3 n = normalize(normalWS);
    return float3(AnyBakeVolumeL1(t0.r, float3(t1.r, t2.r, t0.a), n),
                  AnyBakeVolumeL1(t0.g, float3(t1.g, t2.g, t1.a), n),
                  AnyBakeVolumeL1(t0.b, float3(t1.b, t2.b, t2.a), n));
}

// Shader Graph Custom Function entry points.
void AnyBakeVolume_float(float3 PositionWS, float3 NormalWS, out float3 Irradiance) { Irradiance = AnyBakeVolumeIrradiance(PositionWS, NormalWS); }
void AnyBakeVolume_half(half3 PositionWS, half3 NormalWS, out half3 Irradiance) { Irradiance = (half3)AnyBakeVolumeIrradiance(PositionWS, NormalWS); }

#endif
