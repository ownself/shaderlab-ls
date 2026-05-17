namespace ShaderlabLS.Models;

/// <summary>
/// Unified completion candidate used by CompletionHandler.
/// Aggregates data from different sources (HLSL, Unity, URP, document symbols)
/// for sorting, de-duplication, and final LSP CompletionItem generation.
/// </summary>
public sealed class CompletionCandidate
{
    /// <summary>Display label for the completion item.</summary>
    public string Label { get; set; } = string.Empty;

    /// <summary>LSP CompletionItemKind (e.g., Function=3, Variable=6, Keyword=14).</summary>
    public int Kind { get; set; }

    /// <summary>
    /// Detail text showing signature or type info.
    /// For functions: first overload signature.
    /// For variables: type name.
    /// </summary>
    public string Detail { get; set; } = string.Empty;

    /// <summary>Markdown documentation string.</summary>
    public string Documentation { get; set; } = string.Empty;

    /// <summary>
    /// Sort key value. Lower = higher priority.
    /// See CompletionHandler.CalculateMatchScore for the scoring scheme.
    /// </summary>
    public int SortScore { get; set; }

    /// <summary>Optional insert text (if different from Label, e.g., for snippet placeholders).</summary>
    public string? InsertText { get; set; }
}