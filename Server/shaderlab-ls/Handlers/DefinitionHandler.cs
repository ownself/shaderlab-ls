using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using ShaderlabLS.Management;
using ShaderlabLS.Parsers;
using ShaderlabLS.Services;
using ShaderlabVS;
using Location = OmniSharp.Extensions.LanguageServer.Protocol.Models.Location;
using Range = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;

namespace ShaderlabLS.Handlers;

/// <summary>
/// LSP Go-to-Definition handler (F12 / gd).
///
/// Five-layer lookup strategy, each layer falls back to the next:
///   Layer 0 — Comment detection: early exit if cursor is in a comment.
///   Layer 1 — Local lookup: function parameters → document symbols → regex var decl
///              within the same document buffer.
///   Layer 2 — Struct member: resolve foo.bar → find foo's type → jump to struct/cbuffer.
///   Layer 3a — SymbolIndex fast path: O(1) in-memory inverted index lookup.
///   Layer 3b — Workspace search: smart type inference + ISearchService cross-file search (fallback).
///
/// DEF.1–DEF.7 + INDEX.4
/// </summary>
public class DefinitionHandler : DefinitionHandlerBase
{
    private readonly ILogger<DefinitionHandler> _logger;
    private readonly BufferService _bufferService;
    private readonly ISearchService _searchService;
    private readonly ISymbolIndexService _symbolIndex;
    private readonly Workspace _workspace;
    private readonly DocumentSelector _documentSelector;

    // ─── Constructor ───────────────────────────────────────────────────

    public DefinitionHandler(
        ILogger<DefinitionHandler> logger,
        BufferService bufferService,
        ISearchService searchService,
        ISymbolIndexService symbolIndex,
        Workspace workspace,
        DocumentSelector documentSelector)
    {
        _logger = logger;
        _bufferService = bufferService;
        _searchService = searchService;
        _symbolIndex = symbolIndex;
        _workspace = workspace;
        _documentSelector = documentSelector;
    }

    /// <inheritdoc />
    protected override DefinitionRegistrationOptions CreateRegistrationOptions(
        DefinitionCapability capability,
        ClientCapabilities clientCapabilities) => new()
    {
        DocumentSelector = _documentSelector
    };

    /// <summary>
    /// Main entry point. Returns LocationOrLocationLinks or null.
    /// </summary>
    public override Task<LocationOrLocationLinks?> Handle(
        DefinitionParams request,
        CancellationToken cancellationToken)
    {
        return HandleAsync(request, cancellationToken);
    }

    private async Task<LocationOrLocationLinks?> HandleAsync(
        DefinitionParams request,
        CancellationToken ct)
    {
        var uri = request.TextDocument.Uri;

        if (!_bufferService.TryGetValue(uri, out var buffer) || buffer is null)
            return null;

        var text = buffer.GetText();
        var filePath = Helpers.FromUri(uri);
        var position = request.Position;
        var line = buffer.GetLine(position) ?? string.Empty;
        var offset = GetLineOffset(text, position);

        // ── DEF.2 Layer 0: Comment detection ────────────────────────────

        if (Utilities.IsCommentLine(line) ||
            Utilities.IsInBlockComment(text, offset))
        {
            _logger.LogDebug("Definition: cursor in comment, early exit");
            return null;
        }

        // Get the word under cursor
        var word = SymbolParser.GetCurrentWord(text, offset);
        if (string.IsNullOrEmpty(word))
            return null;

        _logger.LogDebug("Definition: word='{Word}' at {File}:{Line}:{Col}",
            word, filePath, position.Line, position.Character);

        // ── DEF.3 Layer 1: Local lookup ──────────────────────────────────

        var localResult = TryLocalLookup(text, filePath, word, offset);
        if (localResult != null)
        {
            _logger.LogDebug("Definition: found local definition for '{Word}'", word);
            return localResult;
        }

        // ── DEF.4 Layer 2: Struct member access ─────────────────────────

        var memberResult = TryStructMemberJump(text, filePath, line, position.Character);
        if (memberResult != null)
        {
            _logger.LogDebug("Definition: struct member jump for '{Word}'", word);
            return memberResult;
        }

        // ── INDEX.4 Layer 3a: SymbolIndex fast path ─────────────────────

        var indexResult = TrySymbolIndexLookup(text, line, word, filePath);
        if (indexResult != null)
        {
            _logger.LogDebug("Definition: symbol index hit for '{Word}'", word);
            return indexResult;
        }

        // ── DEF.5 Layer 3b: Workspace search fallback ────────────────────

        var workspaceResult = await TryWorkspaceSearch(
            text, line, word, filePath, uri, ct);

        if (workspaceResult != null)
        {
            _logger.LogDebug("Definition: workspace search found '{Word}'", word);
            return workspaceResult;
        }

        _logger.LogDebug("Definition: no definition found for '{Word}'", word);
        return null;
    }

