using ShaderlabLS.Models;

namespace ShaderlabLS.Services;

/// <summary>
/// Abstraction for built-in shader data access.
/// Implementations load from EmbeddedResource JSON, external files, or dynamic sources.
/// </summary>
public interface IDataProvider
{
    /// <summary>All built-in functions (HLSL, Unity, URP) keyed by name.</summary>
    IReadOnlyDictionary<string, FunctionInfo> GetFunctions();

    /// <summary>All built-in variables keyed by name.</summary>
    IReadOnlyDictionary<string, VariableInfo> GetVariables();

    /// <summary>All built-in macros keyed by name.</summary>
    IReadOnlyDictionary<string, MacroInfo> GetMacros();

    /// <summary>All HLSL data types keyed by name.</summary>
    IReadOnlyDictionary<string, DataTypeInfo> GetDataTypes();

    /// <summary>All keywords (HLSL + ShaderLab) keyed by name.</summary>
    IReadOnlyDictionary<string, KeywordInfo> GetKeywords();

    /// <summary>All #pragma directives keyed by name.</summary>
    IReadOnlyDictionary<string, PragmaInfo> GetPragmas();

    /// <summary>ShaderLab Properties block type list (order preserved).</summary>
    IReadOnlyList<PropertyTypeInfo> GetPropertyTypes();
}