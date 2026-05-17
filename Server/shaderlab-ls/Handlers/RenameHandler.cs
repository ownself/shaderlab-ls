using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using OmniSharp.Extensions.JsonRpc;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using ShaderlabLS.Management;
using ShaderlabLS.Parsers;
using ShaderlabLS.Services;
using ShaderlabVS;
using Range = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;

namespace ShaderlabLS.Handlers;

/// <summary>
/// LSP Rename handler — implements both textDocument/prepareRename and
/// textDocument/rename in a single class.
///
/// Two-stage flow:
///   1. prepareRename — validate the symbol is renameable (not a keyword,
///      not a built-in, not in a comment). Returns range + placeholder.
///   2. rename — determine symbol type (Macro/Struct/Function/Variable),
///      search all references with type-specific patterns via ISearchService,
///      build a WorkspaceEdit.
///
/// RNM.1–RNM.6
/// </summary>
public class RenameHandler :
    PrepareRenameHandlerBase,
    IJsonRpcRequestHandler<RenameParams, WorkspaceEdit>,
    IRegistration<RenameRegistrationOptions, RenameCapability>
{
    private readonly ILogger<RenameHandler> _logger;
    private readonly ISearchService _searchService;
    private readonly BufferService _bufferService;
    private readonly DataService _dataService;
    private readonly Workspace _workspace;

    public RenameHandler(
        ILogger<RenameHandler> logger,
        ISearchService searchService,
        BufferService bufferService,
        DataService dataService,
        Workspace workspace)
    {
        _logger = logger;
        _searchService = searchService;
        _bufferService = bufferService;
        _dataService = dataService;
        _workspace = workspace;
    }

    // ─── PrepareRename registration (uses base class) ─────────────────

    protected override RenameRegistrationOptions CreateRegistrationOptions(
        RenameCapability capability,
        ClientCapabilities clientCapabilities) => new()
    {
        PrepareProvider = true // enables textDocument/prepareRename
    };

    RenameRegistrationOptions IRegistration<RenameRegistrationOptions, RenameCapability>
        .GetRegistrationOptions(RenameCapability capability, ClientCapabilities clientCapabilities)
        => CreateRegistrationOptions(capability, clientCapabilities);

    // ─── RNM.2: PrepareRename ──────────────────────────────────────────

    /// <summary>
    /// Validate the symbol under cursor is renameable.
    /// Rejects: keywords, built-in functions, comments.
    /// </summary>
    public override Task<RangeOrPlaceholderRange?> Handle(
        PrepareRenameParams request,
        CancellationToken cancellationToken)
    {
        var uri = request.TextDocument.Uri;

        if (!_bufferService.TryGetValue(uri, out var buffer) || buffer is null)
            return Task.FromResult<RangeOrPlaceholderRange?>(null);

        var text = buffer.GetText();
        var position = request.Position;
        var line = buffer.GetLine(position) ?? string.Empty;
        var offset = GetLineOffset(text, position);

        // Reject comments
        if (Utilities.IsCommentLine(line) ||
            Utilities.IsInBlockComment(text, offset))
            return Task.FromResult<RangeOrPlaceholderRange?>(null);

        // Get the word
        var word = SymbolParser.GetCurrentWord(text, offset);
        if (string.IsNullOrEmpty(word))
            return Task.FromResult<RangeOrPlaceholderRange?>(null);

        // Reject HLSL/ShaderLab keywords
        if (IsHLSLKeyword(word) || IsShaderLabBlockKeyword(word))
            return Task.FromResult<RangeOrPlaceholderRange?>(null);

        // Reject built-in functions (Unity / HLSL / URP)
        if (_dataService.LookupFunction(word) != null)
            return Task.FromResult<RangeOrPlaceholderRange?>(null);

        // Find the word range
        int wordStart = offset;
        while (wordStart > 0 && IsIdentChar(text[wordStart - 1]))
            wordStart--;
        var pos = OffsetToPosition(text, wordStart);

        return Task.FromResult<RangeOrPlaceholderRange?>(new RangeOrPlaceholderRange(
            new PlaceholderRange
            {
                Range = new Range(pos.Line, pos.Column,
                    pos.Line, pos.Column + word.Length),
                Placeholder = word
            }));
    }

    // ─── RNM.3 + RNM.4 + RNM.5: HandleRename ─────────────────────────

    /// <summary>
    /// Execute the rename: determine symbol type, search all references,
    /// build a WorkspaceEdit.
    /// </summary>
    public async Task<WorkspaceEdit> Handle(
        RenameParams request,
        CancellationToken cancellationToken)
    {
        var uri = request.TextDocument.Uri;
        var newName = request.NewName;

        if (!_bufferService.TryGetValue(uri, out var buffer) || buffer is null)
            return new WorkspaceEdit();

        var text = buffer.GetText();
        var filePath = Helpers.FromUri(uri);
        var position = request.Position;
        var line = buffer.GetLine(position) ?? string.Empty;
        var offset = GetLineOffset(text, position);

        var word = SymbolParser.GetCurrentWord(text, offset);
        if (string.IsNullOrEmpty(word))
            return new WorkspaceEdit();

        var rootPath = GetWorkspaceRoot();
        if (rootPath == null)
            return new WorkspaceEdit();

        // RNM.3: Determine symbol type
        var symbolType = DetermineSymbolType(line, word);

        // RNM.4: Search by type-specific pattern
        var pattern = BuildRenameSearchPattern(word, symbolType);
        var matches = await _searchService.SearchAsync(
            pattern, rootPath, useRegex: true, cancellationToken);

        // Deduplicate + build edits by file
        var seen = new HashSet<string>();
        var editsByFile = new Dictionary<DocumentUri, List<TextEdit>>();

        foreach (var match in matches)
        {
            var key = $"{match.FilePath}:{match.Line}:{match.Column}";
            if (!seen.Add(key)) continue;

            int col = match.LineText.IndexOf(word, StringComparison.Ordinal);
            if (col < 0) col = match.Column;

            var docUri = Helpers.ToUri(match.FilePath);
            if (!editsByFile.TryGetValue(docUri, out var edits))
            {
                edits = [];
                editsByFile[docUri] = edits;
            }

            edits.Add(new TextEdit
            {
                Range = new Range(match.Line, col, match.Line, col + word.Length),
                NewText = newName
            });
        }

        // RNM.5: Build WorkspaceEdit
        _logger.LogInformation(
            "Rename: '{Old}' → '{New}' ({Type}), {Count} occurrences in {FileCount} files",
            word, newName, symbolType, seen.Count, editsByFile.Count);

        return new WorkspaceEdit
        {
            Changes = editsByFile.ToDictionary(
                kvp => kvp.Key,
                kvp => (IEnumerable<TextEdit>)kvp.Value)
        };
    }

    // ─── RNM.3: Symbol type inference ─────────────────────────────────

    private enum SymbolClass { Macro, Struct, Function, Variable }

    private static SymbolClass DetermineSymbolType(string line, string word)
    {
        if (Regex.IsMatch(line, @"^\s*#\s*define\s"))
            return SymbolClass.Macro;

        if (Regex.IsMatch(line, $@"^\s*(struct|cbuffer|tbuffer)\s+{Regex.Escape(word)}\b"))
            return SymbolClass.Struct;

        if (Regex.IsMatch(line, $@"\b{Regex.Escape(word)}\s*\("))
            return SymbolClass.Function;

        return SymbolClass.Variable;
    }

    // ─── RNM.4: Search pattern by type ─────────────────────────────────

    private static string BuildRenameSearchPattern(string word, SymbolClass type)
    {
        var escaped = Regex.Escape(word);

        return type switch
        {
            SymbolClass.Macro => $@"\b{escaped}\b",
            SymbolClass.Function => $@"\b{escaped}\s*\(",
            SymbolClass.Struct => $@"\b{escaped}\b",
            _ => $@"\b{escaped}\b"
        };
    }

    // ─── Helpers ──────────────────────────────────────────────────────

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

    private static bool IsIdentChar(char c) =>
        char.IsLetterOrDigit(c) || c == '_';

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
                or "half2" or "half3" or "half4" or "fixed2" or "fixed3" or "fixed4"
                or "int2" or "int3" or "int4" or "uint2" or "uint3" or "uint4"
                or "bool2" or "bool3" or "bool4" or "double2" or "double3" or "double4"
                => true,
            _ => false
        };
    }

    private static bool IsShaderLabBlockKeyword(string name)
    {
        return name.ToLowerInvariant() switch
        {
            "shader" or "properties" or "subshader" or "pass"
                or "cgprogram" or "endcg" or "hlslprogram" or "endhlsl"
                or "fallback" or "customeditor" or "category"
                or "lod" or "cull" or "zwrite" or "ztest" or "blend" or "colormask" or "stencil"
                or "tags" or "pragma"
                => true,
            _ => false
        };
    }
}