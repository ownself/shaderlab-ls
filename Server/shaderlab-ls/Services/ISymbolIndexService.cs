using ShaderlabLS.Models;

namespace ShaderlabLS.Services;

/// <summary>
/// In-memory inverted index of all user-defined symbols across the workspace.
/// Built at startup by scanning all .shader/.cginc/.hlsl/.compute/.cg files,
/// and incrementally updated on document open/change/close events.
///
/// Registered as a singleton in DI. Consumed via ISymbolIndexService.
///
/// Primary consumers:
///   - DefinitionHandler  — Layer 3a fast-path lookup before SearchService fallback
///   - WorkspaceSymbolHandler — full-scan fuzzy matching (replaces runtime rg)
///   - CompletionHandler  — workspace word completion source
/// </summary>
public interface ISymbolIndexService
{
    /// <summary>
    /// Find all definition locations for a symbol by exact name (case-insensitive).
    /// Returns an empty list when the symbol is not in the index.
    /// </summary>
    IReadOnlyList<SymbolLocation> FindSymbol(string name);

    /// <summary>
    /// Find all definition locations for a symbol, filtered by <paramref name="kind"/>.
    /// Falls back to all kinds when no match for the specific kind.
    /// </summary>
    IReadOnlyList<SymbolLocation> FindSymbol(string name, SymbolKind kind);

    /// <summary>
    /// Return the entire symbol → locations map for full-scan operations.
    /// Used by WorkspaceSymbolHandler to apply FuzzyMatcher over all indexed symbols.
    /// Returns a snapshot copy; the caller does not receive live updates.
    /// </summary>
    IReadOnlyDictionary<string, IReadOnlyList<SymbolLocation>> GetAllSymbols();

    /// <summary>
    /// Return the set of all distinct symbol names. Lightweight—does not copy location lists.
    /// Used by CompletionHandler as the "workspace word" completion source.
    /// </summary>
    ISet<string> GetAllSymbolNames();

    /// <summary>
    /// Whether the initial index build has completed (at least one file scanned).
    /// Handlers fall back to SearchService when this is false.
    /// </summary>
    bool IsReady { get; }

    /// <summary>
    /// Build the full workspace symbol index by scanning all shader/HLSL/CG files.
    /// Safe to call multiple times — subsequent calls do nothing if already built.
    /// Runs asynchronously; caller should fire-and-forget or await as needed.
    /// </summary>
    /// <param name="workspaceRoot">Absolute path to the workspace root directory.</param>
    /// <param name="ct">Cancellation token. The build will stop early if cancelled.</param>
    Task BuildIndexAsync(string workspaceRoot, CancellationToken ct = default);

    /// <summary>
    /// Total number of indexed symbol entries (sum of all location list counts).
    /// </summary>
    int TotalSymbolCount { get; }

    /// <summary>
    /// Number of distinct files that have been indexed.
    /// </summary>
    int IndexedFileCount { get; }

    /// <summary>
    /// Incrementally update the index for a single file.
    /// Called by TextDocumentSyncHandler on document open/change/close events.
    /// Pass <paramref name="newText"/> = null to remove all entries for the file (on close).
    /// </summary>
    /// <param name="filePath">Absolute, normalized file path.</param>
    /// <param name="newText">Full document text, or null to remove entries.</param>
    void UpdateFile(string filePath, string? newText);
}