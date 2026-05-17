using System.Text.Json.Serialization;

namespace ShaderlabLS.Models;

/// <summary>
/// Represents a built-in Unity/HLSL global variable (e.g., _WorldSpaceCameraPos, _Time).
/// </summary>
public sealed class VariableInfo
{
    /// <summary>Variable name (e.g., "_WorldSpaceCameraPos").</summary>
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>Data type (e.g., "float3", "float4x4", "sampler2D").</summary>
    [JsonPropertyName("type")]
    public string Type { get; set; } = string.Empty;

    /// <summary>Human-readable description of the variable.</summary>
    [JsonPropertyName("description")]
    public string Description { get; set; } = string.Empty;

    /// <summary>
    /// Source category: "HLSL", "Unity", or "URP".
    /// </summary>
    [JsonPropertyName("category")]
    public string Category { get; set; } = "Unity";
}