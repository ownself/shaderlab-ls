using System.Text.Json.Serialization;

namespace ShaderlabLS.Models;

/// <summary>
/// Represents a built-in HLSL/CG/Unity/URP function with its overloaded signatures.
/// </summary>
public sealed class FunctionInfo
{
    /// <summary>Function name (e.g., "abs", "UnityObjectToClipPos").</summary>
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Overloaded signature variants. Each entry is a full signature string
    /// (e.g., "float abs(float a)", "int abs(int a)").
    /// </summary>
    [JsonPropertyName("signatures")]
    public string[] Signatures { get; set; } = [];

    /// <summary>Human-readable description of the function.</summary>
    [JsonPropertyName("description")]
    public string Description { get; set; } = string.Empty;

    /// <summary>
    /// Source category: "HLSL", "Unity", or "URP".
    /// Used by DataService to filter completions per ServerOptions toggles.
    /// </summary>
    [JsonPropertyName("category")]
    public string Category { get; set; } = "HLSL";
}