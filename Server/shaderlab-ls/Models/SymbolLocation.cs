namespace ShaderlabLS.Models;

/// <summary>
/// Kind of a symbol indexed in the workspace symbol index.
/// Used as a classifier in SymbolLocation and for kind-filtered lookups.
/// </summary>
public enum SymbolKind
{
    /// <summary>HLSL/CG function definition: "float4 frag(v2f i) { }"</summary>
    Function,

    /// <summary>Preprocessor macro: "#define PI 3.14"</summary>
    Macro,

    /// <summary>Struct / cbuffer / tbuffer definition: "struct Material { };"</summary>
    Struct,

    /// <summary>Variable declaration: "float4 _MainColor;"</summary>
    Variable,

    /// <summary>Shader module declaration: 'Shader "MyShader" { }' (only in .shader files)</summary>
    Shader,

    /// <summary>Properties block entry: '_MainTex ("Tex", 2D) = "white" {}'</summary>
    Property,
}

/// <summary>
/// Represents the location of a single symbol definition in the workspace.
/// The inverted index maps symbol name (case-insensitive) to a list of SymbolLocation entries.
///
/// FilePath uses normalized absolute paths (forward slashes) for consistent comparison.
/// Line and Column are 0-based, matching LSP Position semantics.
/// </summary>
/// <param name="FilePath">Absolute, normalized file path (forward slashes).</param>
/// <param name="Line">0-based line number.</param>
/// <param name="Column">0-based column (character offset within <paramref name="Line"/>).</param>
/// <param name="Kind">Symbol classifier (function, macro, struct, variable, shader, property).</param>
/// <param name="LineText">Full text of the matching line (optional; not stored in the core index to reduce memory).</param>
public record SymbolLocation(
    string FilePath,
    int Line,
    int Column,
    SymbolKind Kind,
    string? LineText = null
);