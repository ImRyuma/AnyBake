// Shared by AnyBake.compute (software BVH) and AnyBakeRT.raytrace (hardware ray tracing).

// Layouts must match Bvh.cs / Baker.cs.
struct Node { float4 mnx, mny, mnz, mxx, mxy, mxz; int4 child; };
struct Tri { float4 v0, e1, e2; }; // e1.w: see Joined
#include "AnyBakeMat.hlsl"
// pos.w: 0 directional (pos.xyz = direction to light), 1 point, 2 spot, 3 rectangle, 4 disc (pos.xyz = center). color.w: range.
// HDRP spot shapes: 1.5 pyramid (a point light; u, v: local x, y over the tangent of each half angle), -1 box (as directional;
// u, v: local x, y over the half size, u.w, v.w: minus the origin's coordinate on each, flags.y: the origin along dir, dir.w: range).
// dir: forward + cos(outer) for spots, forward + area for rectangles and discs. flags.x: 1 = bake direct light (2: Subtractive), flags.y: cos(inner).
// u, v: rectangle half-extent axes (disc: radius axes). Other lights: u.w = shadow softness (radius; directional: at distance 1). ind: color for bounced light (Indirect Multiplier),
// ind.w: shadowmask channel of a mixed light (-1: none). flags.z: 1 = casts shadows, + 2 x (number of its cookie, from 1).
// flags.w: how it fades with distance. 1 built-in pipeline, 0 the others; lights switched from Bakery: 2, or 3 + minimum radius squared (Physical Falloff).
struct Light { float4 pos, color, dir, flags, u, v, ind; };

#ifdef ANYBAKE_RT
struct Payload { float t; int prim; float2 bary; };
RaytracingAccelerationStructure _Scene;
#else
StructuredBuffer<Node> _Nodes;
#endif
StructuredBuffer<Tri> _Tris;
StructuredBuffer<Light> _Lights;
// Light cookies. x, y: the light's local axes, scaled so that they give -1..1 across the cookie (directional and box lights: of the
// position, w: offset; spots and pyramids: of the direction over its part along the axis; point lights: of the direction).
// tex.x: first slice in _CookieTex (point lights: of 6 cube faces), tex.y: 1 = the cookie repeats, tex.z: 1 = it has an alpha channel.
struct CookieAxes { float4 x, y, tex; };
StructuredBuffer<CookieAxes> _Cookies;
Texture2DArray<float4> _CookieTex;
// Lights by place. _LightIds holds lists: a length, then that many light numbers. The list at 0 is tested everywhere; a hash
// table of cubic cells (xyz: cell, w: where its list starts, 0: empty slot) gives the lights whose range reaches each cell.
StructuredBuffer<int4> _LightCells;
StructuredBuffer<uint> _LightIds;
float4 _LightGrid; // x: 1 / cell size (0: no grid), y: table size - 1
StructuredBuffer<float2> _Emit; // emissive triangles: (triangle, running sum of their chance to be picked)
int _EmitCount;
Texture2D<float4> _Pos, _Nrm;
Texture2D<float4> _Tan; // RNM only: the mesh's tangent, w: which side the bitangent is on
RWTexture2D<float4> _Accum, _Direct; // bounced light (sum, sample count); light straight from the lamps (sum, back-face hits)
RWTexture2D<float4> _DirAcc;         // directions light arrives from, weighted by brightness (sum, total weight)
RWTexture2DArray<float4> _Axes;      // SH and RNM: the light once per axis, times how much it comes along it (rgb, 3 slices); alpha: all of the light, r, g, b
RWTexture2D<float4> _Mask;           // shadowmask: how much of each mixed light's channel reaches the texel (sum)
RWTexture2D<float4> _Occ;            // ambient occlusion: rays blocked within _AO.x (sum in r)
float4 _AO;                          // x: ambient occlusion max distance, 0: off
static uint gGroup;                  // LOD group of the lower LOD the current ray leaves, 0 for none (see Cut)
static float3 gTint = 1;             // what the colored glass the last Hit() ray went through leaves of the light
static float4 gMask;                 // Direct() adds the visibility of shadowmask lights here
TextureCube<float4> _SkyCube;
int _Samples, _Bounces; // _Bounces -1: none, but the light straight from glowing surfaces, as Unity 6 bakes 0 bounces
// A texel is taken for one inside or behind geometry, and filled from its neighbors, when more than this share of its rays hit the back
// of surfaces and no lamp reaches it. Under a ceiling made of one face, seen from behind, lamps are as real as anywhere.
#define BURIED 0.5
int _OriginX, _OriginY; // first texel of the tile this pass covers
StructuredBuffer<uint> _Quota; // samples each block of QUOTA_BLOCK x QUOTA_BLOCK texels should reach, row by row
int _QuotaWidth;               // blocks in a row, 0: every texel gets every sample
#define QUOTA_BLOCK 16
StructuredBuffer<uint> _Blocks; // the blocks that still need samples, which a pass takes side by side: in their own places, most of the card would wait
int _BlockCount, _BlockRow;     // how many, and how many of them in a row
int _Probe; // above 0: texels are light probe samples, see BakeTexel; the number of directions a probe looks in
float4 _SkyTop, _SkyMid, _SkyBot; // gradient sky; _SkyTop.a = the skybox's Intensity Multiplier
int _UseSkyCube;
StructuredBuffer<float> _SkyCdf; // running sum of the chance to aim at each texel of the sky cube (its light), face after face
int _SkyRes;                     // texels along the side of a face, 0: the sky is even enough to be found by bounce rays alone
float4 _GI; // x: indirect intensity, y: 1 / albedo boost (Unity's Lighting settings of the same names), z: samples per direct light sample, w: 1 = MonoSH, 2 = SH, 3 = RNM

#define MISS 1e30

uint Pcg(inout uint s)
{
    s = s * 747796405u + 2891336453u;
    uint w = ((s >> ((s >> 28u) + 4u)) ^ s) * 277803737u;
    return (w >> 22u) ^ w;
}
float Rnd(inout uint s) { return Pcg(s) * (1.0 / 4294967296.0); }

// Each sample of a texel has a sequence of its own, unrelated to its neighbors'.
uint Seed(uint2 id, uint i)
{
    uint a = id.x + id.y * 8192u;
    return Pcg(a) ^ (Pcg(i) * 2654435769u);
}

// Rays start this far off a surface: about 8 times what a float can tell apart at p.
float Eps(float3 p) { return max(1e-4, 1e-6 * max(abs(p.x), max(abs(p.y), abs(p.z)))); }

// Point i of a texel's own 2D Sobol sequence, Owen scrambled (Burley 2020, "Practical Hash-based Owen Scrambling"): the points of
// a texel spread evenly however many there are, which bakes with 19% (a room) to 49% (outdoors) less error than random ones at 256 samples.
uint Owen(uint x, uint seed) // x: bits reversed
{
    x += seed; x ^= x * 0x6c50b47cu; x ^= x * 0xb82f1e52u; x ^= x * 0xc7afe638u; x ^= x * 0x8d22f6e6u;
    return x;
}
float2 Sobol(uint i, uint seed)
{
    i = reversebits(Owen(reversebits(i), seed)); // shuffled order
    uint y = i; // the second dimension, bits reversed
    y ^= y >> 16; y ^= (y >> 8) & 0x00FF00FFu; y ^= (y >> 4) & 0x0F0F0F0Fu; y ^= (y >> 2) & 0x33333333u; y ^= (y >> 1) & 0x55555555u;
    uint2 u = uint2(reversebits(Owen(i, MixBits(seed ^ 1))), reversebits(Owen(y, MixBits(seed ^ 2))));
    return (u >> 8) * (1.0 / 16777216.0);
}

float3 Sphere(float2 u)
{
    float a = 6.2831853 * u.x, z = 2 * u.y - 1, r = sqrt(max(0, 1 - z * z));
    return float3(r * cos(a), r * sin(a), z);
}

float3 Sphere(inout uint s) { float a = Rnd(s); return Sphere(float2(a, Rnd(s))); } // random point on the unit sphere

float3 CosDir(float3 n, float3 onSphere)
{
    float3 v = n + onSphere;
    return dot(v, v) < 1e-8 ? n : normalize(v);
}

// A metal the path is on: the way it came from, and how rough (GGX alpha), 0 for everything else.
static float4 gMetal = 0;

