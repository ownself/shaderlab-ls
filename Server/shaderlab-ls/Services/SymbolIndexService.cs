using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using ShaderlabLS.Models;
using ShaderlabLS.Parsers;
using ShaderlabVS;

namespace ShaderlabLS.Services;

/// <summary>
/// In-memory inverted index of all user-defined symbols across the workspace.
///
/// Built at startup by scanning all .shader/.cginc/.hlsl/.compute/.cg files,
/// then incrementally updated on document open/change/close events.
///
/// Architecture:
///   - ConcurrentDictionary{name → List{SymbolLocation}} for O(1) lookup
///   - Parallel.ForEach for startup scanning (CPU-bound; regex per file is cheap)
///   - AddOrUpdate for lock-free concurrent writes during parallel build
///
/// No disk persistence: startup rescan cost is acceptable (&lt;500ms for 100 files),
/// and it avoids cache invalidation + serialization complexity.
///
/// Registered as a singleton; consumed via ISymbolIndexService.
/// </summary>
public sealed class SymbolIndexService : ISymbolIndexService
{
    // ─── Regex patterns for symbol detection ────────────────────────────
    //
    // These mirror the patterns in SymbolParser but operate on Match objects
    // so we can compute exact line:column positions for each hit.
    // Patterns are kept in sync with SymbolParser by design.

    // Matches: [return_type] [function_name]( [params] )  — group 2 = name
    private static readonly Regex FunctionRegex = new(
        @"\b(\w+(?:[<>,]\s*\w+)?)\s+(\w+)\s*\([^)]*\)",
        RegexOptions.Compiled);

    // Matches: [type] [name] [optional array/initializer] ;  — group 2 = name
    private static readonly Regex VariableRegex = new(
        @"\b(\w+(?:[<>,]\s*\w+)?)\s+(\w+)\s*(?:\[[^\]]*\])?\s*(?:=[^;]*)?;",
        RegexOptions.Compiled);

    // Matches: struct Name  — group 1 = name
    private static readonly Regex StructRegex = new(
        @"\bstruct\s+(\w+)",
        RegexOptions.Compiled);

    // Matches: cbuffer Name | tbuffer Name  — group 1 = keyword, group 2 = name
    private static readonly Regex CBufferRegex = new(
        @"\b(cbuffer|tbuffer)\s+(\w+)",
        RegexOptions.Compiled);

    // Matches: #define NAME  — group 1 = name
    private static readonly Regex MacroRegex = new(
        @"^\s*#define\s+(\w+)",
        RegexOptions.Compiled | RegexOptions.Multiline);

