using System.Text.Json.Serialization;

namespace ShaderlabLS.Models;

/// <summary>
/// Represents a ShaderLab Properties block property type (e.g., "2D", "Color", "Float", "Range").
/// </summary>
public sealed class PropertyTypeInfo
{
    /// <summary>Property type name (e.g., "2D", "Float", "Range").</summary>
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>Optional description of the property type.</summary>
    [JsonPropertyName("description")]
    public string Description { get; set; } = string.Empty;
}