// Where a metal sends a ray on (visible normals, Dupuy and Benyoub 2023). keep: what its own bumps leave of the light.
float3 MetalDir(float3 n, float2 u, out float keep)
{
    float a = gMetal.w;
    float3 v = -gMetal.xyz, T = normalize(cross(abs(n.y) < 0.9 ? float3(0, 1, 0) : float3(1, 0, 0), n)), B = cross(n, T);
    float3 s = normalize(float3(dot(v, T) * a, dot(v, B) * a, dot(v, n)));
    float f = 6.2831853 * u.x, z = (1 - u.y) * (1 + s.z) - s.z, q = sqrt(saturate(1 - z * z));
    float3 h = float3(q * cos(f), q * sin(f), z) + s;
    h = normalize(float3(h.xy * a, max(h.z, 1e-6)));
    float3 d = reflect(gMetal.xyz, T * h.x + B * h.y + n * h.z);
    float c = dot(d, n);
    keep = c > 0 ? 2 * c / (c + sqrt(a * a + (1 - a * a) * c * c)) : 0;
    return d;
}

// Light arriving from L on a metal, as a share of what a white matte surface sends the same way.
// shortcut: a lamp's highlight is at least as wide as on brushed metal, or few paths would find it. Upgrade if sharp caustics are asked for.
float MetalShare(float3 n, float3 L)
{
    float3 v = -gMetal.xyz, h = normalize(v + L);
    float a2 = max(gMetal.w, 0.2); a2 *= a2;
    float nh = dot(n, h), nl = max(dot(n, L), 1e-4), nv = max(dot(n, v), 1e-4), k = nh * nh * (a2 - 1) + 1;
    return a2 / (k * k) * 0.5 / (nl * sqrt(a2 + (1 - a2) * nv * nv) + nv * sqrt(a2 + (1 - a2) * nl * nl));
}

float Lum(float3 c) { return dot(c, float3(0.2126, 0.7152, 0.0722)); }
// Where a texel's light comes from. mean: as in _DirAcc; x, y, z, all: as in _Axes.
struct From { float4 mean; float3 x, y, z, all; };
static float3x3 gRnm; // the three directions RNM lightmaps look in (Half-Life 2's basis), in world space
void Came(inout From f, float3 light, float3 L)
{
    f.mean += float4(L, 1) * Lum(light);
    if (_GI.w < 2) return;
    float3 w = L;
    if (_GI.w > 2)
    {
        // RNM: the light's cosine to each direction, scaled so that a flat surface, which reads all three alike, gets the light it should
        // (as Bakery's: within 0.015 of its maps for lamps, 0.07 for skies). The surface's own cosine over TexelCos puts back what that took off.
        w = max(0, mul(gRnm, L));
        w *= max(4 * dot(gRnm[0] + gRnm[1] + gRnm[2], L) * 0.57735027, 1) / max(0.57735027 * (w.x + w.y + w.z), 1e-6);
    }
    f.x += light * w.x; f.y += light * w.y; f.z += light * w.z; f.all += light;
}

// How much light arriving at an angle of this cosine counts in a lightmap texel. MonoSH, SH and RNM lightmaps hold the average light instead,
// from whatever direction (a quarter of it: L0), as Bakery's do; its cap makes it fade out at grazing angles rather than stop.
float TexelCos(float c) { return _GI.w > 0 ? min(c, 0.25) : c; }

// Direction of a texel's first ray, spread over the hemisphere like the light it looks for: by the cosine, or evenly for MonoSH, SH and RNM.
float3 FirstDir(float3 n, uint i, uint seed)
{
    float3 s = Sphere(Sobol(i, seed));
    return _GI.w > 0 ? (dot(s, n) < 0 ? -s : s) : CosDir(n, s);
}
float FirstPdf(float c) { return _GI.w > 0 ? 0.15915494 : c / 3.14159265; } // its density over directions

// Hit(): any = 0 finds the nearest hit, 1 any hit, LIGHT_RAY any hit on the way to a light, SOLID_RAY the nearest hit
// with transparent surfaces stopping every ray (see Cut).
#define LIGHT_RAY 2
#define SOLID_RAY 3
uint CutRay(int any) { return gGroup * 4 + (any == SOLID_RAY ? 2 : 0) + (any == LIGHT_RAY ? 1 : 0); }

#ifdef ANYBAKE_RT
// Hardware path (DXR). The closest-hit shader lives in AnyBakeHit.shader, the miss shader in AnyBakeRT.raytrace.
int HitOnce(float3 o, float3 d, inout float t, int any, uint cut, out float2 bary)
{
    gTint = 1;
    RayDesc r;
    r.Origin = o; r.Direction = d; r.TMin = 0; r.TMax = t;
    Payload p;
    p.t = 1; p.prim = (int)cut; p.bary = 1; // shadow rays skip the hit shader, so a hit leaves prim >= 0
    uint flags = 0; // opaque triangles are marked so in the acceleration structure, cutout ones run the any-hit shader
    if (any && any != SOLID_RAY) flags |= RAY_FLAG_ACCEPT_FIRST_HIT_AND_END_SEARCH | RAY_FLAG_SKIP_CLOSEST_HIT_SHADER;
    TraceRay(_Scene, flags, 0xFF, 0, 1, 0, r, p);
    bary = p.bary;
    if (p.prim < 0 || any && any != SOLID_RAY) gTint = float3(p.t, p.bary);
    else { t = p.t; gTint = p.prim < TINTED; p.prim &= TINTED - 1; } // the fields hold the hit: 0 says that there is a tint to look for
    return p.prim;
}
#else
#define STACK 64
// Where the ray enters each child of a node, MISS where it does not.
float4 Slabs(float3 o, float3 inv, Node n, float tmax)
{
    float4 x0 = (n.mnx - o.x) * inv.x, x1 = (n.mxx - o.x) * inv.x, y0 = (n.mny - o.y) * inv.y, y1 = (n.mxy - o.y) * inv.y, z0 = (n.mnz - o.z) * inv.z, z1 = (n.mxz - o.z) * inv.z;
    float4 tn = max(max(min(x0, x1), min(y0, y1)), max(min(z0, z1), 0)), tf = min(min(max(x0, x1), max(y0, y1)), min(max(z0, z1), tmax));
    return tn <= tf && n.child != 0 ? tn : MISS;
}

bool TriHit(Tri t, float3 o, float3 d, inout float tmax, inout float2 bary)
{
    float3 p = cross(d, t.e2.xyz);
    float det = dot(t.e1.xyz, p);
    if (abs(det) < 1e-12) return false;
    float inv = 1 / det;
    float3 s = o - t.v0.xyz;
    float u = dot(s, p) * inv;
    if (u < 0 || u > 1) return false;
    float3 q = cross(s, t.e1.xyz);
    float v = dot(d, q) * inv;
    if (v < 0 || u + v > 1) return false;
    float tt = dot(t.e2.xyz, q) * inv;
    if (tt <= 0 || tt >= tmax) return false;
    tmax = tt;
    bary = float2(u, v);
    return true;
}

// Returns the hit triangle slot or -1; t is shortened to the hit distance. Two-sided.
int HitOnce(float3 o, float3 d, inout float t, int any, uint cut, out float2 bary)
{
    gTint = 1;
    bary = 0;
    d = float3(abs(d.x) < 1e-9 ? 1e-9 : d.x, abs(d.y) < 1e-9 ? 1e-9 : d.y, abs(d.z) < 1e-9 ? 1e-9 : d.z);
    float3 inv = 1 / d;
    int stack[STACK];
    float enter[STACK]; // where the ray enters the box of each child put aside: dropped if a hit came before it
    int sp = 0, node = 0, hit = -1;
    while (true)
    {
        if (node >= 0)
        {
            Node n = _Nodes[node];
            float4 e = Slabs(o, inv, n, t);
            int4 c = n.child;
            // Farthest first (missed ones are farthest of all): the nearest child is next, the others wait.
            if (e.x < e.y) { e.xy = e.yx; c.xy = c.yx; }
            if (e.z < e.w) { e.zw = e.wz; c.zw = c.wz; }
            if (e.x < e.z) { e.xz = e.zx; c.xz = c.zx; }
            if (e.y < e.w) { e.yw = e.wy; c.yw = c.wy; }
            if (e.y < e.z) { e.yz = e.zy; c.yz = c.zy; }
            if (e.x < MISS) { stack[sp] = c.x; enter[sp++] = e.x; }
            if (e.y < MISS) { stack[sp] = c.y; enter[sp++] = e.y; }
            if (e.z < MISS) { stack[sp] = c.z; enter[sp++] = e.z; }
            if (e.w < MISS) { node = c.w; continue; }
        }
        else
        {
            int first = ~node >> 2, count = (~node & 3) + 1;
            for (int i = first; i < first + count; i++)
            {
                float tt = t;
                float2 bb = 0;
                // HLSL's && and || run both sides: a tint must only come from glass the ray meets.
                [branch] if (!TriHit(_Tris[i], o, d, tt, bb)) continue;
                if (!Cut(i, bb, cut, gTint))
                {
                    t = tt; bary = bb;
                    hit = i;
                    if (any && any != SOLID_RAY) return hit;
                }
            }
        }
        while (sp > 0 && enter[sp - 1] >= t) sp--;
        if (sp == 0) break;
        node = stack[--sp];
    }
    return hit;
}

