// Original synthetic fixture; no Unity source copied.
Shader "Tests/UrpStyle"
{
    Properties { _Cull ("Cull", Float) = 2 }
    HLSLINCLUDE
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
    ENDHLSL
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" }
        Pass
        {
            Name "Forward"
            Tags { "LightMode"="UniversalForward" }
            Cull [_Cull]
            ZClip false
            Blend One Zero
            HLSLPROGRAM
            float4 frag() : SV_Target { return 1; }
            ENDHLSL
        }
        Pass
        {
            Name "Shadow"
            HLSLPROGRAM
            float4 frag() : SV_Target { return 0; }
            ENDHLSL
        }
    }
}
