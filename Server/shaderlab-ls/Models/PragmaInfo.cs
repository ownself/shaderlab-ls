using System.Text.Json.Serialization;

namespace ShaderlabLS.Models;

/// <summary>
/// Represents a #pragma directive (e.g., "vertex", "fragment", "multi_compile", "target").
/// </summary>
public sealed class PragmaInfo
{
    /// <summary>Pragma directive name (e.g., "vertex", "multi_compile").</summary>
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>Human-readable description of the pragma.</summary>
    [JsonPropertyName("description")]
    public string Description { get; set; } = string.Empty;
}