    // ─── DEF.3 Layer 1: Local lookup within current document ───────────

    /// <summary>
    /// Look for the word in the current document: function params, document symbols, regex.
    /// Returns a LocationOrLocationLinks or null if not found locally.
    /// </summary>
    private static LocationOrLocationLinks? TryLocalLookup(
        string text, string filePath, string word, int offset)
    {
        var uri = Helpers.ToUri(filePath);

        // 1. Function parameters: look backwards for the nearest function definition
        var paramLocation = FindParameterDefinition(text, word, offset, uri);
        if (paramLocation != null)
            return new LocationOrLocationLinks(paramLocation);

        // 2. Document symbol scanning
        var symbolLocation = FindDocumentSymbol(text, word, uri);
        if (symbolLocation != null)
            return new LocationOrLocationLinks(symbolLocation);

        // 3. Regex variable declaration before cursor
        var varLocation = FindVariableDeclarationBefore(text, word, offset, uri);
        if (varLocation != null)
            return new LocationOrLocationLinks(varLocation);

        return null;
    }

    /// <summary>
    /// Search backwards from offset to find the nearest function definition,
    /// then check if word is one of its parameters.
    /// </summary>
    private static Location? FindParameterDefinition(
        string text, string word, int offset, DocumentUri uri)
    {
        // Function definition regex: type name(params)
        var fnRegex = new Regex(
            @"^\s*[\w]+(?:[<>,]\s*[\w]+)?\s+(\w+)\s*\(([^)]*)\)",
            RegexOptions.Compiled | RegexOptions.Multiline);

        // Find the last function definition before offset
        var matches = fnRegex.Matches(text);
        for (int i = matches.Count - 1; i >= 0; i--)
        {
            var m = matches[i];
            if (m.Index >= offset) continue; // after cursor, not relevant

            var paramList = m.Groups[2].Value;
            // Parse parameters: "float4 color, float3 normal, ..."
            var paramRegex = new Regex(@"\b(\w+)\s+(\w+)\b", RegexOptions.Compiled);
            var paramMatches = paramRegex.Matches(paramList);

            foreach (Match pm in paramMatches)
            {
                if (pm.Groups[2].Value.Equals(word, StringComparison.Ordinal))
                {
                    // Found! Return the location of the parameter
                    int paramIndexInFn = m.Index + m.Groups[1].Length + 1; // after func name + (
                    int paramCol = paramIndexInFn + pm.Index;
                    var pos = OffsetToPosition(text, paramIndexInFn + pm.Groups[1].Index); // type start
                    var wordPos = OffsetToPosition(text, paramIndexInFn + pm.Groups[2].Index);
                    return new Location
                    {
                        Uri = uri,
                        Range = new Range(
                            wordPos.Line, wordPos.Column,
                            wordPos.Line, wordPos.Column + word.Length)
                    };
                }
            }

            // Also check the function name itself (for jumping to function definitions)
            if (m.Groups[1].Value.Equals(word, StringComparison.Ordinal))
            {
                var pos = OffsetToPosition(text, m.Groups[1].Index);
                return new Location
                {
                    Uri = uri,
                    Range = new Range(pos.Line, pos.Column,
                        pos.Line, pos.Column + word.Length)
                };
            }
        }

        return null;
    }