#endif
int Hit(float3 o, float3 d, inout float t, int any, out float2 bary)
{
    // Looking for the nearest hit, the ray also tries glass behind it: if it met any, once more, up to the hit only. A loop, since each
    // HitOnce written here is compiled a dozen times over.
    int h = -1;
    bary = 0;
    float reach = t;
    [loop] for (int turn = 0; turn < 2; turn++)
    {
        float2 at;
        int found = HitOnce(o, d, reach, turn > 0 ? 1 : any, CutRay(any), at);
        if (turn > 0) break;
        h = found; bary = at; t = reach;
        if (h < 0 || any && any != SOLID_RAY || all(gTint == 1)) break;
        reach = t * 0.99999;
    }
    return h;
}


// Mathf.LinearToGammaSpace and GammaToLinearSpace, also past 1.
float ToGamma(float c) { return c >= 1 ? pow(c, 1 / 2.2) : c <= 0.0031308 ? c * 12.92 : 1.055 * pow(c, 1 / 2.4) - 0.055; }
float ToLinear(float c) { return c >= 1 ? pow(c, 2.2) : c <= 0.04045 ? c / 12.92 : pow((c + 0.055) / 1.055, 2.4); }

float3 Sky(float3 d)
{
    if (_UseSkyCube)
    {
        float3 c = max(0, _SkyCube.SampleLevel(sampler_linear_repeat, d, 0).rgb);
        // As in Unity's bake, the Intensity Multiplier scales the sky's gamma-space color.
        float k = _SkyTop.a;
        return k == 1 ? c : float3(ToLinear(ToGamma(c.r) * k), ToLinear(ToGamma(c.g) * k), ToLinear(ToGamma(c.b) * k));
    }
    return d.y > 0 ? lerp(_SkyMid.rgb, _SkyTop.rgb, d.y) : lerp(_SkyMid.rgb, _SkyBot.rgb, -d.y);
}

// Whether texel q carries on the surface at P with normal N.
bool SameSurface(int2 q, float3 P, float3 N)
{
    int w, h;
    _Pos.GetDimensions(w, h);
    if (any(q < 0) || q.x >= w || q.y >= h) return false; // only DirectX promises 0 for a read outside
    float4 Q = _Pos[q];
    float3 n = _Nrm[q].xyz, v = Q.xyz - P;
    return Q.w != 0 && dot(n, n) > 1e-6 && dot(normalize(n), N) > 0.9 && abs(dot(v, N)) < 0.2 * length(v);
}

// Part of the way (r in -1..1, the sign picks the side) along the surface to the next lightmap texel on axis d.
// 0 across a chart edge, so the result stays on the surface instead of poking through a wall that meets it there.
float3 TexelStep(uint2 id, int2 d, float r, float3 P, float3 N)
{
    int2 q = int2(id) + (r < 0 ? -d : d);
    return SameSurface(q, P, N) ? (_Pos[q].xyz - P) * abs(r) : 0;
}

// Lightmap-space lighting: the value a white diffuse surface would show.

// wdir collects where the light comes from: direction * brightness, total brightness.
// Unity's baked spot cone in the built-in pipeline at angle fractions 0.76, 0.77 ... 1.0 of the half angle (measured).
static const float SpotCurve[25] = { 1.000, 0.999, 0.998, 0.995, 0.990, 0.980, 0.966, 0.946, 0.915, 0.878, 0.830, 0.769, 0.701,
    0.626, 0.541, 0.458, 0.373, 0.294, 0.222, 0.159, 0.109, 0.071, 0.040, 0.011, 0.000 };

// A point spread evenly over the solid angle a rectangle (corner, edges ex and ey at right angles) covers from p; returns
// that solid angle. Urena, Fajardo and King 2013, "An Area-Preserving Parametrization for Spherical Rectangles", as in pbrt-v4.
float SphericalRect(float3 p, float3 corner, float3 ex, float3 ey, float2 r, out float3 x)
{
    float exl = length(ex), eyl = length(ey);
    float3 X = ex / exl, Y = ey / eyl, Z = cross(X, Y), d = corner - p;
    float x0 = dot(d, X), y0 = dot(d, Y), z0 = dot(d, Z);
    if (z0 > 0) { Z = -Z; z0 = -z0; }
    float x1 = x0 + exl, y1 = y0 + eyl;
    float3 v00 = float3(x0, y0, z0), v01 = float3(x0, y1, z0), v10 = float3(x1, y0, z0), v11 = float3(x1, y1, z0);
    float3 n0 = normalize(cross(v00, v10)), n1 = normalize(cross(v10, v11)), n2 = normalize(cross(v11, v01)), n3 = normalize(cross(v01, v00));
    float g0 = acos(clamp(-dot(n0, n1), -1, 1)), g1 = acos(clamp(-dot(n1, n2), -1, 1));
    float g2 = acos(clamp(-dot(n2, n3), -1, 1)), g3 = acos(clamp(-dot(n3, n0), -1, 1));
    float au = r.x * (g0 + g1 - 6.2831853) + (r.x - 1) * (g2 + g3);
    float fu = (cos(au) * n0.z - n2.z) / sin(au);
    float cu = clamp((fu >= 0 ? 1 : -1) / sqrt(fu * fu + n0.z * n0.z), -0.99999, 0.99999);
    float xu = clamp(-(cu * z0) / sqrt(max(1 - cu * cu, 1e-12)), x0, x1);
    float dd = sqrt(xu * xu + z0 * z0);
    float h0 = y0 / sqrt(dd * dd + y0 * y0), h1 = y1 / sqrt(dd * dd + y1 * y1);
    float hv = h0 + r.y * (h1 - h0), hv2 = hv * hv;
    float yv = hv2 < 1 - 1e-6 ? hv * dd / sqrt(1 - hv2) : y1;
    x = p + X * xu + Y * yv + Z * z0;
    return g0 + g1 + g2 + g3 - 6.2831853;
}

// Where the list of the lights that reach p's cell starts, 0 for none. The table always has empty slots, so the search ends.
uint LightList(float3 p)
{
    if (_LightGrid.x == 0) return 0;
    int3 c = (int3)floor(p * _LightGrid.x);
    uint mask = (uint)_LightGrid.y;
    uint slot = MixBits((uint)c.x * 73856093u ^ (uint)c.y * 19349663u ^ (uint)c.z * 83492791u) & mask;
    for (uint k = 0; k <= mask; k++)
    {
        int4 cell = _LightCells[slot];
        if (cell.w == 0) return 0;
        if (all(cell.xyz == c)) return (uint)cell.w;
        slot = (slot + 1) & mask;
    }
    return 0;
}

