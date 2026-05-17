using MediatR;
using Microsoft.Extensions.Logging;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using ShaderlabLS.Management;
using ShaderlabLS.Models;
using ShaderlabLS.Parsers;
using ShaderlabLS.Services;
using ShaderlabVS;
using CompletionItem = OmniSharp.Extensions.LanguageServer.Protocol.Models.CompletionItem;
using CompletionItemKind = OmniSharp.Extensions.LanguageServer.Protocol.Models.CompletionItemKind;

namespace ShaderlabLS.Handlers;

/// <summary>
/// LSP Completion handler for ShaderLab/HLSL files.
/// Provides context-aware code completion: pragma directives, property types,
/// HLSL/Unity/URP built-in symbols, document symbols, with camelCase matching and sorting.
/// </summary>
public class CompletionHandler : CompletionHandlerBase
{
    private readonly ILogger<CompletionHandler> _logger;
    private readonly DataService _dataService;
    private readonly BufferService _bufferService;
    private readonly ISymbolIndexService _symbolIndex;
    private readonly DocumentSelector _documentSelector;
    private readonly Workspace _workspace;

    public CompletionHandler(
        ILogger<CompletionHandler> logger,
        DataService dataService,
        BufferService bufferService,
        ISymbolIndexService symbolIndex,
        DocumentSelector documentSelector,
        Workspace workspace)
    {
        _logger = logger;
        _dataService = dataService;
        _bufferService = bufferService;
        _symbolIndex = symbolIndex;
        _documentSelector = documentSelector;
        _workspace = workspace;
    }

    /// <summary>
    /// Register trigger characters and document selector via OmniSharp capabilities.
    /// Trigger on '.' for member access completion.
    /// </summary>
    protected override CompletionRegistrationOptions CreateRegistrationOptions(
        CompletionCapability capability,
        ClientCapabilities clientCapabilities) => new()
    {
        DocumentSelector = _documentSelector,
        TriggerCharacters = new Container<string>("."),
        ResolveProvider = false,
        AllCommitCharacters = new Container<string>(" ", ";", "(", ")", "{", "}", "[", "]", ",", ".", ":")
    };

    /// <summary>
    /// Completion item resolve handler (no-op for basic completions).
    /// Used by clients that request additional details for a selected item.
    /// </summary>
    public override Task<CompletionItem> Handle(
        CompletionItem request,
        CancellationToken cancellationToken)
    {
        return Task.FromResult(request);
    }

    /// <summary>
    /// Main completion entry point.
    /// </summary>
    public override Task<CompletionList> Handle(
        CompletionParams request,
        CancellationToken cancellationToken)
    {
        var uri = request.TextDocument.Uri;

        // Get document text from buffer
        if (!_bufferService.TryGetValue(uri, out var buffer) || buffer is null)
            return Task.FromResult(new CompletionList(isIncomplete: false));

        var text = buffer.GetText();
        var position = request.Position;
        var line = buffer.GetLine(position) ?? string.Empty;
        var lineOffset = GetLineOffset(text, position);

        // CP2.7: Skip completion in comments
        if (Utilities.IsCommentLine(line) ||
            Utilities.IsInBlockComment(text, lineOffset))
            return Task.FromResult(new CompletionList(isIncomplete: false));

        // CP2.2: Detect context
        var prefix = SymbolParser.GetCurrentWord(text, lineOffset);
        var context = DetectContext(text, line, position, uri);

        // CP2.3 + CP2.4 + CP2.5: Collect, score, and deduplicate candidates
        var filePath = Helpers.FromUri(uri);
        var options = new ServerOptions(); // Use defaults; Phase 2 will read from configuration

        var candidates = CollectCandidates(context, prefix, options, text, filePath);
        var sorted = ScoreAndDeduplicate(candidates, prefix, context);

        // CP2.6: Map to LSP CompletionItem list
        var items = sorted.Select(c => ToCompletionItem(c, position)).ToList();

        // INDEX.6: Add workspace symbol completions from SymbolIndex
        if (options.Completion.Word && _symbolIndex.IsReady)
        {
            var existingLabels = items.Select(i => i.Label).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var workspaceItems = CollectWorkspaceCompletions(prefix, existingLabels);
            items.AddRange(workspaceItems);
            items = items.OrderBy(i => i.SortText).ToList(); // re-sort after adding workspace items
        }

        _logger.LogDebug("Completion: {Count} items, context={Context}, prefix='{Prefix}'",
            items.Count, context, prefix);

        return Task.FromResult(new CompletionList(items, isIncomplete: false));
    }