    /// <summary>
    /// Check if word matches a document-level symbol (function, variable, struct).
    /// </summary>
    private static Location? FindDocumentSymbol(string text, string word, DocumentUri uri)
    {
        // Check functions
        var functions = SymbolParser.ScanFunctions(text);
        if (functions.Contains(word, StringComparer.OrdinalIgnoreCase))
        {
            var match = FindFirstRegexMatch(text, word, FunctionPatternRegex());
            if (match != null)
                return MakeLocation(uri, text, word, match);
        }

        // Check variables
        var variables = SymbolParser.ScanVariables(text);
        if (variables.Contains(word, StringComparer.OrdinalIgnoreCase))
        {
            var match = FindFirstRegexMatch(text, word, VariablePatternRegex());
            if (match != null)
                return MakeLocation(uri, text, word, match);
        }

        // Check structs
        var structs = SymbolParser.ScanStructs(text);
        if (structs.Contains(word, StringComparer.OrdinalIgnoreCase))
        {
            var match = FindFirstRegexMatch(text, word, StructPatternRegex());
            if (match != null)
                return MakeLocation(uri, text, word, match);
        }

        return null;
    }

    /// <summary>
    /// Search backwards from offset for a variable declaration matching word.
    /// Pattern: type varName [= ...]; or type varName;
    /// </summary>
    private static Location? FindVariableDeclarationBefore(
        string text, string word, int offset, DocumentUri uri)
    {
        // Build a regex that matches: [type] word [; =]
        var pattern = $@"\b\w+(?:[<>]\w+)?\s+({Regex.Escape(word)})\b\s*(?:[;=]|\[)";
        var regex = new Regex(pattern, RegexOptions.Compiled);

        // Find the closest match before offset
        Match? bestMatch = null;
        int bestDist = int.MaxValue;

        foreach (Match m in regex.Matches(text).Cast<Match>())
        {
            if (m.Index >= offset) continue; // only look before cursor
            int dist = offset - m.Index;
            if (dist < bestDist)
            {
                bestDist = dist;
                bestMatch = m;
            }
        }

        if (bestMatch != null)
            return MakeLocation(uri, text, word, bestMatch);

        return null;
    }

    // ─── DEF.4 Layer 2: Struct member type jump ────────────────────────

