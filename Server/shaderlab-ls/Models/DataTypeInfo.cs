using System.Text.Json.Serialization;

namespace ShaderlabLS.Models;

/// <summary>
/// Represents a built-in HLSL data type (e.g., "float3", "sampler2D", "float4x4").
/// </summary>
public sealed class DataTypeInfo
{
    /// <summary>Type name (e.g., "float4x4", "sampler2D").</summary>
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>Optional description of the type.</summary>
    [JsonPropertyName("description")]
    public string Description { get; set; } = string.Empty;

    /// <summary>
    /// Source category: "HLSL", "Unity", or "URP".
    /// </summary>
    [JsonPropertyName("category")]
    public string Category { get; set; } = "HLSL";
}