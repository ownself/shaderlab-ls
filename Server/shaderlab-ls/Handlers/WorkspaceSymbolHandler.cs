using System.Text.RegularExpressions;
using MediatR;
using Microsoft.Extensions.Logging;
using OmniSharp.Extensions.JsonRpc;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using OmniSharp.Extensions.LanguageServer.Protocol.Workspace;
using ShaderlabLS.Management;
using ShaderlabLS.Models;
using ShaderlabLS.Services;
using Range = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;
using LspSymbolKind = OmniSharp.Extensions.LanguageServer.Protocol.Models.SymbolKind;

namespace ShaderlabLS.Handlers;

/// <summary>
/// LSP WorkspaceSymbol handler — global fuzzy symbol search (like Ctrl+T / Telescope).
///
/// Strategy (INDEX.5):
///   1. Empty query → return empty.
///   2. SymbolIndex ready → GetAllSymbols() + FuzzyMatcher (in-memory, &lt;10ms).
///   3. SymbolIndex not ready → fallback to parallel ISearchService search (rg).
///
/// LRU cache removed: SymbolIndex already holds all symbols in memory,
/// making a per-query cache redundant.
///
/// WSSYM.1–WSSYM.5 + INDEX.5
/// </summary>
public class WorkspaceSymbolHandler :
    IJsonRpcRequestHandler<WorkspaceSymbolParams, Container<SymbolInformation>>,
    IRegistration<WorkspaceSymbolRegistrationOptions, WorkspaceSymbolCapability>
{
    private readonly ILogger<WorkspaceSymbolHandler> _logger;
    private readonly ISearchService _searchService;
    private readonly ISymbolIndexService _symbolIndex;
    private readonly Workspace _workspace;

    private const int MaxResults = 50;

    // ─── Regex patterns for extracting names from matched lines (fallback path only) ──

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
        ISymbolIndexService symbolIndex,
        Workspace workspace)
    {
        _logger = logger;
        _searchService = searchService;
        _symbolIndex = symbolIndex;
        _workspace = workspace;
    }

    /// <inheritdoc />
    public WorkspaceSymbolRegistrationOptions GetRegistrationOptions(
        WorkspaceSymbolCapability capability,
        ClientCapabilities clientCapabilities) => new();

    /// <summary>
    /// Main entry point. Returns flat list of SymbolInformation for matching symbols.
    /// Primary path: SymbolIndex.GetAllSymbols() + FuzzyMatcher (&lt;10ms).
    /// Fallback path: parallel SearchService (rg) for 3 symbol types.
    /// </summary>
    public async Task<Container<SymbolInformation>> Handle(
        WorkspaceSymbolParams request,
        CancellationToken cancellationToken)
    {
        var query = request.Query?.Trim() ?? string.Empty;

        // WSSYM.2: Skip empty queries
        if (string.IsNullOrEmpty(query))
        {
            _logger.LogDebug("WorkspaceSymbol: empty query, returning empty");
            return new Container<SymbolInformation>();
        }

        _logger.LogDebug("WorkspaceSymbol: query='{Query}'", query);

        // INDEX.5: Prefer in-memory SymbolIndex when ready
        if (_symbolIndex.IsReady)
        {
            var results = SearchFromIndex(query);
            _logger.LogDebug("WorkspaceSymbol: {Count} results from index for '{Query}'",
                results.Count, query);
            return new Container<SymbolInformation>(results);
        }

        // Fallback: parallel SearchService (rg) when index is not ready
        var rootPath = GetWorkspaceRoot();
        if (rootPath == null)
        {
            _logger.LogWarning("WorkspaceSymbol: no workspace root available");
            return new Container<SymbolInformation>();
        }

        _logger.LogDebug("WorkspaceSymbol: index not ready, falling back to SearchService");

        var allSymbols = await SearchAllSymbolsAsync(query, rootPath, cancellationToken);

        var result = FuzzyMatcher.MatchAndSort(query, allSymbols, s => s.Name).Take(MaxResults).ToList();

        _logger.LogDebug("WorkspaceSymbol: {Count} results from fallback for '{Query}'",
            result.Count, query);

        return new Container<SymbolInformation>(result);
    }

    // ─── INDEX.5.2: SymbolIndex fast path ──────────────────────────────

    /// <summary>
    /// Search all indexed symbols using FuzzyMatcher over the full index snapshot.
    /// Deduplicates by (name, kind) and limits to MaxResults.
    /// </summary>
    private List<SymbolInformation> SearchFromIndex(string query)
    {
        var allSymbols = _symbolIndex.GetAllSymbols();
        var candidates = new List<SymbolInformation>(allSymbols.Count);

        foreach (var (name, locations) in allSymbols)
        {
            if (locations.Count == 0) continue;

            var loc = locations[0]; // take first location for display
            var lspKind = MapToLspKind(loc.Kind);
            candidates.Add(new SymbolInformation
            {
                Name = name,
                Kind = lspKind,
                Location = new Location
                {
                    Uri = Helpers.ToUri(loc.FilePath),
                    Range = new Range(loc.Line, loc.Column,
                        loc.Line, loc.Column + name.Length)
                }
            });
        }

        // Deduplicate by (name, kind)
        var deduped = DeduplicateByNameAndKind(candidates);

        // FuzzyMatcher.MatchAndSort already sorts by score descending
        return FuzzyMatcher.MatchAndSort(query, deduped, s => s.Name)
            .Take(MaxResults)
            .ToList();
    }

    // ─── Fallback: parallel SearchService search (original logic) ──────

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
                    allSymbols.Add(CreateSymbol(name, LspSymbolKind.Function,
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
                    allSymbols.Add(CreateSymbol(name, LspSymbolKind.Struct,
                        match.FilePath, match.Line, match.LineText, name));
            }
        }

        foreach (var match in shaderMatches)
        {
            var shMatch = ShaderNameRegex.Match(match.LineText);
            if (shMatch.Success)
            {
                var name = shMatch.Groups[1].Value;
                allSymbols.Add(CreateSymbol($"Shader \"{name}\"", LspSymbolKind.Module,
                    match.FilePath, match.Line, match.LineText, name));
            }
        }

        return DeduplicateByNameAndKind(allSymbols);
    }

    // ─── Deduplication ─────────────────────────────────────────────────

    private static List<SymbolInformation> DeduplicateByNameAndKind(
        List<SymbolInformation> symbols)
    {
        var seen = new HashSet<(string Name, LspSymbolKind Kind)>();
        var result = new List<SymbolInformation>();

        foreach (var sym in symbols)
        {
            if (seen.Add((sym.Name, sym.Kind)))
                result.Add(sym);
        }

        return result;
    }

    // ─── Helpers ────────────────────────────────────────────────────────

    /// <summary>
    /// Map our internal SymbolKind to LSP SymbolKind.
    /// </summary>
    private static LspSymbolKind MapToLspKind(Models.SymbolKind kind) => kind switch
    {
        Models.SymbolKind.Function => LspSymbolKind.Function,
        Models.SymbolKind.Macro => LspSymbolKind.Constant,
        Models.SymbolKind.Struct => LspSymbolKind.Struct,
        Models.SymbolKind.Variable => LspSymbolKind.Variable,
        Models.SymbolKind.Shader => LspSymbolKind.Module,
        Models.SymbolKind.Property => LspSymbolKind.Property,
        _ => LspSymbolKind.Object
    };

    private static SymbolInformation CreateSymbol(
        string name, LspSymbolKind kind,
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