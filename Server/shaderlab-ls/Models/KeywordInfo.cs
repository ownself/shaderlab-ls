using System.Text.Json.Serialization;

namespace ShaderlabLS.Models;

/// <summary>
/// Represents a ShaderLab or HLSL language keyword (e.g., "Shader", "if", "return", "sampler_state").
/// Keyword type distinguishes block keywords, non-block keywords, and special keywords.
/// </summary>
public sealed class KeywordInfo
{
    /// <summary>Keyword name (e.g., "Shader", "CGPROGRAM", "if", "return").</summary>
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Keyword category: "Block", "NonBlock", or "Special".
    /// </summary>
    [JsonPropertyName("keywordType")]
    public string KeywordType { get; set; } = "NonBlock";

    /// <summary>Human-readable description.</summary>
    [JsonPropertyName("description")]
    public string Description { get; set; } = string.Empty;

    /// <summary>
    /// Source category: "HLSL" or "ShaderLab".
    /// </summary>
    [JsonPropertyName("category")]
    public string Category { get; set; } = "HLSL";
}