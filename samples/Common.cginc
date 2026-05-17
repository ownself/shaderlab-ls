// Common.cginc — Shared utility functions and structs for shader testing
// Tests: function definitions, structs, cross-file definitions, unused function detection

#ifndef COMMON_CGINC
#define COMMON_CGINC

// Data structures shared across shaders
struct MaterialProperties
{
    float3 albedo;
    float roughness;
    float metallic;
    float3 emission;
};

struct LightInfo
{
    float3 direction;
    float3 color;
    float intensity;
};

// Helper functions

// Compute simple diffuse + specular lighting
float3 ComputeSimpleLighting(float3 normal, float3 worldPos)
{
    // Get main light direction
    float3 lightDir = normalize(_WorldSpaceLightPos0.xyz);
    float3 lightColor = _LightColor0.rgb;

    // Diffuse (Lambert)
    float NdotL = max(0.0, dot(normal, lightDir));
    float3 diffuse = lightColor * NdotL;

    // Simple specular (Blinn-Phong)
    float3 viewDir = normalize(_WorldSpaceCameraPos - worldPos);
    float3 halfDir = normalize(lightDir + viewDir);
    float spec = pow(max(0.0, dot(normal, halfDir)), 32.0);
    float3 specular = lightColor * spec * _Glossiness;

    return diffuse + specular;
}

// Apply fog to a color value
float4 ApplyFog(float4 color, v2f i)
{
    UNITY_APPLY_FOG(i.fogCoord, color);
    return color;
}

// This function is intentionally unused (should generate a Hint diagnostic)
float3 UnusedHelperFunction(float3 input)
{
    return input * 2.0;
}

#endif // COMMON_CGINC