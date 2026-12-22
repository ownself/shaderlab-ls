// Original synthetic fixture; no Unity source copied.
Shader "Tests/BuiltinStyle"
{
    Properties
    {
        [HDR] _Tint ("Tint", Color) = (1,1,1,1)
        _Tex ("Texture", 2D) = "white" {}
    }
    CGINCLUDE
    float4 Shared(float4 x) { return x; }
    ENDCG
    SubShader
    {
        Tags { "RenderType"="Opaque" }
        Lighting Off
        GrabPass { Tags { "LightMode"="Always" } "_Grab" }
        Pass
        {
            Cull Back
            ZWrite On
            CGPROGRAM
            #pragma vertex vert
            float4 vert(float4 p : POSITION) : SV_POSITION { return Shared(p); }
            ENDCG
        }
    }
    Dependency "BaseMapShader" = "Tests/BaseMap"
    Fallback Off
}