// The part of light l its cookie lets through towards p, which sees the light in direction L, dist away. As in Unity's bake: the
// cookie's alpha, or its color when it has no alpha channel.
float3 Cookie(Light l, float3 p, float3 L, float dist)
{
    CookieAxes k = _Cookies[(uint)l.flags.z / 2 - 1];
    float2 q;
    float slice = k.tex.x;
    if (l.pos.w > 2) // area lights: the cookie is on the emitter, as seen from in front of it
    {
        float3 v = p + L * dist - l.pos.xyz;
        q = float2(-dot(v, l.u.xyz) / dot(l.u.xyz, l.u.xyz), dot(v, l.v.xyz) / dot(l.v.xyz, l.v.xyz));
    }
    else if (l.pos.w == 1)
    {
        float3 d = float3(dot(-L, k.x.xyz), dot(-L, k.y.xyz), dot(-L, l.dir.xyz)), a = abs(d); // Unity's cube face layout
        if (a.x >= a.y && a.x >= a.z) { slice += d.x > 0 ? 0 : 1; q = float2(d.x > 0 ? -d.z : d.z, -d.y) / a.x; }
        else if (a.y >= a.z) { slice += d.y > 0 ? 2 : 3; q = float2(d.x, d.y > 0 ? d.z : -d.z) / a.y; }
        else { slice += d.z > 0 ? 4 : 5; q = float2(d.z > 0 ? d.x : -d.x, -d.y) / a.z; }
    }
    else if (l.pos.w > 0) q = float2(dot(-L, k.x.xyz), dot(-L, k.y.xyz)) / max(dot(-L, l.dir.xyz), 1e-6);
    else q = float2(dot(p, k.x.xyz) + k.x.w, dot(p, k.y.xyz) + k.y.w);
    if (k.tex.y == 0)
    {
        if (l.pos.w == 0 && any(abs(q) > 1)) return 1; // as in Unity's bake, the sun is whole outside a cookie that does not repeat
        float w, h, n;
        _CookieTex.GetDimensions(w, h, n);
        q = clamp(q, 1 / w - 1, 1 - 1 / w); // the sampler repeats: stay half a pixel inside
    }
    float4 c = _CookieTex.SampleLevel(sampler_linear_repeat, float3(q * 0.5 + 0.5, slice), 0);
    return k.tex.z > 0 ? c.a : c.rgb;
}

// Many lights in range: a texel's direct light sends about LAMP_RAYS shadow rays per call. A light gets its ray with a chance in proportion to
// its unshadowed light here (gPick: rays per unit of light, 0: a ray for every light), and counts for as many as that chance leaves out. gTurn
// spreads the picks evenly over the list. gPick -1: only adds that light up, in gReach.
#define LAMP_RAYS 16
// A place's list starts with the lights that can matter most there (see LightGrid in Baker.cs). Past this many, an even share is looked at.
#define LAMP_HEAD 48
#define LAMP_NEAR 8 // after a bounce, which only sends a ray to one of them: this many of the first, and about as many of the others
static uint2 gSpot = 0; // a texel's direct light: its number and a seed, so that its points on an area light are spread evenly. 0: random points
// Area lights' direct light, kept apart: a surface that sees a sliver of one through a gap stays grainy however many points are tried, so it
// goes to the denoiser with the bounced light. So do lamps that only get a ray now and then (see gPick). Not with ambient occlusion, which treats direct and bounced light differently.
static float3 gSoft = 0;
static float gPick = 0, gTurn = 0, gReach = 0;

// Light too faint to show gets a shadow ray only now and then, and counts for the times it did not (as with Cycles' Light Threshold): most of
// it comes from other rooms, and is blocked. gFaint: a tenth of the light the texel gets, 0 while that is not known. gCarry: what the path so
// far leaves of the light.
static float gFaint = 0, gCarry = 1;
float Chance(float light) { return gFaint > 0 ? min(1, light * gCarry / gFaint) : 1; }