    // ─── CP2.2: Context detection ───────────────────────────────────────

    /// <summary>
    /// Determine the completion context based on cursor position.
    /// </summary>
    private static CompletionContext DetectContext(
        string text, string line, Position position, DocumentUri uri)
    {
        // Check #pragma line
        if (SymbolParser.IsPragmaLine(line))
            return CompletionContext.PragmaLine;

        // Check #include line
        if (SymbolParser.IsIncludeLine(line))
            return CompletionContext.IncludeLine;

        // Check member access (dot completion)
        var filePath = Helpers.FromUri(uri);
        if (SymbolParser.IsInsideHlslBlock(text, GetLineOffset(text, position), filePath))
        {
            var (objName, _) = SymbolParser.GetMemberAccessObject(line, position.Character);
            if (objName is not null)
                return CompletionContext.MemberAccess;
        }

        // Check Properties block
        if (SymbolParser.IsInsideProperties(text, GetLineOffset(text, position)))
            return CompletionContext.PropertiesBlock;

        return CompletionContext.General;
    }

    // ─── CP2.3: Candidate collection ─────────────────────────────────────

    /// <summary>
    /// Collect completion candidates filtered by context and options.
    /// </summary>
    private List<CompletionCandidate> CollectCandidates(
        CompletionContext context,
        string prefix,
        ServerOptions options,
        string text,
        string filePath)
    {
        var candidates = new List<CompletionCandidate>();

        switch (context)
        {
            case CompletionContext.PragmaLine:
                CollectPragmaCandidates(candidates);
                break;

            case CompletionContext.IncludeLine:
                // Phase 2: dynamic include path completions
                break;

            case CompletionContext.PropertiesBlock:
                // Property types always available in Properties block
                CollectPropertyTypeCandidates(candidates);
                break;

            default:
                // General / MemberAccess: collect from all enabled sources
                if (options.Completion.Basic)
                {
                    CollectDataTypeCandidates(candidates);
                    CollectHlslFunctionCandidates(candidates);
                    CollectHlslKeywordCandidates(candidates);
                }

                if (options.Completion.Unity)
                {
                    CollectUnityFunctionCandidates(candidates);
                    CollectVariableCandidates(candidates);
                    CollectMacroCandidates(candidates);
                    CollectShaderLabKeywordCandidates(candidates);
                }

                if (options.Completion.Urp)
                {
                    CollectUrpFunctionCandidates(candidates);
                }

                // Document symbol fallback
                if (options.Completion.Word || candidates.Count == 0)
                {
                    CollectDocumentSymbols(candidates, text);
                }

                // Pragma and property types always available in General context
                CollectPragmaCandidates(candidates);
                CollectPropertyTypeCandidates(candidates);
                break;
        }

        return candidates;
    }

    private static void CollectPragmaCandidates(List<CompletionCandidate> list)
    {
        // Pragma directives are defined in pragma_keywords.json via DataService
        // Add common pragma tokens as completions
        foreach (var name in PragmaTokens)
        {
            list.Add(new CompletionCandidate
            {
                Label = name,
                Kind = 14, // Keyword
                Detail = "#pragma directive",
                Documentation = $"`#pragma {name}` directive"
            });
        }
    }

