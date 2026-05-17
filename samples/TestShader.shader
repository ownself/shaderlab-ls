// TestShader.shader — Complete ShaderLab shader for integration testing
// Covers: Properties, SubShader, Pass, CGPROGRAM, structs, functions, #pragma
Shader "ShaderLabLS/TestShader"
{
    Properties
    {
        _MainTex ("Main Texture", 2D) = "white" {}
        _Color ("Tint Color", Color) = (1, 1, 1, 1)
        _Glossiness ("Smoothness", Range(0, 1)) = 0.5
        _Metallic ("Metallic", Range(0, 1)) = 0.0
        _NormalMap ("Normal Map", 2D) = "bump" {}
        _CubeMap ("Environment", Cube) = "" {}
        _Intensity ("Intensity", Float) = 1.0
        _UnusedProp ("Unused Property", Float) = 0.0
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" }
        LOD 200

        Pass
        {
            Tags { "LightMode" = "ForwardBase" }

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fog

            #include "Common.cginc"

            // Input structure for vertex shader
            struct appdata
            {
                float4 vertex : POSITION;
                float3 normal : NORMAL;
                float4 texcoord : TEXCOORD0;
            };

            // Output from vertex to fragment shader
            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 worldNormal : TEXCOORD1;
                float3 worldPos : TEXCOORD2;
                UNITY_FOG_COORDS(3)
            };

            // Uniform variables
            sampler2D _MainTex;
            float4 _MainTex_ST;
            float4 _Color;
            float _Glossiness;
            float _Metallic;
            float _UnusedUniform;

            // Vertex shader — entry point (never flagged as unused)
            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = TRANSFORM_TEX(v.texcoord, _MainTex);
                o.worldNormal = UnityObjectToWorldNormal(v.normal);
                o.worldPos = mul(unity_ObjectToWorld, v.vertex).xyz;
                UNITY_TRANSFER_FOG(o, o.pos);
                return o;
            }

            // Fragment shader — entry point
            float4 frag(v2f i) : SV_Target
            {
                float3 normal = normalize(i.worldNormal);

                // Call a helper function from Common.cginc
                float3 lighting = ComputeSimpleLighting(normal, i.worldPos);

                float4 texColor = tex2D(_MainTex, i.uv);
                float4 result = texColor * _Color * float4(lighting, 1.0);

                // Variable scoping test: unused variables
                float3 tempColor = result.rgb * 1.5;  // declared but never used after reassignment
                float _ignoredValue = 0.0;              // underscore prefix = intentionally unused
                float4 finalColor = result;
                finalColor = ApplyFog(finalColor, i);

                return finalColor;
            }
            ENDCG
        }

        // Shadow caster pass
        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }

            CGPROGRAM
            #pragma vertex ShadowVert
            #pragma fragment ShadowFrag

            struct ShadowInput
            {
                float4 vertex : POSITION;
            };

            float4 ShadowVert(ShadowInput v) : SV_POSITION
            {
                return UnityObjectToClipPos(v.vertex);
            }

            float4 ShadowFrag() : SV_Target
            {
                return 0;
            }
            ENDCG
        }
    }

    Fallback "Diffuse"
}