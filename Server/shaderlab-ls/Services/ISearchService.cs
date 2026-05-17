namespace ShaderlabLS.Services;

/// <summary>
/// Represents a single search match from a cross-file text search.
/// Returned by ISearchService.SearchAsync for navigation and rename operations.
/// </summary>
/// <param name="FilePath">Absolute path to the matched file.</param>
/// <param name="Line">0-based line number where the match was found.</param>
/// <param name="Column">0-based column offset within the line.</param>
/// <param name="LineText">Full text of the matching line.</param>
/// <param name="MatchLength">Length of the matched text substring.</param>
public record SearchMatch(
    string FilePath,
    int Line,
    int Column,
    string LineText,
    int MatchLength
);

/// <summary>
/// Cross-file text search service used by navigation Handlers
/// (Definition, References, WorkspaceSymbol, Rename).
///
/// Priority: external ripgrep (rg) → built-in fallback (Directory.EnumerateFiles + Regex).
/// Registered as a singleton in DI. Consumed via ISearchService.
/// </summary>
public interface ISearchService
{
    /// <summary>
    /// Search for <paramref name="pattern"/> across all ShaderLab-related files
    /// (*.shader, *.cginc, *.hlsl, *.compute, *.cg) under <paramref name="rootPath"/>.
    /// </summary>
    /// <param name="pattern">
    /// Search pattern. Plain text when <paramref name="useRegex"/> is false;
    /// a regular expression when true.
    /// </param>
    /// <param name="rootPath">Workspace root directory to search recursively.</param>
    /// <param name="useRegex">If true, <paramref name="pattern"/> is treated as a regex.</param>
    /// <param name="ct">Cancellation token; honours timeout and client shutdown.</param>
    /// <returns>All matches found, never null (empty list when nothing matches or root path is invalid).</returns>
    Task<List<SearchMatch>> SearchAsync(
        string pattern,
        string rootPath,
        bool useRegex = false,
        CancellationToken ct = default
    );
}