// one: the only light to take, -1 for all of them.
// unshadowed: a texel of a renderer with Receive Shadows off. As in Unity's bake, only its own direct light ignores shadows,
// not the light it bounces.
float3 Direct(float3 p, float3 n, bool first, bool unshadowed, int one, inout uint rng, inout From from)
{
    float3 sum = 0;
    // At bounces, one light per call, picked in proportion to its unshadowed light here (weighted reservoir): one shadow ray.
    float rW = 0, rT = 0, rS = 0;
    float3 rC = 0, rL = 0;
    uint list = one < 0 ? LightList(p) : 0, far = _LightIds[0];
    uint count = one < 0 ? far + (list > 0 ? _LightIds[list] : 0) : 1;
    uint head = far + (first ? LAMP_HEAD : LAMP_NEAR), rest = first ? LAMP_RAYS : LAMP_NEAR;
    uint step = count < head + 2 * rest ? 1 : (count - head) / rest, skip = step > 1 ? min((uint)(Rnd(rng) * step), step - 1) : 0;
    for (uint i = 0; i < count; i += i < head ? 1 : step)
    {
        if (i == head) i += skip;
        uint at = one >= 0 ? (uint)one : i < far ? _LightIds[1 + i] : _LightIds[list + 1 + i - far];
        // Out of range or behind the surface: nothing else of it is read. As in Unity's bake, an area light has no falloff to its range but a hard
        // cut, where its centre is farther than color.w (range + half diagonal).
        float4 place = _Lights[at].pos;
        float3 to = place.xyz - p;
        float range = _Lights[at].color.w;
        if (place.w > 0 && (dot(to, to) > range * range || place.w <= 2 && dot(to, n) <= 0)) continue;
        Light l = _Lights[at];
        // Mixed light: direct stays realtime, only its shadowmask is baked. Subtractive (2): the same, but for probes only.
        bool maskOnly = first && (l.flags.x == 0 || _Probe && l.flags.x == 2);
        if (maskOnly && l.ind.w < 0) continue;
        float share = i < head ? 1 : step; // a light looked at stands for the ones skipped
        float3 L = l.pos.xyz, c = (first ? l.color.rgb : l.ind.rgb) * share;
        float dist = MISS;
        uint fz = (uint)l.flags.z;
        if (l.pos.w > 2)
        {
            float3 pc = l.pos.xyz - p;
            // One random point on the rectangle (or disc, uniform over its area) per call; one-sided emitter.
            float2 s = 2 * (gSpot.y > 0 ? Sobol(gSpot.x, MixBits(gSpot.y ^ (i * 0x9E3779B9u))) : float2(Rnd(rng), Rnd(rng))) - 1;
            float3 x;
            // A rectangle seen from close by is sampled over the solid angle it covers: no noise from its distance falloff
            // (a point under a big panel was 46% noisy texel to texel at 256 samples). Small or far: uniform over its area.
            // A disc samples its bounding square that way and drops points outside it (shadowmask visibility excepted,
            // which a dropped point would lower).
            // Only lights that look big from here (area over squared distance above 0.2, also seen edge-on): elsewhere area
            // sampling is already quiet. With the branch, HordeVR bakes as fast as before (90 s; 130 s when it always ran).
            float omega = 0;
            [branch] if (!maskOnly && l.dir.w > 0.2 * dot(pc, pc) && dot(-pc, l.dir.xyz) > 0) // HLSL's ?: would run it always
                omega = SphericalRect(p, l.pos.xyz - l.u.xyz - l.v.xyz, 2 * l.u.xyz, 2 * l.v.xyz, s * 0.5 + 0.5, x);
            bool solid = omega > 0.01; // also false for NaN
            if (solid && l.pos.w > 3)
            {
                float3 q = x - l.pos.xyz;
                float a = dot(q, l.u.xyz) / dot(l.u.xyz, l.u.xyz), b = dot(q, l.v.xyz) / dot(l.v.xyz, l.v.xyz);
                if (a * a + b * b > 1) continue;
            }
            if (!solid)
            {
                if (l.pos.w > 3) { float a = 6.2831853 * s.y; s = sqrt(s.x * 0.5 + 0.5) * float2(cos(a), sin(a)); }
                x = l.pos.xyz + l.u.xyz * s.x + l.v.xyz * s.y;
            }
            float3 v = x - p;
            float d2 = dot(v, v);
            dist = sqrt(d2);
            L = v / max(dist, 1e-6);
            float cosL = dot(-L, l.dir.xyz);
            if (cosL <= 0) continue;
            if (l.flags.w >= 2) { float x2 = d2 / (l.color.w * l.color.w); c *= saturate(1 - x2 * x2); } // Bakery's fade to its Cutoff
            c *= solid ? omega / 3.14159265 : cosL * l.dir.w / (3.14159265 * max(d2, 1e-4));
        }
        else if (l.pos.w > 0)
        {
            float3 v = l.pos.xyz - p;
            float d2 = dot(v, v);
            dist = sqrt(d2);
            L = v / max(dist, 1e-6);
            float x2 = d2 / (l.color.w * l.color.w);
            // Built-in pipeline: Unity's legacy falloff, same as its realtime lights. Else inverse square, faded to the range.
            // Bakery's (measured on its bakes, within 2%): the same curves, faded to the range by the fourth power of the distance.
            if (l.flags.w >= 2) c *= (1 - x2 * x2) / (l.flags.w < 3 ? 1 + 25 * x2 : d2 + l.flags.w - 3);
            else c *= l.flags.w > 0 ? saturate((1 - x2) / 0.36) / (1 + 25 * x2) : (1 - x2 * x2) * (1 - x2 * x2) / max(d2, 1e-4);
            if (l.pos.w > 1) // spot cone as Unity's own bake shapes it
            {
                if (l.pos.w < 2) // pyramid: inside its four planes, no softening at the edge
                {
                    float cl = dot(-L, l.dir.xyz);
                    if (cl <= 0 || abs(dot(-L, l.u.xyz)) > cl || abs(dot(-L, l.v.xyz)) > cl) continue;
                }
                else if (l.flags.w > 0 && fz > 1) // built-in pipeline: a cookie takes the place of the cone, its whole square is lit
                {
                    CookieAxes k = _Cookies[fz / 2 - 1];
                    float cl = dot(-L, l.dir.xyz);
                    if (cl <= 0 || abs(dot(-L, k.x.xyz)) > cl || abs(dot(-L, k.y.xyz)) > cl) continue;
                }
                else if (l.flags.w > 0 && l.flags.w < 2)
                {
                    // Built-in pipeline: a curve over the angle from the axis as a fraction of the half angle, the same for any
                    // spot angle (measured on Unity's bake at 20-120 degrees, within 0.03): full light up to 0.76, none at 1.
                    // shortcut: in the outer 10% of the cone it still runs 5-15% darker than Unity at some heights and ranges
                    // (the curve also depends on something else), upgrade by finding that second variable.
                    float f = acos(clamp(dot(-L, l.dir.xyz), -1, 1)) / acos(l.dir.w);
                    float x = saturate((f - 0.76) / 0.24) * 24;
                    int k = min((int)x, 23);
                    c *= lerp(SpotCurve[k], SpotCurve[k + 1], x - k);
                }
                else
                {
                    float ramp = saturate((dot(-L, l.dir.xyz) - l.dir.w) / (l.flags.y - l.dir.w));
                    c *= ramp * ramp; // other pipelines: squared ramp between the outer and inner cone (fitted to Unity's bake)
                }
            }
        }
        else if (l.pos.w < 0) // box: only inside its rectangle, in front of it up to its range; shadow rays stop at its plane
        {
            float depth = dot(p, l.dir.xyz) - l.flags.y;
            if (abs(dot(p, l.u.xyz) + l.u.w) > 1 || abs(dot(p, l.v.xyz) + l.v.w) > 1 || depth < 0 || depth > l.dir.w) continue;
            dist = depth;
        }
        float ndl = dot(n, L);
        if (ndl <= 0) continue;
        [branch] if (fz > 1 && !maskOnly) c *= Cookie(l, p, L, dist);
        // u.w: Unity's baked shadow radius or angle. The shadow ray goes to a random point of a disc that big, facing here (S), which gives
        // soft shadow edges; as in Unity's bake, how bright the light is only depends on its centre (L).
        float3 S = L;
        [branch] if (l.u.w > 0 && (l.pos.w == 0 || l.pos.w == 1 || l.pos.w == 2))
        {
            float3 T = normalize(cross(abs(L.y) < 0.9 ? float3(0, 1, 0) : float3(1, 0, 0), L));
            float2 q = gSpot.y > 0 ? Sobol(gSpot.x, MixBits(gSpot.y ^ (i * 0x9E3779B9u))) : float2(Rnd(rng), Rnd(rng));
            float a = 6.2831853 * q.x, r = l.u.w * sqrt(q.y);
            S = L * (l.pos.w > 0 ? dist : 1) + (T * cos(a) + cross(L, T) * sin(a)) * r;
            if (dot(n, S) <= 0) continue; // that part of the light is behind the surface
            if (l.pos.w > 0) dist = length(S);
            S = normalize(S);
        }
        if (!first)
        {
            if (gMetal.w > 0) c *= MetalShare(n, S);
            float rw = Lum(c) * ndl;
            if (rw <= 0) continue;
            rW += rw;
            if (Rnd(rng) * rW < rw) { rC = c * ndl / rw; rL = S; rT = l.pos.w > 2 ? dist * 0.999 : dist; rS = fz & 1; }
            continue;
        }
        if (!any(c != 0)) continue; // outside a spot's cone: no light, and no shadowmask, as in Unity's bake
        float t = l.pos.w > 2 ? dist * 0.999 : dist; // a lamp's own mesh may lie in the area light's plane
        float2 unused;
        bool clear = (fz & 1) == 0 || unshadowed;
        float soft = l.pos.w > 2 ? 1 : 0; // the share of its light that goes to the denoiser
        [branch] if (gPick != 0 && !maskOnly && !clear)
        {
            float w = Lum(c) * ndl;
            if (gPick < 0) { gReach += w; continue; }
            float chance = min(1, w * gPick), turn = gTurn;
            gTurn += chance;
            if (chance < 1) { if (floor(gTurn) == floor(turn)) continue; c /= chance; }
            // All of it where it gets a ray now and then, less and less where it is brighter: a sudden change left a faint ring around each lamp.
            soft = max(soft, saturate(2 - w * gPick));
        }
        gTint = 1;
        [branch] if (!clear) clear = Hit(p, S, t, LIGHT_RAY, unused) < 0;
        if (clear) // flags.z: light casts shadows
        {
            if (maskOnly) { gMask += float4(l.ind.w == 0, l.ind.w == 1, l.ind.w == 2, l.ind.w == 3) * Lum(gTint) * share; continue; } // no dynamic index: FXC cannot unroll it
            // A probe takes the light itself, not its cosine to the axis: it is placed by direction later. Surfaces its rays
            // bounce off take the cosine as any surface does.
            c *= gTint;
            float w = !first ? ndl : _Probe ? 1 : TexelCos(ndl);
            float3 blur = c * w * (gSpot.y > 0 && _AO.x == 0 ? soft : 0);
            gSoft += blur;
            sum += c * w - blur;
            Came(from, c * w, L);
        }
    }
    if (rW > 0)
    {
        float t = rT;
        float2 unused;
        gTint = 1;
        bool clear = rS == 0;
        float chance = clear ? 1 : Chance(rW);
        if (chance < 1 && Rnd(rng) >= chance) return sum;
        rW /= chance;
        [branch] if (!clear) clear = Hit(p, rL, t, LIGHT_RAY, unused) < 0;
        if (clear) sum += rC * rW * gTint;
    }
    return sum;
}

// Whether a texel at p lies in a triangle's plane, and so gets no light from it. Rounded objects need the test: the smooth normal
// of a texel leans off its flat facet, and some of its first rays start below that facet. n: the texel's normal, for a floor that a wall's
// lowest texels touch is not their facet.
bool InPlane(float3 p, float3 n, Tri tr) { float3 g = cross(tr.e1.xyz, tr.e2.xyz); return dot(g, n) > 0.25 * length(g) && abs(dot(p - tr.v0.xyz, g)) <= max(1e-3, 2 * Eps(p)) * length(g); }

// How many paths also start from a lamp, and that way's part in the weight of the others: see Joined.
#define JOIN_SHARE (_Probe ? 1 : 1 / _GI.z)
static float gJoin = 0;

// The share of light a surface sends on, by color.
// shortcut: fixed 256px texture slices, upgrade with per-material resolution.
float3 Bounced(Mat m, float2 uv) { return pow(saturate(m.albedo.rgb * _Tex.SampleLevel(sampler_linear_repeat, float3(uv, m.slices.x), 0).rgb + max(m.slices.w, 0)), _GI.y); }

