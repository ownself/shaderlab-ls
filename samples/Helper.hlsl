// Helper.hlsl — Pure HLSL file with independent functions and structs
// Tests: workspace symbol search, cross-file definition, references in .hlsl files

// Geometric structures
struct Ray
{
    float3 origin;
    float3 direction;
};

struct HitResult
{
    bool hit;
    float distance;
    float3 point;
    float3 normal;
};

// Math utility functions

// Linear interpolation between two values
float LerpFloat(float a, float b, float t)
{
    return a + (b - a) * t;
}

// Vector linear interpolation
float3 LerpFloat3(float3 a, float3 b, float t)
{
    return a + (b - a) * t;
}

// Ray-sphere intersection test
HitResult RaySphereIntersect(Ray ray, float3 sphereCenter, float radius)
{
    HitResult result;
    result.hit = false;
    result.distance = 0.0;
    result.point = float3(0, 0, 0);
    result.normal = float3(0, 0, 0);

    float3 oc = ray.origin - sphereCenter;
    float a = dot(ray.direction, ray.direction);
    float b = 2.0 * dot(oc, ray.direction);
    float c = dot(oc, oc) - radius * radius;
    float discriminant = b * b - 4.0 * a * c;

    if (discriminant < 0.0)
        return result;

    result.hit = true;
    result.distance = (-b - sqrt(discriminant)) / (2.0 * a);
    result.point = ray.origin + ray.direction * result.distance;
    result.normal = normalize(result.point - sphereCenter);

    return result;
}

// Color blending utilities
float3 BlendScreen(float3 base, float3 blend)
{
    return 1.0 - (1.0 - base) * (1.0 - blend);
}

float3 BlendOverlay(float3 base, float3 blend)
{
    float3 result;
    result.r = base.r < 0.5 ? 2.0 * base.r * blend.r : 1.0 - 2.0 * (1.0 - base.r) * (1.0 - blend.r);
    result.g = base.g < 0.5 ? 2.0 * base.g * blend.g : 1.0 - 2.0 * (1.0 - base.g) * (1.0 - blend.g);
    result.b = base.b < 0.5 ? 2.0 * base.b * blend.b : 1.0 - 2.0 * (1.0 - base.b) * (1.0 - blend.b);
    return result;
}

// Unused function (should generate Hint diagnostic)
float3 UnusedColorFunction(float3 rgb)
{
    return rgb * 0.5 + 0.5;
}