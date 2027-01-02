// Self-test only: VolumeProbe with the volume as material properties, as shaders with Bakery volume support declare it.
Shader "Hidden/AnyBake/VolumeProbeMaterial"
{
    Properties
    {
        _Volume0 ("Volume 0", 3D) = "black" {}
        _Volume1 ("Volume 1", 3D) = "black" {}
        _Volume2 ("Volume 2", 3D) = "black" {}
        _VolumeMin ("Volume Min", Vector) = (0, 0, 0, 0)
        _VolumeInvSize ("Volume Inv Size", Vector) = (1000001, 1000001, 1000001, 0)
        _VolumeRY ("Volume Turn", Vector) = (0, 1, 0, 0)
    }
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
