// Materials, shared by the path tracer (AnyBakeCore.hlsl) and the hardware any-hit shader (AnyBakeHit.shader).
struct TriUV { float4 uv01, uv2m; };            // uv of vertex 0 and 1; uv of vertex 2, material index
// emission.w: flags, 1: Double Sided GI, 2: renderer with Cast Shadows Off, the rest / 4: its LOD group when lower LODs have lightmaps (0: none).
struct Mat { float4 albedo, emission, st, slices; }; // colors, texture tiling/offset, slices of _Tex (albedo, emission) + alpha cutoff (see Cut) + specular part of the bounce color
StructuredBuffer<TriUV> _TriUVs;
StructuredBuffer<Mat> _Mats;
Texture2DArray<float4> _Tex; // material textures, slice 0 is white
SamplerState sampler_linear_repeat;

float2 MatUV(TriUV tu, Mat m, float2 bary)
{
    return (tu.uv01.xy * (1 - bary.x - bary.y) + tu.uv01.zw * bary.x + tu.uv2m.xy * bary.y) * m.st.xy + m.st.zw;
}

// Added to the number of the triangle where a ray stops, when colored glass let it through on the way or behind it: see Hit.
#define TINTED 0x40000000

uint MixBits(uint h) { h ^= h >> 16; h *= 0x7FEB352Du; h ^= h >> 15; h *= 0x846CA68Bu; h ^= h >> 16; return h; }

// True when the material lets the ray through at this point of triangle prim: alpha cutout below its cutoff; transparent
// (cutoff -1) at random with probability 1 - alpha, so many rays carry 1 - alpha of the light, as in Unity's bake.
// Colored glass (cutoff -2 - slice of its _TransparencyLM, tiling included): the share of its strongest color, and tint takes the color.
// ray: + 1 for a shadow ray to a light: as in Unity's bake, only those pass a renderer with Cast Shadows Off. + 2: transparent
// surfaces stop it. The rest / 4: the LOD
// group of the lower LOD the ray leaves, whose own LOD 0 (around it) does not block it.
bool Cut(int prim, float2 bary, uint ray, inout float3 tint)
{
    TriUV tu = _TriUVs[prim];
    Mat m = _Mats[(int)tu.uv2m.z];
    uint flags = (uint)m.emission.w;
    if ((ray & 1) && (flags & 2) || (ray >> 2) && (ray >> 2) == flags >> 2) return true;
    if (m.slices.z == 0 || m.slices.z < 0 && (ray & 2)) return false;
    float3 through = 1;
    float a;
    if (m.slices.z < -1)
    {
        through = _Tex.SampleLevel(sampler_linear_repeat, float3(tu.uv01.xy * (1 - bary.x - bary.y) + tu.uv01.zw * bary.x + tu.uv2m.xy * bary.y, -2 - m.slices.z), 0).rgb;
        float most = max(through.r, max(through.g, through.b));
        a = 1 - most;
        through /= max(most, 1e-6);
    }
    else a = m.albedo.a * _Tex.SampleLevel(sampler_linear_repeat, float3(MatUV(tu, m, bary), m.slices.x), 0).a;
    if (m.slices.z > 0) return a < m.slices.z;
    if (ray & 1) { tint *= through * (1 - a); return a < 1; } // on the way to a light the exact share goes through: no noise
    // The hit point itself is the random seed: no state reaches the any-hit shader, and every ray hits somewhere else.
    uint h = MixBits((uint)prim);
    h = MixBits(h ^ asuint(bary.x));
    h = MixBits(h ^ asuint(bary.y));
    if (h * (1.0 / 4294967296.0) < a) return false;
    tint *= through;
    return true;
}
