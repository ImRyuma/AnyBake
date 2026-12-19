// Self-test only: writes what AnyBakeVolume.hlsl reads at one world position and normal.
Shader "Hidden/AnyBake/VolumeProbe"
{
    SubShader
    {
        Pass
        {
            Cull Off ZTest Always ZWrite Off

            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            #include "UnityCG.cginc"
            #include "Packages/com.imryuma.anybake/Runtime/AnyBakeVolume.hlsl"

            float4 _Pos, _Nrm;

            float4 frag(v2f_img i) : SV_Target { return float4(AnyBakeVolumeIrradiance(_Pos.xyz, _Nrm.xyz), 1); }
            ENDCG
        }
    }
}
