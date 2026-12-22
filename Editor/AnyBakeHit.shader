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
                p.t = RayTCurrent();
                p.prim = PrimitiveIndex() + (int)_PrimOffset;
                p.bary = a.bary;
            }

            // Only runs for the part of the scene that lets some rays through. Shadow rays to lights start with prim = 1.
            [shader("anyhit")]
            void Any(inout Payload p : SV_RayPayload, Attr a : SV_IntersectionAttributes)
            {
                if (Cut(PrimitiveIndex() + (int)_PrimOffset, a.bary, p.prim == 1)) IgnoreHit();
            }
            ENDHLSL
        }
    }
}
