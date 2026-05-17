using System.Text.Json.Serialization;

namespace ShaderlabLS.Models;

/// <summary>
/// Represents a preprocessor macro definition (e.g., UNITY_PASS_FORWARDBASE, UNITY_INSTANCING_ENABLED).
/// </summary>
public sealed class MacroInfo
{
    /// <summary>Macro name (e.g., "UNITY_PASS_FORWARDBASE").</summary>
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>Usage example or synopsis (e.g., "#ifdef UNITY_PASS_FORWARDBASE").</summary>
    [JsonPropertyName("synopsis")]
    public string Synopsis { get; set; } = string.Empty;

    /// <summary>Human-readable description.</summary>
    [JsonPropertyName("description")]
    public string Description { get; set; } = string.Empty;

    /// <summary>
    /// Source category: "HLSL", "Unity", or "URP".
    /// </summary>
    [JsonPropertyName("category")]
    public string Category { get; set; } = "Unity";
}