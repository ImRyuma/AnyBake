// The texels an object would get, drawn over it in the Scene view (see TexelView.cs).
Shader "Hidden/AnyBake/TexelView"
{
    SubShader
    {
        Pass
        {
            Cull Back ZTest LEqual ZWrite On

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #include "UnityCG.cginc"

            float4 _Texels; // lightmap UV to texels: scale, offset
            float4 _Shade;
            float _UseUV0;

            struct v2f { float4 pos : SV_POSITION; float2 at : TEXCOORD0; float3 normal : TEXCOORD1; };

            v2f vert(float4 vertex : POSITION, float3 normal : NORMAL, float2 uv0 : TEXCOORD0, float2 uv1 : TEXCOORD1)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(vertex);
                o.at = (_UseUV0 > 0.5 ? uv0 : uv1) * _Texels.xy + _Texels.zw;
                o.normal = mul((float3x3)unity_ObjectToWorld, normal);
                return o;
            }

            float4 frag(v2f i) : SV_Target
            {
                // Squares of one texel; far away, where several fall into a pixel, their average.
                float2 wide = max(fwidth(i.at), 1e-5), side = clamp((abs(frac(i.at * 0.5) - 0.5) - 0.25) * 2 / wide, -0.5, 0.5);
                float check = side.x * side.y * 2 + 0.5;
                check = lerp(check, 0.5, saturate(max(wide.x, wide.y) * 1.5 - 0.5));
                float light = 0.75 + 0.25 * dot(normalize(i.normal + 1e-6), normalize(float3(0.3, 0.8, 0.5)));
                return float4(_Shade.rgb * light * lerp(0.45, 1, check), 1);
            }
            ENDCG
        }
    }
}