    private static void CollectPropertyTypeCandidates(List<CompletionCandidate> list)
    {
        foreach (var name in PropertyTypeTokens)
        {
            list.Add(new CompletionCandidate
            {
                Label = name,
                Kind = 7, // Property
                Detail = "Property Type",
                Documentation = $"ShaderLab property type: `{name}`"
            });
        }
    }

    private void CollectDataTypeCandidates(List<CompletionCandidate> list)
    {
        foreach (var dt in _dataService.GetAllDataTypes())
        {
            list.Add(new CompletionCandidate
            {
                Label = dt.Name,
                Kind = 22, // Struct
                Detail = $"(HLSL) {dt.Name}",
                Documentation = dt.Description
            });
        }
    }

    private void CollectHlslFunctionCandidates(List<CompletionCandidate> list)
    {
        foreach (var fn in _dataService.GetAllFunctions().Where(f => f.Category == "HLSL"))
            list.Add(FunctionToCandidate(fn));
    }

    private void CollectHlslKeywordCandidates(List<CompletionCandidate> list)
    {
        foreach (var kw in _dataService.GetAllKeywords().Where(k => k.Category != "ShaderLab"))
        {
            list.Add(new CompletionCandidate
            {
                Label = kw.Name,
                Kind = 14, // Keyword
                Detail = $"(HLSL {kw.KeywordType})",
                Documentation = kw.Description
            });
        }
    }

    private void CollectUnityFunctionCandidates(List<CompletionCandidate> list)
    {
        foreach (var fn in _dataService.GetAllFunctions().Where(f => f.Category == "Unity"))
            list.Add(FunctionToCandidate(fn));
    }

    private void CollectUrpFunctionCandidates(List<CompletionCandidate> list)
    {
        foreach (var fn in _dataService.GetAllFunctions().Where(f => f.Category == "URP"))
            list.Add(FunctionToCandidate(fn));
    }

    private void CollectVariableCandidates(List<CompletionCandidate> list)
    {
        foreach (var v in _dataService.GetAllVariables())
        {
            list.Add(new CompletionCandidate
            {
                Label = v.Name,
                Kind = 6, // Variable
                Detail = $"({v.Category}) {v.Type}",
                Documentation = v.Description
            });
        }
    }

    private void CollectMacroCandidates(List<CompletionCandidate> list)
    {
        foreach (var m in _dataService.GetAllMacros())
        {
            var doc = m.Description;
            if (!string.IsNullOrEmpty(m.Synopsis))
                doc += $"\n\n**用法**: `{m.Synopsis}`";

            list.Add(new CompletionCandidate
            {
                Label = m.Name,
                Kind = 21, // Constant
                Detail = $"(Macro) {m.Category}",
                Documentation = doc
            });
        }
    }

    private void CollectShaderLabKeywordCandidates(List<CompletionCandidate> list)
    {
        foreach (var kw in _dataService.GetAllKeywords().Where(k => k.Category == "ShaderLab"))
        {
            list.Add(new CompletionCandidate
            {
                Label = kw.Name,
                Kind = 14, // Keyword
                Detail = "(ShaderLab)",
                Documentation = kw.Description
            });
        }
    }

    private static void CollectDocumentSymbols(List<CompletionCandidate> list, string text)
    {
        var funcNames = SymbolParser.ScanFunctions(text);
        var varNames = SymbolParser.ScanVariables(text);
        var structNames = SymbolParser.ScanStructs(text);

        foreach (var name in funcNames)
        {
            list.Add(new CompletionCandidate
            {
                Label = name,
                Kind = 3, // Function
                Detail = "(document function)",
                Documentation = $"Function `{name}` defined in this document"
            });
        }

        foreach (var name in varNames)
        {
            list.Add(new CompletionCandidate
            {
                Label = name,
                Kind = 6, // Variable
                Detail = "(document variable)",
                Documentation = $"Variable `{name}` declared in this document"
            });
        }

        foreach (var name in structNames)
        {
            list.Add(new CompletionCandidate
            {
                Label = name,
                Kind = 22, // Struct
                Detail = "(document struct)",
                Documentation = $"Struct `{name}` defined in this document"
            });
        }
    }