    /// <summary>
    /// Check if cursor is at foo.bar, resolve foo's type, jump to struct/cbuffer def.
    /// </summary>
    private LocationOrLocationLinks? TryStructMemberJump(
        string text, string filePath, string line, int column)
    {
        var (objName, _) = SymbolParser.GetMemberAccessObject(line, column);
        if (objName == null)
            return null;

        var uri = Helpers.ToUri(filePath);

        // Find the type of objName: struct, cbuffer, or variable type declaration
        // 1. Check if objName is directly a struct/cbuffer/tbuffer
        var structPattern = $@"\b(struct|cbuffer|tbuffer)\s+({Regex.Escape(objName)})\b";
        var structMatch = Regex.Match(text, structPattern, RegexOptions.Compiled);
        if (structMatch.Success)
        {
            return new LocationOrLocationLinks(
                MakeLocation(uri, text, objName, structMatch.Groups[2]));
        }

        // 2. Check if objName is a variable with a known struct type
        //    e.g., "appdata v;" where we look for "struct appdata"
        var varPattern = $@"\b(\w+)\s+({Regex.Escape(objName)})\b\s*[;=]";
        var varMatch = Regex.Match(text, varPattern, RegexOptions.Compiled);
        if (varMatch.Success)
        {
            var typeName = varMatch.Groups[1].Value;
            if (!IsHLSLBuiltinType(typeName))
            {
                // Look for struct/cbuffer with this type name
                var structOfType = FindStructInText(text, typeName);
                if (structOfType != null)
                {
                    return new LocationOrLocationLinks(
                        MakeLocation(uri, text, typeName, structOfType));
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Find a struct/cbuffer/tbuffer definition by name in text.
    /// </summary>
    private static GroupCollection? FindStructInText(string text, string typeName)
    {
        var pattern = $@"\b(struct|cbuffer|tbuffer)\s+({Regex.Escape(typeName)})\b";
        var match = Regex.Match(text, pattern, RegexOptions.Compiled);
        return match.Success ? match.Groups : null;
    }

    // ─── INDEX.4 Layer 3a: SymbolIndex fast path helpers ───────────────

    /// <summary>
    /// Look up the word in the in-memory symbol index (O(1) Dictionary lookup).
    /// If results exist, filters by unambiguous kind, sorts by current-file-first,
    /// and returns the best Location. Returns null when the index misses or is not ready.
    /// </summary>
    private LocationOrLocationLinks? TrySymbolIndexLookup(
        string text, string line, string word, string filePath)
    {
        if (!_symbolIndex.IsReady) return null;

        var results = _symbolIndex.FindSymbol(word);
        if (results.Count == 0) return null;

        // Determine the unambiguous kind from index results
        var kinds = results.Select(r => r.Kind).Distinct().ToList();
        Models.SymbolKind? targetKind = null;

        if (kinds.Count == 1)
        {
            // All results share the same kind — filter to that kind
            targetKind = kinds[0];
        }
        else
        {
            // Mixed kinds: infer from context
            var inferredKind = InferSymbolKind(text, word, line);
            if (inferredKind != null && kinds.Contains(inferredKind.Value))
                targetKind = inferredKind;
        }

        // Sort: current file first, same-name file next, alphabetical
        var sorted = SortSymbolIndexResults(results, filePath);

        // If we have a target kind, prefer results of that kind
        if (targetKind != null)
        {
            var kindMatch = sorted.FirstOrDefault(r => r.Kind == targetKind.Value);
            if (kindMatch != null)
                return SymbolLocationToDefinition(kindMatch, word);
        }

        // Fall back to first sorted result
        return SymbolLocationToDefinition(sorted[0], word);
    }

    /// <summary>
    /// Infer the likely SymbolKind from context clues in the source text.
    /// </summary>
    private static Models.SymbolKind? InferSymbolKind(string text, string word, string line)
    {
        // Word immediately followed by '(' → function
        int wordIdx = line.IndexOf(word, StringComparison.Ordinal);
        if (wordIdx >= 0)
        {
            int afterWord = wordIdx + word.Length;
            while (afterWord < line.Length && char.IsWhiteSpace(line[afterWord]))
                afterWord++;
            if (afterWord < line.Length && line[afterWord] == '(')
                return Models.SymbolKind.Function;
        }

        // ALL_CAPS → likely macro
        if (word.Length > 0 && word.All(c => char.IsUpper(c) || c == '_' || char.IsDigit(c)))
            return Models.SymbolKind.Macro;

        // Preceded by struct/cbuffer/tbuffer → struct
        var typePattern = $@"\b(struct|cbuffer|tbuffer)\s+{Regex.Escape(word)}\b";
        if (Regex.IsMatch(text, typePattern, RegexOptions.Compiled))
            return Models.SymbolKind.Struct;

        return null;
    }

    /// <summary>
    /// Sort SymbolLocation results:
    ///   1. Current file first
    ///   2. Same-named file next (MyShader.shader > Helper.cginc)
    ///   3. Alphabetically by file path, then by line
    /// </summary>
    private static List<Models.SymbolLocation> SortSymbolIndexResults(
        IReadOnlyList<Models.SymbolLocation> results, string currentFilePath)
    {
        var currentFileName = Path.GetFileNameWithoutExtension(currentFilePath);

        return results
            .OrderBy(loc =>
            {
                if (string.Equals(loc.FilePath, currentFilePath, StringComparison.OrdinalIgnoreCase))
                    return 0;
                var fileName = Path.GetFileNameWithoutExtension(loc.FilePath);
                if (string.Equals(fileName, currentFileName, StringComparison.OrdinalIgnoreCase))
                    return 1;
                return 2;
            })
            .ThenBy(loc => loc.FilePath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(loc => loc.Line)
            .ToList();
    }

    /// <summary>
    /// Convert a SymbolLocation from the index into an LSP LocationOrLocationLink.
    /// </summary>
    private static LocationOrLocationLinks? SymbolLocationToDefinition(
        Models.SymbolLocation loc, string word)
    {
        return new LocationOrLocationLinks(new Location
        {
            Uri = Helpers.ToUri(loc.FilePath),
            Range = new Range(loc.Line, loc.Column, loc.Line, loc.Column + word.Length)
        });
    }

    // ─── DEF.5 Layer 3b: Workspace search fallback ─────────────────────

    /// <summary>
    /// Smart type inference + ISearchService cross-file search.
    /// </summary>
    private async Task<LocationOrLocationLinks?> TryWorkspaceSearch(
        string text, string line, string word,
        string filePath, DocumentUri currentUri, CancellationToken ct)
    {
        var rootPath = GetWorkspaceRoot();
        if (rootPath == null) return null;

        // DEF.5: Smart type inference
        var symbolType = GuessSymbolType(text, word, line);

        // Build search patterns
        var patterns = BuildSearchPatterns(word, symbolType);

        // Search each pattern, stop at first match
        foreach (var (pattern, isRegex) in patterns)
        {
            var matches = await _searchService.SearchAsync(
                pattern, rootPath, useRegex: isRegex, ct);

            if (matches.Count == 0) continue;

            // DEF.6: Sort results — current file first, same-name file next, alphabetically
            var sorted = SortDefinitionResults(matches, filePath, word);

            if (sorted.Count > 0)
            {
                var best = sorted[0];
                int col = best.LineText.IndexOf(word, StringComparison.Ordinal);
                if (col < 0) col = best.Column;

                return new LocationOrLocationLinks(new LocationOrLocationLink(
                    new Location
                    {
                        Uri = Helpers.ToUri(best.FilePath),
                        Range = new Range(best.Line, col, best.Line, col + word.Length)
                    }));
            }
        }

        return null;
    }

    /// <summary>
    /// Guess the symbol type from context clues.
    /// </summary>
    private static SymbolClass GuessSymbolType(string text, string word, string line)
    {
        // Word immediately followed by '(' → function call
        int wordIdx = line.IndexOf(word, StringComparison.Ordinal);
        if (wordIdx >= 0)
        {
            int afterWord = wordIdx + word.Length;
            // Skip whitespace
            while (afterWord < line.Length && char.IsWhiteSpace(line[afterWord]))
                afterWord++;
            if (afterWord < line.Length && line[afterWord] == '(')
                return SymbolClass.Function;
        }

        // ALL_CAPS → likely a macro
        if (word.Length > 0 && word.All(c => char.IsUpper(c) || c == '_' || char.IsDigit(c)))
            return SymbolClass.Macro;

        // Preceded by struct/cbuffer/typedef in the text → type
        var typePrefixPattern = $@"\b(struct|cbuffer|tbuffer|typedef)\s+{Regex.Escape(word)}\b";
        if (Regex.IsMatch(text, typePrefixPattern, RegexOptions.Compiled))
            return SymbolClass.Type;

        return SymbolClass.Unknown;
    }

    private enum SymbolClass { Function, Macro, Type, Unknown }

    /// <summary>
    /// Build ordered search patterns based on inferred type.
    /// More specific patterns first, broader ones as fallback.
    /// </summary>
    private static List<(string Pattern, bool IsRegex)> BuildSearchPatterns(
        string word, SymbolClass symbolType)
    {
        var patterns = new List<(string, bool)>();

        switch (symbolType)
        {
            case SymbolClass.Function:
                // Function definition: returnType name(
                patterns.Add((@$"^\s*\w+\s+{Regex.Escape(word)}\s*\(", true));
                // Also try broader: \b{name}\b in case it's a forward declaration
                patterns.Add((@$"\b{Regex.Escape(word)}\b", true));
                break;

            case SymbolClass.Macro:
                patterns.Add((@$"#define\s+{Regex.Escape(word)}\b", true));
                patterns.Add((@$"\b{Regex.Escape(word)}\b", true));
                break;

            case SymbolClass.Type:
                patterns.Add((@$"\bstruct\s+{Regex.Escape(word)}\b", true));
                patterns.Add((@$"\bcbuffer\s+{Regex.Escape(word)}\b", true));
                patterns.Add((@$"\btbuffer\s+{Regex.Escape(word)}\b", true));
                break;

            default:
                // Unknown: try definition patterns in priority order
                patterns.Add((@$"^\s*\w+\s+{Regex.Escape(word)}\s*\(", true));
                patterns.Add((@$"\bstruct\s+{Regex.Escape(word)}\b", true));
                patterns.Add((@$"\bcbuffer\s+{Regex.Escape(word)}\b", true));
                patterns.Add((@$"\btbuffer\s+{Regex.Escape(word)}\b", true));
                patterns.Add((@$"#define\s+{Regex.Escape(word)}\b", true));
                patterns.Add((@$"\b{Regex.Escape(word)}\b", true)); // widest fallback
                break;
        }

        return patterns;
    }

    // ─── DEF.6: Result sorting ──────────────────────────────────────────

    /// <summary>
    /// Sort definition results:
    ///   1. Current file first
    ///   2. Same-named file next (e.g., MyShader.shader > Helper.cginc)
    ///   3. Alphabetically by file path
    /// </summary>
    private static List<SearchMatch> SortDefinitionResults(
        List<SearchMatch> matches, string currentFilePath, string word)
    {
        var currentFileName = Path.GetFileNameWithoutExtension(currentFilePath);
        var currentFileDir = Path.GetDirectoryName(currentFilePath) ?? "";

        return matches
            .OrderBy(m =>
            {
                // 0 = current file, 1 = same-name file, 2 = other
                if (string.Equals(m.FilePath, currentFilePath, StringComparison.OrdinalIgnoreCase))
                    return 0;
                var fileName = Path.GetFileNameWithoutExtension(m.FilePath);
                if (string.Equals(fileName, currentFileName, StringComparison.OrdinalIgnoreCase))
                    return 1;
                return 2;
            })
            .ThenBy(m => m.FilePath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(m => m.Line)
            .ToList();
    }

    // ─── Helpers ────────────────────────────────────────────────────────

    /// <summary>
    /// Convert an int offset into text to a (line, column) tuple.
    /// </summary>
    private static (int Line, int Column) OffsetToPosition(string text, int offset)
    {
        int line = 0, col = 0;
        for (int i = 0; i < offset && i < text.Length; i++)
        {
            if (text[i] == '\n') { line++; col = 0; }
            else col++;
        }
        return (line, col);
    }

    /// <summary>
    /// Get the int offset in text from an LSP Position.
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

    /// <summary>
    /// Create a Location from a regex match result, using the matched group for word positioning.
    /// </summary>
    private static Location? MakeLocation(DocumentUri uri, string text, string word, Match match)
    {
        return MakeLocation(uri, text, word, match.Groups[1]); // group 1 = the name capture
    }

    private static Location? MakeLocation(DocumentUri uri, string text, string word, Group group)
    {
        int startIdx = group.Index;
        var start = OffsetToPosition(text, startIdx);
        return new Location
        {
            Uri = uri,
            Range = new Range(start.Line, start.Column,
                start.Line, start.Column + group.Length)
        };
    }

    private static Location? MakeLocation(DocumentUri uri, string text, string word, GroupCollection groups)
    {
        return MakeLocation(uri, text, word, groups[0]);
    }

    /// <summary>
    /// Find the first regex match containing the given word in text.
    /// </summary>
    private static Match? FindFirstRegexMatch(string text, string word, Regex regex)
    {
        foreach (Match m in regex.Matches(text).Cast<Match>())
        {
            if (m.Value.Contains(word, StringComparison.OrdinalIgnoreCase))
                return m;
        }
        return null;
    }

    private string? GetWorkspaceRoot()
    {
        return _workspace.Info?.RootPath is { } root && Directory.Exists(root)
            ? root
            : _workspace.Info?.RootPath;
    }

    private static bool IsHLSLBuiltinType(string name)
    {
        return name.ToLowerInvariant() switch
        {
            "float" or "float2" or "float3" or "float4" or "float4x4"
                or "half" or "half2" or "half3" or "half4"
                or "fixed" or "fixed2" or "fixed3" or "fixed4"
                or "int" or "int2" or "int3" or "int4"
                or "uint" or "uint2" or "uint3" or "uint4"
                or "bool" or "bool2" or "bool3" or "bool4"
                or "double" or "double2" or "double3" or "double4"
                or "sampler" or "sampler1D" or "sampler2D" or "sampler3D" or "samplerCUBE"
                or "SamplerState" or "Texture2D" or "Texture2DArray"
                or "Texture3D" or "TextureCube" or "TextureCubeArray"
                or "void"
                => true,
            _ => false
        };
    }

    // ─── Cached regex for document symbol position lookup ──────────────

    private static readonly Regex FunctionPatternRegexInstance = new(
        @"^\s*([\w]+(?:[<>,]\s*[\w]+)?)\s+(\w+)\s*\(",
        RegexOptions.Compiled | RegexOptions.Multiline);

    private static readonly Regex VariablePatternRegexInstance = new(
        @"\b([\w]+(?:[<>,]\s*[\w]+)?)\s+(\w+)\s*[;=]",
        RegexOptions.Compiled);

    private static readonly Regex StructPatternRegexInstance = new(
        @"\bstruct\s+(\w+)",
        RegexOptions.Compiled);

    private static Regex FunctionPatternRegex() => FunctionPatternRegexInstance;
    private static Regex VariablePatternRegex() => VariablePatternRegexInstance;
    private static Regex StructPatternRegex() => StructPatternRegexInstance;
}