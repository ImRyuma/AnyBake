// Rasterizes a mesh in lightmap UV space, writing world position and normal per texel.
Shader "Hidden/AnyBake/UVRaster"
{
    SubShader
    {
        Pass
        {
            Cull Off ZTest Always ZWrite Off

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            float4 _ST;
            float _UseUV0, _Flags;
            float _Mirror; // 1, -1 on objects scaled inside out, 0: the mesh has no tangents
            float4x4 _N2W; // for normals: also right for objects flattened to nothing along an axis, unlike Unity's

            struct v2f { float4 pos : SV_POSITION; float3 wp : TEXCOORD0; float3 wn : TEXCOORD1; float4 wt : TEXCOORD2; };
            struct fo { float4 p : SV_Target0; float4 n : SV_Target1; float4 t : SV_Target2; };

            v2f vert(float4 vertex : POSITION, float3 normal : NORMAL, float4 tangent : TANGENT, float2 uv0 : TEXCOORD0, float2 uv1 : TEXCOORD1)
            {
                v2f o;
                float2 uv = (_UseUV0 > 0.5 ? uv0 : uv1) * _ST.xy + _ST.zw;
                o.pos = float4(uv * 2 - 1, 0.5, 1);
                #if UNITY_UV_STARTS_AT_TOP
                o.pos.y = -o.pos.y;
                #endif
                o.wp = mul(unity_ObjectToWorld, float4(vertex.xyz, 1)).xyz;
                float3 n = mul((float3x3)_N2W, normal);
                o.wn = dot(n, n) > 0 ? normalize(n) : 0; // a zero normal would normalize to NaN
                // Without tangents: those Unity's terrain shaders make.
                o.wt = _Mirror == 0 ? float4(cross(o.wn, float3(0, 0, 1)), -1) : float4(mul((float3x3)unity_ObjectToWorld, tangent.xyz), tangent.w * _Mirror);
                return o;
            }

            fo frag(v2f i)
            {
                fo o;
                o.p = float4(i.wp, max(1e-6, max(length(ddx(i.wp)), length(ddy(i.wp))))); // w: world size of the texel, 0 where nothing is
                o.n = float4(i.wn, _Flags); // w: 1 with Receive Shadows off, + 2 x LOD group of a lower LOD
                o.t = dot(i.wt.xyz, i.wt.xyz) > 1e-12 ? float4(normalize(i.wt.xyz), i.wt.w < 0 ? -1 : 1) : float4(1, 0, 0, 1);
                return o;
            }
            ENDCG
        }

        // Multiplies the alpha already there by a texture's: the opacity of materials whose META pass draws alpha 1.
        Pass
        {
            Cull Off ZTest Always ZWrite Off ColorMask A
            Blend Zero One, Zero SrcAlpha

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float4 _MainTex_ST;
            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };
            v2f vert(float4 vertex : POSITION, float2 uv : TEXCOORD0)
            {
                v2f o;
                o.pos = mul(UNITY_MATRIX_VP, float4(vertex.xyz, 1));
                o.uv = uv * _MainTex_ST.xy + _MainTex_ST.zw;
                return o;
            }
            float4 frag(v2f i) : SV_Target { return tex2D(_MainTex, i.uv).a; }
            ENDCG
        }

        // Adds 1 to every texel a triangle covers in lightmap UV space: above 1, charts overlap.
        Pass
        {
            Cull Off ZTest Always ZWrite Off
            Blend One One

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            float4 _ST;
            float4 vert(float4 vertex : POSITION, float2 uv1 : TEXCOORD1) : SV_POSITION
            {
                float2 uv = uv1 * _ST.xy + _ST.zw;
                #if UNITY_UV_STARTS_AT_TOP
                uv.y = 1 - uv.y;
                #endif
                return float4(uv * 2 - 1, 0.5, 1);
            }
            float4 frag() : SV_Target { return 1; }
            ENDCG
        }
    }
}
