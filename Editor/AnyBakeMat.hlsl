// Materials, shared by the path tracer (AnyBakeCore.hlsl) and the hardware any-hit shader (AnyBakeHit.shader).
struct TriUV { float4 uv01, uv2m; };            // uv of vertex 0 and 1; uv of vertex 2, material index
// emission.w: flags, 1: Double Sided GI, 2: renderer with Cast Shadows Off, the rest / 4: its LOD group when lower LODs have lightmaps (0: none).
struct Mat { float4 albedo, emission, st, slices; }; // colors, texture tiling/offset, slices of _Tex (albedo, emission) + alpha cutoff + specular part of the bounce color
StructuredBuffer<TriUV> _TriUVs;
StructuredBuffer<Mat> _Mats;
Texture2DArray<float4> _Tex; // material textures, slice 0 is white
SamplerState sampler_linear_repeat;

float2 MatUV(TriUV tu, Mat m, float2 bary)
{
    return (tu.uv01.xy * (1 - bary.x - bary.y) + tu.uv01.zw * bary.x + tu.uv2m.xy * bary.y) * m.st.xy + m.st.zw;
}

uint MixBits(uint h) { h ^= h >> 16; h *= 0x7FEB352Du; h ^= h >> 15; h *= 0x846CA68Bu; h ^= h >> 16; return h; }

// True when the material lets the ray through at this point of triangle prim: alpha cutout below its cutoff; transparent
// (cutoff -1) at random with probability 1 - alpha, so many rays carry 1 - alpha of the light, as in Unity's bake.
// ray: + 1 for a shadow ray to a light: as in Unity's bake, only those pass a renderer with Cast Shadows Off. + 2: transparent
// surfaces stop it. The rest / 4: the LOD
// group of the lower LOD the ray leaves, whose own LOD 0 (around it) does not block it.
bool Cut(int prim, float2 bary, uint ray)
{
    TriUV tu = _TriUVs[prim];
    Mat m = _Mats[(int)tu.uv2m.z];
    uint flags = (uint)m.emission.w;
    if ((ray & 1) && (flags & 2) || (ray >> 2) && (ray >> 2) == flags >> 2) return true;
    if (m.slices.z == 0 || m.slices.z < 0 && (ray & 2)) return false;
    float a = m.albedo.a * _Tex.SampleLevel(sampler_linear_repeat, float3(MatUV(tu, m, bary), m.slices.x), 0).a;
    if (m.slices.z > 0) return a < m.slices.z;
    // The hit point itself is the random seed: no state reaches the any-hit shader, and every ray hits somewhere else.
    uint h = MixBits((uint)prim);
    h = MixBits(h ^ asuint(bary.x));
    h = MixBits(h ^ asuint(bary.y));
    return h * (1.0 / 4294967296.0) >= a;
}