// Light from glowing surfaces, aimed at directly: of a few points on emissive triangles picked by their power, the one that would give this
// point the most is likely kept, and gets the shadow ray (resampled importance sampling): the brightest screen may be in another room.
// Weighed against the bounce ray that could hit the same triangle (balance heuristic), so neither counts it twice.
// first: for a texel itself, not a bounce. L: where it comes from.
float3 Emitted(float3 p, float3 n, bool first, inout uint rng, out float3 L)
{
    L = 0;
    if (_EmitCount == 0) return 0;
    int tries = first ? 4 : 2;
    float all = 0, keptT = 0;
    float3 kept = 0;
    for (int k = 0; k < tries; k++)
    {
        float r = Rnd(rng);
        int lo = 0, hi = _EmitCount - 1;
        while (lo < hi) { int mid = (lo + hi) / 2; if (_Emit[mid].y < r) lo = mid + 1; else hi = mid; }
        int prim = (int)_Emit[lo].x;
        Tri tr = _Tris[prim];
        float2 b = float2(Rnd(rng), Rnd(rng));
        if (b.x + b.y > 1) b = 1 - b;
        float3 v = tr.v0.xyz + tr.e1.xyz * b.x + tr.e2.xyz * b.y - p, cr = cross(tr.e1.xyz, tr.e2.xyz);
        float d2 = dot(v, v), dist = sqrt(d2), area2 = length(cr);
        float3 to = v / max(dist, 1e-9);
        float cosL = -dot(cr, to) / area2, cosN = dot(n, to); // emissive surfaces light their front side only, or both with Double Sided GI
        if (cosN <= 0 || first && InPlane(p, n, tr)) continue;
        TriUV tu = _TriUVs[prim];
        Mat m = _Mats[(int)tu.uv2m.z];
        if ((uint)m.emission.w & 1) cosL = abs(cosL);
        if (cosL <= 0) continue;
        float3 tint = 1;
        if (Cut(prim, b, 0, tint)) continue; // a hole, or the share a transparent surface lets through, does not glow
        float pl = tu.uv2m.w * 2 / area2 * d2 / cosL, pb = first ? FirstPdf(cosN) : cosN / 3.14159265; // both as densities over directions
        if (!first) pl += gJoin * ((uint)m.emission.w & 1 ? 0.5 : 1) * tr.e1.w * pb;
        float3 c = m.emission.rgb * _Tex.SampleLevel(sampler_linear_repeat, float3(MatUV(tu, m, b), m.slices.y), 0).rgb * (first ? TexelCos(cosN) : cosN) / 3.14159265 / (pl + pb);
        float w = Lum(c);
        all += w;
        if (w > 0 && Rnd(rng) * all < w) { kept = c / w; keptT = dist * 0.999; L = to; }
    }
    if (all <= 0) return 0;
    all /= tries;
    float chance = Chance(all);
    if (chance < 1 && Rnd(rng) >= chance) return 0;
    all /= chance;
    float2 unused;
    if (Hit(p, L, keptT, true, unused) >= 0) return 0;
    return gTint * kept * all;
}

// A glowing surface close to a wall lights a spot there so small and bright that hardly any bounce ray finds it, and the denoiser takes the
// few that do for noise: a room lit by lamps of 1 cm came out 10% too dark. So one path in JOIN_SHARE also starts from the lamp: to where its
// ray lands, then on to p. The three ways to find the same path (this one, a bounce then Emitted, two bounces) are weighed by their densities
// (balance heuristic). gJoin: this way's part in the weight of the other two, without the density at the lamp, tr.e1.w.
float3 Joined(float3 p, float3 n, bool first, inout uint rng, out float3 L)
{
    L = 0;
    int prim = (int)_Emit[min((int)(Rnd(rng) * _EmitCount), _EmitCount - 1)].x;
    if (Rnd(rng) < 0.5)
    {
        float r = Rnd(rng);
        int lo = 0, hi = _EmitCount - 1;
        while (lo < hi) { int mid = (lo + hi) / 2; if (_Emit[mid].y < r) lo = mid + 1; else hi = mid; }
        prim = (int)_Emit[lo].x;
    }
    Tri tr = _Tris[prim];
    TriUV tu = _TriUVs[prim];
    Mat m = _Mats[(int)tu.uv2m.z];
    float2 b = float2(Rnd(rng), Rnd(rng));
    if (b.x + b.y > 1) b = 1 - b;
    float3 tint = 1;
    if (Cut(prim, b, 0, tint)) return 0;
    float3 nz = cross(tr.e1.xyz, tr.e2.xyz);
    float area2 = length(nz), side = 1;
    nz /= area2;
    if ((uint)m.emission.w & 1) { side = 0.5; if (Rnd(rng) < 0.5) nz = -nz; }
    float3 z = tr.v0.xyz + tr.e1.xyz * b.x + tr.e2.xyz * b.y, e = CosDir(nz, Sphere(rng));
    z += nz * Eps(z);
    float t = MISS;
    float2 at;
    uint own = gGroup;
    gGroup = 0;
    int h = Hit(z, e, t, false, at);
    gGroup = own;
    if (h < 0) return 0;
    tint = gTint;
    Tri ty = _Tris[h];
    TriUV uy = _TriUVs[h];
    Mat my = _Mats[(int)uy.uv2m.z];
    float3 gn = normalize(cross(ty.e1.xyz, ty.e2.xyz));
    if (dot(gn, e) > 0) { if (!((uint)my.emission.w & 1)) return 0; gn = -gn; }
    if (my.slices.w < 0 || first && InPlane(p, n, ty)) return 0; // off a metal, light goes on its own way
    float3 y = z + e * t;
    y += gn * Eps(y);
    float3 v = y - p;
    float r2 = max(dot(v, v), 1e-12), dist = sqrt(r2);
    L = v / dist;
    float cx = dot(n, L), cy = -dot(gn, L), cz = dot(nz, e);
    if (cx <= 0 || cy <= 0 || cz <= 0) return 0;
    float q = cz * -dot(gn, e) / (3.14159265 * t * t), pxy = (first ? FirstPdf(cx) : cx / 3.14159265) * cy / r2;
    float3 glow = m.emission.rgb * _Tex.SampleLevel(sampler_linear_repeat, float3(MatUV(tu, m, b), m.slices.y), 0).rgb;
    glow *= tint * Bounced(my, MatUV(uy, my, at)) * q * (first ? TexelCos(cx) : cx) / 3.14159265 * cy / r2
        / (pxy * (tu.uv2m.w * 2 / area2 + q) + JOIN_SHARE * tr.e1.w * q * side);
    float chance = Chance(Lum(glow));
    if (chance < 1 && Rnd(rng) >= chance) return 0;
    glow /= chance;
    float reach = dist * 0.99999;
    float2 unused;
    if (Hit(p, L, reach, true, unused) >= 0) return 0;
    return gTint * glow;
}

// The direction of a point (u, v in -1..1, v down) of a sky cube face, and back.
float3 FaceDir(int f, float2 q)
{
    return f == 0 ? float3(1, -q.y, -q.x) : f == 1 ? float3(-1, -q.y, q.x) : f == 2 ? float3(q.x, 1, q.y) : f == 3 ? float3(q.x, -1, -q.y) : f == 4 ? float3(q.x, -q.y, 1) : float3(-q.x, -q.y, -1);
}
int FaceOf(float3 d, out float2 q)
{
    float3 a = abs(d);
    if (a.x >= a.y && a.x >= a.z) { q = float2(d.x > 0 ? -d.z : d.z, -d.y) / a.x; return d.x > 0 ? 0 : 1; }
    if (a.y >= a.z) { q = float2(d.x, d.y > 0 ? d.z : -d.z) / a.y; return d.y > 0 ? 2 : 3; }
    q = float2(d.z > 0 ? d.x : -d.x, -d.y) / a.z; return d.z > 0 ? 4 : 5;
}

// Density over directions of aiming at the sky towards d (0 without aiming).
float SkyPdf(float3 d)
{
    if (_SkyRes == 0) return 0;
    float2 q;
    int f = FaceOf(d, q);
    int2 t = clamp(int2((q * 0.5 + 0.5) * _SkyRes), 0, _SkyRes - 1);
    int i = (f * _SkyRes + t.y) * _SkyRes + t.x;
    float r2 = 1 + dot(q, q);
    return (_SkyCdf[i] - (i > 0 ? _SkyCdf[i - 1] : 0)) * _SkyRes * _SkyRes * 0.25 * r2 * sqrt(r2);
}

// Light from the bright parts of the sky, aimed at directly: a sun in a sky picture is too small to be found by chance. Weighed against the
// bounce ray that could go the same way, as Emitted.
float3 SkyLight(float3 p, float3 n, bool first, inout uint rng, out float3 L)
{
    L = 0;
    if (_SkyRes == 0) return 0;
    float r = Rnd(rng);
    int lo = 0, hi = 6 * _SkyRes * _SkyRes - 1;
    while (lo < hi) { int mid = (lo + hi) / 2; if (_SkyCdf[mid] < r) lo = mid + 1; else hi = mid; }
    uint side = (uint)_SkyRes, face = (uint)lo / (side * side), k = (uint)lo % (side * side);
    float2 at = float2(k % side + Rnd(rng), k / side + Rnd(rng)) / _SkyRes * 2 - 1;
    L = normalize(FaceDir((int)face, at));
    float cosN = dot(n, L), t = MISS;
    float2 unused;
    if (cosN <= 0 || Hit(p, L, t, true, unused) >= 0) return 0;
    return gTint * Sky(L) * (first ? TexelCos(cosN) : cosN) / 3.14159265 / (SkyPdf(L) + (first ? FirstPdf(cosN) : cosN / 3.14159265));
}

