using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using MediatR;
using Microsoft.Extensions.Logging;
using OmniSharp.Extensions.JsonRpc;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using OmniSharp.Extensions.LanguageServer.Protocol.Workspace;
using ShaderlabLS.Management;
using ShaderlabLS.Services;
using Range = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;

namespace ShaderlabLS.Handlers;

/// <summary>
/// LSP WorkspaceSymbol handler — global fuzzy symbol search (like Ctrl+T / Telescope).
///
/// Strategy:
///   1. Empty query → return empty (LSP allows this).
///   2. Non-empty query → check LRU cache → hit: re-sort & return.
///   3. Cache miss → parallel ISearchService search for 3 symbol categories
///      (Function, Struct, Shader) → deduplicate → cache → filter/sort via FuzzyMatcher.
///
/// Cache: per-query, capacity 50, TTL 30 seconds.
///
/// WSSYM.1–WSSYM.5
/// </summary>
public class WorkspaceSymbolHandler :
    IJsonRpcRequestHandler<WorkspaceSymbolParams, Container<SymbolInformation>>,
    IRegistration<WorkspaceSymbolRegistrationOptions, WorkspaceSymbolCapability>
{
    private readonly ILogger<WorkspaceSymbolHandler> _logger;
    private readonly ISearchService _searchService;
    private readonly Workspace _workspace;

    // ─── LRU query cache (WSSYM.4) ─────────────────────────────────────

    private readonly ConcurrentDictionary<string, CacheEntry> _cache = new();
    private const int CacheCapacity = 50;
    private static readonly TimeSpan CacheTTL = TimeSpan.FromSeconds(30);

    private readonly record struct CacheEntry(
        List<SymbolInformation> Symbols,
        DateTime CachedAt
    );

    // ─── Regex patterns for extracting names from matched lines ────────

    private static readonly Regex FunctionNameRegex = new(
        @"^\s*[\w]+(?:[<>,]\s*[\w]+)?\s+(\w+)\s*\(",
        RegexOptions.Compiled);

    private static readonly Regex StructNameRegex = new(
        @"\b(struct|cbuffer|tbuffer)\s+(\w+)",
        RegexOptions.Compiled);

    private static readonly Regex ShaderNameRegex = new(
        @"Shader\s+""([^""]+)""",
        RegexOptions.Compiled);

    // ─── Constructor ───────────────────────────────────────────────────

    public WorkspaceSymbolHandler(
        ILogger<WorkspaceSymbolHandler> logger,
        ISearchService searchService,
        Workspace workspace)
    {
        _logger = logger;
        _searchService = searchService;
        _workspace = workspace;
    }

    /// <inheritdoc />
    public WorkspaceSymbolRegistrationOptions GetRegistrationOptions(
        WorkspaceSymbolCapability capability,
        ClientCapabilities clientCapabilities) => new();

    /// <summary>
    /// Main entry point. Returns flat list of SymbolInformation for matching symbols.
    /// </summary>
    public async Task<Container<SymbolInformation>> Handle(
        WorkspaceSymbolParams request,
        CancellationToken cancellationToken)
    {
        var query = request.Query?.Trim() ?? string.Empty;

        // WSSYM.2: Skip empty queries (LSP allows this)
        if (string.IsNullOrEmpty(query))
        {
            _logger.LogDebug("WorkspaceSymbol: empty query, returning empty");
            return new Container<SymbolInformation>();
        }

        var rootPath = GetWorkspaceRoot();
        if (rootPath == null)
        {
            _logger.LogWarning("WorkspaceSymbol: no workspace root available");
            return new Container<SymbolInformation>();
        }

        _logger.LogDebug("WorkspaceSymbol: query='{Query}', root='{Root}'", query, rootPath);

        // WSSYM.4: Check LRU cache
        if (_cache.TryGetValue(query, out var cached))
        {
            if (DateTime.UtcNow - cached.CachedAt < CacheTTL)
            {
                _logger.LogDebug("WorkspaceSymbol: cache hit for '{Query}' ({Count} symbols)",
                    query, cached.Symbols.Count);
                var sorted = FuzzyMatcher.MatchAndSort(query, cached.Symbols, s => s.Name);
                return new Container<SymbolInformation>(sorted);
            }
            _cache.TryRemove(query, out _);
        }

        // WSSYM.2: Parallel search for 3 symbol types
        var allSymbols = await SearchAllSymbolsAsync(query, rootPath, cancellationToken);

        // WSSYM.4: Cache the result (with eviction if over capacity)
        if (allSymbols.Count > 0)
        {
            EvictIfNeeded();
            _cache[query] = new CacheEntry(allSymbols, DateTime.UtcNow);
        }

        // WSSYM.3: Filter & sort with FuzzyMatcher
        var result = FuzzyMatcher.MatchAndSort(query, allSymbols, s => s.Name);

        _logger.LogDebug("WorkspaceSymbol: {Count} results for '{Query}'", result.Count, query);

        return new Container<SymbolInformation>(result);
    }

    // ─── WSSYM.2: Parallel search ──────────────────────────────────────

    private async Task<List<SymbolInformation>> SearchAllSymbolsAsync(
        string query,
        string rootPath,
        CancellationToken ct)
    {
        var functionTask = _searchService.SearchAsync(
            @"^\s*[\w]+(?:[<>,]\s*[\w]+)?\s+\w+\s*\(", rootPath, useRegex: true, ct);
        var structTask = _searchService.SearchAsync(
            @"\b(struct|cbuffer|tbuffer)\s+\w+", rootPath, useRegex: true, ct);
        var shaderTask = _searchService.SearchAsync(
            @"^Shader\s+""[^""]+""", rootPath, useRegex: true, ct);

        await Task.WhenAll(functionTask, structTask, shaderTask);

        var functionMatches = await functionTask;
        var structMatches = await structTask;
        var shaderMatches = await shaderTask;

        var allSymbols = new List<SymbolInformation>();

        foreach (var match in functionMatches)
        {
            var fnMatch = FunctionNameRegex.Match(match.LineText);
            if (fnMatch.Success)
            {
                var name = fnMatch.Groups[1].Value;
                if (!IsHLSLKeyword(name))
                    allSymbols.Add(CreateSymbol(name, SymbolKind.Function,
                        match.FilePath, match.Line, match.LineText, name));
            }
        }

        foreach (var match in structMatches)
        {
            var stMatch = StructNameRegex.Match(match.LineText);
            if (stMatch.Success)
            {
                var name = stMatch.Groups[2].Value;
                if (!IsHLSLKeyword(name))
                    allSymbols.Add(CreateSymbol(name, SymbolKind.Struct,
                        match.FilePath, match.Line, match.LineText, name));
            }
        }

        foreach (var match in shaderMatches)
        {
            var shMatch = ShaderNameRegex.Match(match.LineText);
            if (shMatch.Success)
            {
                var name = shMatch.Groups[1].Value;
                allSymbols.Add(CreateSymbol($"Shader \"{name}\"", SymbolKind.Module,
                    match.FilePath, match.Line, match.LineText, name));
            }
        }

        return DeduplicateByNameAndKind(allSymbols);
    }

    // ─── WSSYM.3: Deduplication ────────────────────────────────────────

    private static List<SymbolInformation> DeduplicateByNameAndKind(
        List<SymbolInformation> symbols)
    {
        var seen = new HashSet<(string Name, SymbolKind Kind)>();
        var result = new List<SymbolInformation>();

        foreach (var sym in symbols)
        {
            if (seen.Add((sym.Name, sym.Kind)))
                result.Add(sym);
        }

        return result;
    }

    // ─── WSSYM.4: LRU cache eviction ───────────────────────────────────

    private void EvictIfNeeded()
    {
        if (_cache.Count < CacheCapacity)
            return;

        var oldest = _cache
            .OrderBy(kvp => kvp.Value.CachedAt)
            .Take(_cache.Count - CacheCapacity + 1)
            .Select(kvp => kvp.Key)
            .ToList();

        foreach (var key in oldest)
            _cache.TryRemove(key, out _);

        _logger.LogDebug("WorkspaceSymbol: cache evicted {Count} entries", oldest.Count);
    }

    // ─── Helpers ────────────────────────────────────────────────────────

    private static SymbolInformation CreateSymbol(
        string name, SymbolKind kind,
        string filePath, int line, string lineText, string matchName)
    {
        int col = lineText.IndexOf(matchName, StringComparison.Ordinal);
        if (col < 0) col = 0;

        return new SymbolInformation
        {
            Name = name,
            Kind = kind,
            Location = new Location
            {
                Uri = Helpers.ToUri(filePath),
                Range = new Range(line, col, line, col + matchName.Length)
            }
        };
    }

    private string? GetWorkspaceRoot()
    {
        return _workspace.Info?.RootPath is { } root && Directory.Exists(root)
            ? root
            : _workspace.Info?.RootPath;
    }

    private static bool IsHLSLKeyword(string name)
    {
        return name.ToLowerInvariant() switch
        {
            "if" or "else" or "for" or "while" or "do" or "switch" or "case" or "default"
                or "return" or "break" or "continue" or "goto"
                or "struct" or "class" or "enum" or "union" or "namespace" or "cbuffer" or "tbuffer"
                or "const" or "static" or "extern" or "inline" or "volatile" or "register"
                or "void" or "bool" or "int" or "uint" or "float" or "half" or "fixed" or "double"
                or "true" or "false" or "null" or "NULL" or "nullptr"
                or "in" or "out" or "inout" or "uniform" or "varying"
                or "sampler" or "sampler1D" or "sampler2D" or "sampler3D" or "samplerCUBE"
                or "float2" or "float3" or "float4" or "float4x4"
                or "half2" or "half3" or "half4"
                or "fixed2" or "fixed3" or "fixed4"
                or "int2" or "int3" or "int4"
                or "uint2" or "uint3" or "uint4"
                or "bool2" or "bool3" or "bool4"
                or "double2" or "double3" or "double4"
                or "pass" or "subshader" or "shader" or "properties" or "fallback"
                or "cgprogram" or "endcg" or "hlslprogram" or "endhlsl"
                or "pragma"
                => true,
            _ => false
        };
    }
}