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
            float _UseUV0, _Unshadowed;

            struct v2f { float4 pos : SV_POSITION; float3 wp : TEXCOORD0; float3 wn : TEXCOORD1; };
            struct fo { float4 p : SV_Target0; float4 n : SV_Target1; };

            v2f vert(float4 vertex : POSITION, float3 normal : NORMAL, float2 uv0 : TEXCOORD0, float2 uv1 : TEXCOORD1)
            {
                v2f o;
                float2 uv = (_UseUV0 > 0.5 ? uv0 : uv1) * _ST.xy + _ST.zw;
                o.pos = float4(uv * 2 - 1, 0.5, 1);
                #if UNITY_UV_STARTS_AT_TOP
                o.pos.y = -o.pos.y;
                #endif
                o.wp = mul(unity_ObjectToWorld, float4(vertex.xyz, 1)).xyz;
                o.wn = UnityObjectToWorldNormal(normal);
                return o;
            }

            fo frag(v2f i)
            {
                fo o;
                o.p = float4(i.wp, 1); // w = coverage
                o.n = float4(i.wn, _Unshadowed); // w: 1 with Receive Shadows off
                return o;
            }
            ENDCG
        }
    }
}