    // Matches: Shader "Name"  — group 1 = name (only applied to .shader files)
    private static readonly Regex ShaderRegex = new(
        @"^\s*Shader\s+\""([^\""]+)\""",
        RegexOptions.Compiled | RegexOptions.Multiline);

    // ─── File enumeration constants ─────────────────────────────────────

    private static readonly string[] FilePatterns =
        ["*.shader", "*.cginc", "*.hlsl", "*.compute", "*.cg"];

    private static readonly HashSet<string> ExcludedDirNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", "node_modules", "Library", "obj", "bin", "Temp", "Build",
        "BuildResults", "Logs", "UserSettings", ".vs"
    };

    // ─── Index storage ──────────────────────────────────────────────────

    /// <summary>
    /// Inverted index: symbol name (case-insensitive) → all definition locations.
    /// </summary>
    private readonly ConcurrentDictionary<string, List<SymbolLocation>> _index =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Tracks which files have been indexed (for incremental update removal).
    /// </summary>
    private readonly ConcurrentDictionary<string, byte> _indexedFiles = new();

    /// <summary>
    /// INDEX.8.4: Reverse mapping from file path → symbol names it contributes.
    /// Allows O(#symbolsInFile) removal instead of O(totalSymbols) full scan.
    /// </summary>
    private readonly ConcurrentDictionary<string, HashSet<string>> _fileToSymbols =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly ILogger<SymbolIndexService> _logger;
    private int _totalSymbolCount;
    private int _isReady; // 0 = not ready, 1 = ready (volatile read/write)

    // ─── Constructor ────────────────────────────────────────────────────

    public SymbolIndexService(ILogger<SymbolIndexService> logger)
    {
        _logger = logger;
    }

    // ─── ISymbolIndexService properties ─────────────────────────────────

    /// <inheritdoc />
    public bool IsReady => Volatile.Read(ref _isReady) == 1;

    /// <inheritdoc />
    public int TotalSymbolCount => Volatile.Read(ref _totalSymbolCount);

    /// <inheritdoc />
    public int IndexedFileCount => _indexedFiles.Count;

    // ─── ISymbolIndexService queries ────────────────────────────────────

    /// <inheritdoc />
    public IReadOnlyList<SymbolLocation> FindSymbol(string name)
    {
        if (_index.TryGetValue(name, out var list))
            return list.AsReadOnly();
        return Array.Empty<SymbolLocation>();
    }

    /// <inheritdoc />
    public IReadOnlyList<SymbolLocation> FindSymbol(string name, SymbolKind kind)
    {
        if (_index.TryGetValue(name, out var list))
        {
            var filtered = list.Where(l => l.Kind == kind).ToList();
            return filtered.AsReadOnly();
        }
        return Array.Empty<SymbolLocation>();
    }

    /// <inheritdoc />
    public IReadOnlyDictionary<string, IReadOnlyList<SymbolLocation>> GetAllSymbols()
    {
        return _index.ToDictionary(
            kvp => kvp.Key,
            kvp => (IReadOnlyList<SymbolLocation>)kvp.Value.AsReadOnly(),
            StringComparer.OrdinalIgnoreCase);
    }

    /// <inheritdoc />
    public ISet<string> GetAllSymbolNames()
    {
        return _index.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    // ─── INDEX.2.3: Startup index building ──────────────────────────────

    /// <summary>
    /// Scan all ShaderLab files under <paramref name="workspaceRoot"/>
    /// and build the inverted index. Runs on a background thread; does not
    /// block the LSP main loop.
    /// </summary>
    /// <param name="workspaceRoot">Absolute path to the workspace root.</param>
    /// <param name="ct">Cancellation token (e.g., server shutdown).</param>
    public async Task BuildIndexAsync(string workspaceRoot, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(workspaceRoot) || !Directory.Exists(workspaceRoot))
        {
            _logger.LogWarning("SymbolIndex: workspaceRoot '{Root}' does not exist. Skipping index build.", workspaceRoot);
            return;
        }

        _logger.LogInformation("SymbolIndex: scanning workspace '{Root}'...", workspaceRoot);

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        // Enumerate all matching files, excluding known non-code directories
        var files = FilePatterns
            .SelectMany(pattern => Directory.EnumerateFiles(
                workspaceRoot, pattern, SearchOption.AllDirectories))
            .Where(f => ShouldIncludeFile(f, workspaceRoot))
            .ToList();

        if (files.Count == 0)
        {
            _logger.LogInformation("SymbolIndex: no ShaderLab files found under '{Root}'.", workspaceRoot);
            Volatile.Write(ref _isReady, 1);
            return;
        }

        _logger.LogDebug("SymbolIndex: found {Count} files before size filtering.", files.Count);

        // INDEX.8.2: Skip files larger than the configured threshold
        // Using default 500KB to avoid parsing generated/bundled code.
        var maxSize = 512_000; // default, can be made configurable via ServerOptions.Index.MaxFileSizeBytes
        files = files.Where(f =>
        {
            try
            {
                var fi = new FileInfo(f);
                var ok = fi.Length <= maxSize;
                if (!ok)
                    _logger.LogDebug("SymbolIndex: skipping large file {File} ({Size} bytes)", f, fi.Length);
                return ok;
            }
            catch
            {
                return false;
            }
        }).ToList();

        _logger.LogDebug("SymbolIndex: {Count} files after size filtering.", files.Count);

        // Parallel parsing: CPU-bound, each file takes <2ms of regex matching
        var parallelOptions = new ParallelOptions
        {
            MaxDegreeOfParallelism = Environment.ProcessorCount,
            CancellationToken = ct
        };

        try
        {
            Parallel.ForEach(files, parallelOptions, file => IndexFile(file));
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("SymbolIndex: index build cancelled.");
            return;
        }

        stopwatch.Stop();
        Volatile.Write(ref _isReady, 1);

        _logger.LogInformation(
            "SymbolIndex: built in {ElapsedMs}ms — {SymbolCount} symbols from {FileCount} files",
            stopwatch.ElapsedMilliseconds, TotalSymbolCount, IndexedFileCount);
    }

    // ─── INDEX.2.5: Single-file parsing ─────────────────────────────────

    /// <summary>
    /// Parse a single file and add all discovered symbols to the inverted index.
    /// Called from both BuildIndexAsync (startup scan) and UpdateFile (incremental).
    /// </summary>
    private void IndexFile(string filePath)
    {
        try
        {
            var text = File.ReadAllText(filePath);
            IndexText(filePath, text);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogDebug("SymbolIndex: skipping unreadable file '{Path}': {Message}",
                filePath, ex.Message);
        }
    }

    /// <summary>
    /// Parse text content and add discovered symbols to the index.
    /// Separated from IndexFile so it can be reused for in-memory buffer updates.
    /// </summary>
    internal void IndexText(string filePath, string text)
    {
        var normalizedPath = filePath.Replace('\\', '/');
        var masked = Utilities.MaskCommentsPreserveLayout(text);
        var isShaderFile = filePath.EndsWith(".shader", StringComparison.OrdinalIgnoreCase);

        // Track whether we added anything for this file
        var addedCount = 0;

        // ── Functions ──
        foreach (Match m in FunctionRegex.Matches(masked))
        {
            var name = m.Groups[2].Value;
            if (TryAddSymbol(normalizedPath, name, text, m.Groups[2].Index, SymbolKind.Function))
                addedCount++;
        }

        // ── Structs ──
        foreach (Match m in StructRegex.Matches(masked))
        {
            var name = m.Groups[1].Value;
            if (TryAddSymbol(normalizedPath, name, text, m.Groups[1].Index, SymbolKind.Struct))
                addedCount++;
        }

        // ── cbuffer / tbuffer (same SymbolKind as struct) ──
        foreach (Match m in CBufferRegex.Matches(masked))
        {
            var name = m.Groups[2].Value;
            if (TryAddSymbol(normalizedPath, name, text, m.Groups[2].Index, SymbolKind.Struct))
                addedCount++;
        }

        // ── Variables ──
        foreach (Match m in VariableRegex.Matches(masked))
        {
            var name = m.Groups[2].Value;
            if (TryAddSymbol(normalizedPath, name, text, m.Groups[2].Index, SymbolKind.Variable))
                addedCount++;
        }

        // ── Macros ──
        foreach (Match m in MacroRegex.Matches(masked))
        {
            var name = m.Groups[1].Value;
            if (TryAddSymbol(normalizedPath, name, text, m.Groups[1].Index, SymbolKind.Macro))
                addedCount++;
        }

        // ── Shader declarations (.shader files only) ──
        if (isShaderFile)
        {
            foreach (Match m in ShaderRegex.Matches(masked))
            {
                var name = m.Groups[1].Value;
                if (TryAddSymbol(normalizedPath, name, text, m.Groups[1].Index, SymbolKind.Shader))
                    addedCount++;
            }
        }

        // Mark file as indexed (even if zero symbols; still counts as scanned)
        _indexedFiles.TryAdd(normalizedPath, 0);

        _logger.LogDebug("SymbolIndex: indexed {Count} symbols from '{Path}'", addedCount, filePath);
    }

    /// <summary>
    /// Add a symbol entry to the index if it passes filtering.
    /// Returns true when the symbol was actually added.
    /// </summary>
    private bool TryAddSymbol(string filePath, string name, string fullText,
        int matchCharIndex, SymbolKind kind)
    {
        if (string.IsNullOrEmpty(name)) return false;
        if (SymbolParser.IsKeyword(name)) return false;

        var (line, column) = GetLineColumn(fullText, matchCharIndex);

        var location = new SymbolLocation(filePath, line, column, kind);

        // AddOrUpdate: updateValueFactory is serialised per key, so List.Add is safe
        _index.AddOrUpdate(
            name,
            _ => new List<SymbolLocation> { location },
            (_, existing) => { existing.Add(location); return existing; });

        // INDEX.8.4: Populate reverse mapping for O(1) removal
        _fileToSymbols.AddOrUpdate(
            filePath,
            _ => new HashSet<string>(StringComparer.OrdinalIgnoreCase) { name },
            (_, existing) => { existing.Add(name); return existing; });

        Interlocked.Increment(ref _totalSymbolCount);
        return true;
    }

    // ─── INDEX.3.1: Incremental update (public API, used by TextDocumentSyncHandler) ──

    /// <summary>
    /// Incrementally update the index for a single file.
    /// Pass <paramref name="newText"/> = null to remove the file's entries
    /// (e.g. on document close).
    /// </summary>
    /// <param name="filePath">Absolute, normalized file path.</param>
    /// <param name="newText">Full new text content, or null to remove entries.</param>
    public void UpdateFile(string filePath, string? newText)
    {
        // 1. Remove old entries for this file
        RemoveFile(filePath);

        // 2. If no new text (file closed), we're done
        if (newText == null) return;

        // 3. Reparse and add new entries
        IndexText(filePath, newText);
    }

    /// <summary>
    /// INDEX.8.4: Remove all index entries for the given file using reverse mapping.
    /// O(#symbolsInFile) instead of O(totalSymbols) full scan.
    /// </summary>
    private void RemoveFile(string filePath)
    {
        var normalized = filePath.Replace('\\', '/');

        // Fast path: use reverse mapping to only touch affected symbol names
        if (_fileToSymbols.TryRemove(normalized, out var symbolNames))
        {
            foreach (var name in symbolNames)
            {
                if (_index.TryGetValue(name, out var list))
                {
                    var removed = list.RemoveAll(loc => loc.FilePath == normalized);
                    Interlocked.Add(ref _totalSymbolCount, -removed);

                    // If the list is now empty, remove the key to keep _index clean
                    if (list.Count == 0)
                        _index.TryRemove(name, out _);
                }
            }
        }

        _indexedFiles.TryRemove(normalized, out _);

        _logger.LogDebug("SymbolIndex: removed '{Path}' from index", filePath);
    }

    // ─── Helpers ────────────────────────────────────────────────────────

    /// <summary>
    /// Compute 0-based (line, column) from a character offset in text.
    /// </summary>
    internal static (int line, int column) GetLineColumn(string text, int charIndex)
    {
        if (charIndex < 0 || charIndex > text.Length)
            return (0, 0);

        int line = 0;
        int lastNewline = -1;

        for (int i = 0; i < charIndex; i++)
        {
            if (text[i] == '\n')
            {
                line++;
                lastNewline = i;
            }
        }

        int column = charIndex - lastNewline - 1;
        return (line, column);
    }

    /// <summary>
    /// Determine whether a file should be included in the index scan.
    /// Only checks directory segments within the workspace (excludes parent dirs like system Temp).
    /// </summary>
    private static bool ShouldIncludeFile(string filePath, string workspaceRoot)
    {
        var normalizedRoot = workspaceRoot.Replace('\\', '/').TrimEnd('/');
        var normalizedPath = filePath.Replace('\\', '/');

        // Get the relative path from workspace root
        if (!normalizedPath.StartsWith(normalizedRoot + "/", StringComparison.OrdinalIgnoreCase))
            return false;

        var relative = normalizedPath[(normalizedRoot.Length + 1)..];

        // Only check path segments within the workspace (not parent directories)
        var segments = relative.Split('/');
        foreach (var segment in segments)
        {
            if (ExcludedDirNames.Contains(segment))
                return false;
        }
        return true;
    }
}