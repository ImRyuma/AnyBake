Shader "Hidden/AnyBake/Hit"
{
    SubShader
    {
        Pass
        {
            Name "AnyBake"
            HLSLPROGRAM
            #pragma raytracing surface
            #include "AnyBakeMat.hlsl"
            struct Payload { float t; int prim; float2 bary; }; // must match AnyBakeCore.hlsl
            struct Attr { float2 bary; };
            float _PrimOffset; // triangles of the alpha-cutout part come after the opaque ones

            [shader("closesthit")]
            void Closest(inout Payload p : SV_RayPayload, Attr a : SV_IntersectionAttributes)
            {
                bool tinted = any(float3(p.t, p.bary) != 1); // the tint so far, see Any
                p.t = RayTCurrent();
                p.prim = PrimitiveIndex() + (int)_PrimOffset + (tinted ? TINTED : 0);
                p.bary = a.bary;
            }

            // Only runs for the part of the scene that lets some rays through. prim starts as Cut's ray, t and bary as the tint.
            [shader("anyhit")]
            void Any(inout Payload p : SV_RayPayload, Attr a : SV_IntersectionAttributes)
            {
                float3 tint = float3(p.t, p.bary);
                if (!Cut(PrimitiveIndex() + (int)_PrimOffset, a.bary, (uint)p.prim, tint)) return;
                p.t = tint.x; p.bary = tint.yz;
                IgnoreHit();
            }
            ENDHLSL
        }
    }
}