// From a texel at the rim of a flat chart a little way (5% of a texel) onto the surface, nothing for the others. Faces mostly end where they stand
// on something: a texel right on that edge sent half of its rays under the floor, and came out half as bright, a dotted dark line.
float3 OffRim(uint2 id, float4 P, float3 N)
{
    float3 to = 0;
    for (int k = 0; k < 2; k++)
    {
        int2 d = int2(1 - k, k);
        float3 a = TexelStep(id, d, 0.05, P.xyz, N), b = TexelStep(id, d, -0.05, P.xyz, N);
        bool ahead = any(a != 0);
        if (ahead == any(b != 0)) continue;
        if (dot(normalize(_Nrm[int2(id) + (ahead ? d : -d)].xyz), N) > 0.9999) to += a + b; // on a ball, that would leave the texel's own facet
    }
    return length(to) < 0.2 * P.w ? to - N * dot(to, N) : 0; // farther: that neighbor is another chart
}

void BakeTexel(uint2 id)
{
    id += uint2(_OriginX, _OriginY);
    if (_QuotaWidth > 0)
    {
        uint2 slot = id / QUOTA_BLOCK;
        if ((int)slot.x >= _BlockRow || (int)(slot.x + slot.y * _BlockRow) >= _BlockCount) return;
        uint block = _Blocks[slot.x + slot.y * _BlockRow];
        id = uint2(block % _QuotaWidth, block / _QuotaWidth) * QUOTA_BLOCK + id % QUOTA_BLOCK;
        uint wide, high;
        _Pos.GetDimensions(wide, high);
        if (id.x >= wide || id.y >= high) return;
    }
    float4 P = _Pos[id];
    float4 Nw = _Nrm[id];
    float3 N = Nw.xyz;
    if (P.w == 0 || dot(N, N) < 1e-6) return;
    N = normalize(N);
    float4 acc = _Accum[id];
    uint done = (uint)acc.a, rng; // samples already accumulated
    int samples = _Samples; // that this texel takes in this pass
    if (_QuotaWidth > 0) samples = min(samples, (int)_Quota[id.x / QUOTA_BLOCK + id.y / QUOTA_BLOCK * _QuotaWidth] - (int)done);
    if (samples <= 0) return;
    float eps = Eps(P.xyz);
    float3 p0 = P.xyz + N * eps;
    if (!_Probe) p0 += OffRim(id, P, N);
    float3 sum = 0, dsum = 0;
    float4 msum = 0;
    From from = (From)0, unusedDir = (From)0;
    if (_GI.w > 2 && !_Probe)
    {
        float4 t = _Tan[id];
        float3 T = t.xyz, B = cross(N, T) * t.w;
        gRnm = float3x3(T * 0.81649658 + N * 0.57735027, T * -0.40824829 + B * 0.70710678 + N * 0.57735027, T * -0.40824829 - B * 0.70710678 + N * 0.57735027);
    }
    // Light probes reuse this function. A probe texel holds the probe position and a direction: the light arriving from
    // that direction (first ray goes straight along it), or, with a light number in Nw.w, that one light's direct light.
    if (_Probe && Nw.w > 0)
    {
        // An area light gets one random point per call: close to a big one that is very noisy, so it takes 16 per sample.
        int reps = _Lights[(int)Nw.w - 1].pos.w > 2 ? 16 : 1;
        for (int k = 0; k < samples * reps; k++)
        {
            if (k % reps == 0) rng = Seed(id, done + k / reps);
            gMask = 0;
            // From a slightly different point each time: a transparent surface picks the rays it lets through by where they hit it.
            dsum += Direct(P.xyz + Sphere(rng) * eps, N, true, false, (int)Nw.w - 1, rng, from) / reps;
            msum += gMask / reps;
        }
        _DirAcc[id] = _DirAcc[id] + from.mean; // where the light came from on average: the probe puts it there, not at the light's centre
        _Accum[id] = acc + float4(0, 0, 0, samples);
        _Direct[id] = _Direct[id] + float4(dsum, 0);
        _Mask[id] = _Mask[id] + msum; // a Shadowmask light's visibility from the probe: Unity's probe occlusion
        return;
    }
    float back = 0; // first-bounce rays that hit the back of a surface: the texel is inside or behind geometry
    if (!_Probe && done == 0) // once
    {
        rng = Seed(id, 0xFFFFFFu);
        gMask = 0;
        if (any(Direct(p0, N, true, false, -1, rng, unusedDir) > 0) || any(gMask > 0)) back = -1e6; // a lamp reaches it: not inside anything
    }
    uint own = _Probe ? 0 : (uint)Nw.w >> 1; // LOD group of this texel
    // Direct light is taken on the round shape that smooth normals stand for (see UVRaster), if nothing stands in between.
    float3 up = 0;
    [branch] if (!_Probe)
    {
        float high = frac(Nw.w) / (1 - frac(Nw.w)), free = high;
        float2 unusedAt;
        gGroup = own;
        [branch] if (high > eps && Hit(p0, N, free, true, unusedAt) < 0) up = N * high;
        gGroup = 0;
    }
    uint near = _Probe ? 0 : LightList(p0);
    bool many = near > 0 && _LightIds[near] > LAMP_RAYS;
    gReach = 0; gSoft = 0;
    float occ = 0;
    bool glowOnly = _Bounces < 0 && !_Probe;
    int bounces = glowOnly ? 1 : max(_Bounces, 0);
    uint seed = MixBits(id.x + id.y * 8192u + 1);
    if (done >= 16) gFaint = 0.1 * Lum(acc.rgb) / (done * max(_GI.x, 1e-6));
    float3 eL;
    int s;
    // The texel's own light first, for all samples of this pass. A probe's rays go one fixed way each: nothing to aim.
    [branch] if (!_Probe) for (s = 0; s < samples; s++)
    {
        rng = Seed(id, done + s);
        gGroup = own;
        if (_AO.x > 0) // a ray of its own, cosine weighted like Unity's: blocked if anything is closer than the max distance
        {
            float ta = _AO.x;
            float2 ab;
            if (Hit(p0, CosDir(N, Sphere(Sobol(done + s, MixBits(seed ^ 3)))), ta, true, ab) >= 0) occ++;
        }
        // Direct light is taken at a random spot inside the texel, so shadow edges are anti-aliased. It has far less
        // noise than bounced light, so every 4th sample is enough (weighted to stand for all of them).
        if ((done + s) % 4 == 0)
        {
            // Fewer and fewer spots up to the next texels: spread any less, thin slanted shadows come out as stairs.
            float2 spot = Sobol((done + s) / 4, MixBits(seed ^ 5)) * 2 - 1;
            spot = 0.85 * sign(spot) * (1 - sqrt(1 - abs(spot)));
            float3 pj = p0 + TexelStep(id, int2(1, 0), spot.x, P.xyz, N) + TexelStep(id, int2(0, 1), spot.y, P.xyz, N);
            // A spot under a wall standing on this texel would be in the wall's shadow: keep the open side's light instead.
            // Only when the wall's front faces the texel's centre; a back face means the centre itself is buried.
            float3 pv = pj - p0;
            float pl = length(pv), pt = pl;
            float2 pb;
            int ph = -1;
            // Not ?:, which HLSL always runs in full: at a chart's edge pv is 0, and a ray without direction visits every triangle.
            [branch] if (pl > 1e-6) ph = Hit(p0, pv / pl, pt, SOLID_RAY, pb); // solid: a rounded transparent object would let the spot inside itself
            if (ph >= 0 && dot(cross(_Tris[ph].e1.xyz, _Tris[ph].e2.xyz), pv) < 0) pj = p0;
            From lamps = (From)0;
            float every = _GI.z;
            [branch] if (many)
            {
                if (gReach == 0) { gPick = -1; Direct(p0, N, true, false, -1, rng, unusedDir); }
                gPick = gReach > 0 ? LAMP_RAYS / gReach : 0;
                gTurn = Rnd(rng);
            }
            gMask = 0;
            gSpot = uint2((done + s) / 4, seed | 1);
            dsum += Direct(pj + up, N, true, ((uint)Nw.w & 1) != 0, -1, rng, lamps) * every;
            gPick = 0; gSpot = 0;
            msum += gMask * every;
            from.mean += lamps.mean * every; from.x += lamps.x * every; from.y += lamps.y * every; from.z += lamps.z * every; from.all += lamps.all * every;
        }
        if (bounces > 0)
        {
            float3 e = Emitted(p0, N, true, rng, eL);
            sum += e;
            Came(from, e * _GI.x, eL);
            e = glowOnly ? 0 : SkyLight(p0, N, true, rng, eL);
            sum += e;
            Came(from, e * _GI.x, eL);
        }
    }
    // Then its paths, all in one loop over their bounces (b): one that ends makes room for the next at once, instead of waiting for the longest
    // path around.
#define END_PATH { b = bounces; continue; }
    float3 p = p0, n = N, thr = 1, before = 0, d0 = 0;
    int b = bounces;
    s = -1;
    [loop] while (true)
    {
        [branch] if (b >= bounces)
        {
            if (s >= 0)
            {
                if (!_Probe && _GI.w > 0) sum = before + (sum - before) * 2 * TexelCos(dot(N, d0)); // the first ray's cosine over pi, over its density
                Came(from, (sum - before) * _GI.x, d0); // bounced light arrives along the first ray
            }
            if (++s >= samples || bounces == 0) break;
            rng = Seed(id, done + s) ^ 0x9E3779B9u; // not the numbers its own light took
            gGroup = own; gMetal = 0; gJoin = 0;
            p = p0; n = N; thr = 1; before = sum; b = 0;
        }
        gCarry = Lum(thr);
        float3 d;
        bool join = _EmitCount > 0 && b + 1 < bounces && gMetal.w == 0 && !(_Probe && b == 0);
        [branch] if (join && (_Probe || (done + s) % 4 == 0))
        {
            float3 e = thr * Joined(p, n, b == 0, rng, eL);
            sum += e;
            if (b == 0) { before += e; Came(from, e * _GI.x, eL); }
        }
        float keep = 1;
        [branch] if (gMetal.w > 0) { float u = Rnd(rng); d = MetalDir(n, float2(u, Rnd(rng)), keep); if (keep <= 0) END_PATH thr *= keep; }
        else if (b > 0) d = CosDir(n, Sphere(rng));
        else if (!_Probe) d = FirstDir(n, done + s, seed);
        else
        {
            // A probe's direction stands for an equal share of the sphere: anywhere in that cap, so small lights are not missed.
            float2 u = Sobol(done + s, seed);
            float z = 1 - 2 * u.x / _Probe, a = 6.2831853 * u.y;
            float3 T = normalize(cross(abs(N.y) < 0.9 ? float3(0, 1, 0) : float3(1, 0, 0), N));
            d = N * z + (T * cos(a) + cross(N, T) * sin(a)) * sqrt(max(0, 1 - z * z));
        }
        if (b == 0) d0 = d;
        float t = MISS;
        float2 bary;
        int h = Hit(p, d, t, false, bary);
        float3 thr0 = thr;
        thr *= gTint;
        if (h < 0 && glowOnly) END_PATH
        if (h < 0)
        {
            float ps = max(b == 0 ? FirstPdf(dot(n, d)) : dot(n, d) / 3.14159265, 1e-6); // never 0 / 0
            sum += thr * Sky(d) * (_Probe && b == 0 || gMetal.w > 0 ? 1 : ps / (ps + SkyPdf(d))); // weighed against SkyLight, where that was done
            END_PATH
        }
        Tri tr = _Tris[h];
        float3 g = normalize(cross(tr.e1.xyz, tr.e2.xyz));
        // Seen from the front only: the back of a panel right before the texel tells that the texel is hidden (see BURIED).
        if (b == 0 && !_Probe && dot(g, d) < 0 && InPlane(p, n, tr))
        {
            // Below its own facet: sent to the same angle above it instead, so that no light is lost.
            d -= 2 * dot(d, g) * g;
            d0 = d;
            t = MISS;
            h = Hit(p, d, t, false, bary);
            thr = thr0 * gTint;
            if (h < 0) { if (!glowOnly) sum += thr * Sky(d); END_PATH }
            tr = _Tris[h];
            g = normalize(cross(tr.e1.xyz, tr.e2.xyz));
            if (dot(g, d) < 0 && InPlane(p, n, tr)) END_PATH
        }
        TriUV tu = _TriUVs[h];
        Mat m = _Mats[(int)tu.uv2m.z];
        float2 uv = MatUV(tu, m, bary);
        float3 albedo = Bounced(m, uv);
        float3 emission = m.emission.rgb * _Tex.SampleLevel(sampler_linear_repeat, float3(uv, m.slices.y), 0).rgb;
        float3 gn = g;
        if (dot(gn, d) > 0)
        {
            gn = -gn;
            if (!((uint)m.emission.w & 1)) // as in Unity's bake: a back face absorbs, unless its material has Double Sided GI
            {
                if (b == 0) back++;
                END_PATH
            }
        }
        {
            // Glow, of a front face or a double sided one. Weighed against aiming at this triangle from the last point (Emitted),
            // where that was done.
            float pb = b == 0 ? FirstPdf(dot(n, d)) : dot(n, d) / 3.14159265, pl = tu.uv2m.w * 2 / length(cross(tr.e1.xyz, tr.e2.xyz)) * t * t / -dot(gn, d);
            sum += thr * emission * (_Probe && b == 0 || gMetal.w > 0 || tu.uv2m.w == 0 ? 1 : pb / (pb + pl + gJoin * ((uint)m.emission.w & 1 ? 0.5 : 1) * tr.e1.w * pb));
            gJoin = join ? JOIN_SHARE * t * t / (pb * -dot(gn, d)) : 0;
        }
        if (glowOnly) END_PATH
        thr *= albedo;
        gCarry = Lum(thr);
        gGroup = 0;
        p += d * t;
        p += gn * max(Eps(p), 1e-6 * max(length(tr.e1.xyz), length(tr.e2.xyz))); // a hit on a triangle kilometers wide is that much less exact
        n = gn;
        gMetal = m.slices.w < 0 ? float4(d, -m.slices.w) : 0;
        sum += thr * Direct(p, n, false, false, -1, rng, unusedDir);
        if (b >= 1 && b + 1 < bounces) // Russian roulette: a dim path goes on less often, weighted up when it does
        {
            float q = saturate(max(thr.r, max(thr.g, thr.b)));
            if (Rnd(rng) >= q) END_PATH
            thr /= q;
            gCarry = Lum(thr);
        }
        if (b + 1 < bounces && gMetal.w == 0) sum += thr * (Emitted(p, n, false, rng, eL) + SkyLight(p, n, false, rng, eL)); // only where a next bounce ray could also find them
        b++;
    }
    // No bounce still needs the first ray: it tells whether the probe or texel sits inside geometry.
    [branch] if (bounces == 0) for (s = 0; s < samples; s++)
    {
        gGroup = own;
        float t = MISS;
        float2 bary;
        float3 d = _Probe ? N : FirstDir(N, done + s, seed);
        int h = Hit(p0, d, t, false, bary);
        if (h >= 0 && dot(cross(_Tris[h].e1.xyz, _Tris[h].e2.xyz), d) > 0 && !((uint)_Mats[(int)_TriUVs[h].uv2m.z].emission.w & 1)) back++;
    }
    if (!_Probe) { _DirAcc[id] = _DirAcc[id] + from.mean; _Mask[id] = _Mask[id] + msum; }
    if (!_Probe && _GI.w >= 2)
    {
        _Axes[uint3(id, 0)] = _Axes[uint3(id, 0)] + float4(from.x, from.all.r);
        _Axes[uint3(id, 1)] = _Axes[uint3(id, 1)] + float4(from.y, from.all.g);
        _Axes[uint3(id, 2)] = _Axes[uint3(id, 2)] + float4(from.z, from.all.b);
    }
    // alpha: samples of the texel, 0 where it is mostly inside geometry, so the AO filter does not spread its darkness
    if (!_Probe && _AO.x > 0) _Occ[id] = _Occ[id] + float4(occ, 0, 0, back <= BURIED * samples ? samples : 0);
    _Accum[id] = acc + float4(sum * _GI.x + gSoft * _GI.z, samples);
    _Direct[id] = _Direct[id] + float4(dsum, back);
}