    // ─── CP2.4 + CP2.5: Scoring and deduplication ───────────────────────

    /// <summary>
    /// Score all candidates, deduplicate by Label (keep highest score),
    /// then sort by SortScore (ascending = higher priority).
    /// </summary>
    private static List<CompletionCandidate> ScoreAndDeduplicate(
        List<CompletionCandidate> candidates,
        string prefix,
        CompletionContext context)
    {
        // Calculate scores
        foreach (var c in candidates)
            c.SortScore = CalculateMatchScore(c.Label, prefix);

        // Deduplicate: keep highest priority (lowest score) for each label
        var best = new Dictionary<string, CompletionCandidate>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in candidates)
        {
            if (!best.TryGetValue(c.Label, out var existing) || c.SortScore < existing.SortScore)
                best[c.Label] = c;
        }

        // Sort: ascending SortScore = higher priority
        return best.Values
            .OrderBy(c => c.SortScore)
            .ThenBy(c => c.Label, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Calculate match score (lower = higher priority).
    /// Score encoding: {priority}_{position/length}_{name}.
    /// Ported from VSCode plugin completionProvider.ts.
    /// </summary>
    private static int CalculateMatchScore(string name, string prefix)
    {
        if (prefix.Length == 0)
            return 50_0000 + Math.Min(name.Length, 9999); // 50 prefix + length

        var nameLower = name.ToLowerInvariant();
        var prefixLower = prefix.ToLowerInvariant();

        // 00: Exact match (case sensitive) — highest priority
        if (name == prefix)
            return Math.Min(name.Length, 9999);

        // 01: Exact match (case insensitive)
        if (nameLower == prefixLower)
            return 1_0000 + Math.Min(name.Length, 9999);

        // 10: Prefix match (case sensitive)
        if (name.StartsWith(prefix, StringComparison.Ordinal))
            return 10_0000 + Math.Min(name.Length, 9999);

        // 20: Prefix match (case insensitive)
        if (nameLower.StartsWith(prefixLower, StringComparison.Ordinal))
            return 20_0000 + Math.Min(name.Length, 9999);

        // 30: CamelCase match
        if (IsCamelCaseMatch(name, prefix))
            return 30_0000 + Math.Min(name.Length, 9999);

        // 40: Contains match (earlier = better)
        int index = nameLower.IndexOf(prefixLower, StringComparison.Ordinal);
        if (index >= 0)
            return 40_0000 + Math.Min(index, 9999);

        // 99: No match (should not reach here since we pre-filter)
        return 99_0000 + Math.Min(name.Length, 9999);
    }

    /// <summary>
    /// CamelCase matching: each character in prefix must match an uppercase
    /// character or a character immediately after underscore in name, in order.
    /// Example: "gmp" matches "GetMaterialParameter".
    /// </summary>
    private static bool IsCamelCaseMatch(string name, string prefix)
    {
        if (prefix.Length == 0) return false;

        int pi = 0;
        for (int ni = 0; ni < name.Length && pi < prefix.Length; ni++)
        {
            var nc = name[ni];
            var pc = prefix[pi];

            // Match if character equals AND it's uppercase or follows underscore
            if (char.ToLowerInvariant(nc) == char.ToLowerInvariant(pc))
            {
                if (ni == 0 || char.IsUpper(nc) || (ni > 0 && name[ni - 1] == '_'))
                {
                    pi++;
                }
            }
        }

        return pi == prefix.Length;
    }

    // ─── INDEX.6: Workspace symbol completions ──────────────────────────

    /// <summary>
    /// Build CompletionItems from the SymbolIndex for the given prefix.
    /// Workspace symbols are scored lower than built-in symbols
    /// (SortText starts with "60" prefix).
    /// Adds up to 100 candidates to avoid overwhelming the completion list.
    /// </summary>
    private List<CompletionItem> CollectWorkspaceCompletions(
        string prefix, HashSet<string> existingLabels)
    {
        var allNames = _symbolIndex.GetAllSymbolNames();
        var items = new List<CompletionItem>(Math.Min(100, allNames.Count));

        foreach (var name in allNames)
        {
            if (existingLabels.Contains(name)) continue;
            if (SymbolParser.IsKeyword(name)) continue;
            if (prefix.Length > 0 && name.Length > prefix.Length + 40) continue; // skip very long names

            // Skip names that are too short or purely numeric
            if (name.Length < 2) continue;

            var score = CalculateMatchScore(name, prefix);
            // Offset workspace symbol scores above built-in symbol range (50_0000)
            var sortScore = 50_0000 + score;

            items.Add(new CompletionItem
            {
                Label = name,
                Kind = CompletionItemKind.Text,
                SortText = sortScore.ToString("D8"),
                Detail = "(workspace)",
                InsertText = name
            });

            if (items.Count >= 100) break;
        }

        return items;
    }

    // ─── CP2.6: CompletionItem generation ────────────────────────────────

    /// <summary>
    /// Convert a CompletionCandidate to an LSP CompletionItem.
    /// </summary>
    private static CompletionItem ToCompletionItem(CompletionCandidate c, Position position)
    {
        var item = new CompletionItem
        {
            Label = c.Label,
            Kind = (CompletionItemKind)c.Kind,
            Detail = c.Detail,
            SortText = c.SortScore.ToString("D8"),
            InsertText = c.InsertText ?? c.Label,
            Documentation = !string.IsNullOrEmpty(c.Documentation)
                ? new StringOrMarkupContent(
                    new MarkupContent
                    {
                        Kind = MarkupKind.Markdown,
                        Value = c.Documentation
                    })
                : null
        };

        return item;
    }

    // ─── Helpers ─────────────────────────────────────────────────────────

    /// <summary>
    /// Get the int offset in the text from an LSP Position.
    /// </summary>
    private static int GetLineOffset(string text, Position position)
    {
        int offset = 0;
        for (int i = 0; i < position.Line && offset < text.Length; i++)
        {
            int next = text.IndexOf('\n', offset);
            if (next < 0) break;
            offset = next + 1;
        }
        return offset + position.Character;
    }

    private static CompletionCandidate FunctionToCandidate(FunctionInfo fn)
    {
        var detail = fn.Signatures.Length > 0 ? fn.Signatures[0] : fn.Name;
        var doc = fn.Description;
        if (fn.Signatures.Length > 1)
        {
            var overloads = string.Join("\n", fn.Signatures.Select(s => $"`{s}`"));
            doc += $"\n\n**重载**:\n{overloads}";
        }

        return new CompletionCandidate
        {
            Label = fn.Name,
            Kind = 3, // Function
            Detail = $"({fn.Category}) {detail}",
            Documentation = doc
        };
    }

    // ─── Static token data (installed directly for simplicity) ───────────

    private static readonly string[] PragmaTokens =
    [
        "vertex", "fragment", "geometry", "hull", "domain", "surface",
        "target", "multi_compile", "multi_compile_local",
        "shader_feature", "shader_feature_local",
        "multi_compile_fog", "multi_compile_instancing",
        "multi_compile_shadowcaster", "multi_compile_fwdbase",
        "multi_compile_fwdadd", "multi_compile_fwdadd_fullshadows",
        "only_renderers", "exclude_renderers",
        "enable_d3d11_debug_symbols", "instancing_options"
    ];

    private static readonly string[] PropertyTypeTokens =
    [
        "2D", "3D", "Cube", "CubeArray", "2DArray",
        "Color", "Vector", "Float", "Int", "Integer", "Range"
    ];
}