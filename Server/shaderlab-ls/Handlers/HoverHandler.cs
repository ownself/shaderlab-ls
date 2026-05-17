using MediatR;
using Microsoft.Extensions.Logging;
using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using ShaderlabLS.Management;
using ShaderlabLS.Models;
using ShaderlabLS.Parsers;
using ShaderlabLS.Services;
using ShaderlabVS;

namespace ShaderlabLS.Handlers;

/// <summary>
/// LSP Hover handler for ShaderLab/HLSL files.
/// Provides Markdown hover documentation via a multi-layer lookup strategy:
/// comment check → pragma → Unity built-in → URP built-in → HLSL built-in → document symbols.
/// </summary>
public class HoverHandler : HoverHandlerBase
{
    private readonly ILogger<HoverHandler> _logger;
    private readonly DataService _dataService;
    private readonly BufferService _bufferService;
    private readonly DocumentSelector _documentSelector;

    public HoverHandler(
        ILogger<HoverHandler> logger,
        DataService dataService,
        BufferService bufferService,
        DocumentSelector documentSelector)
    {
        _logger = logger;
        _dataService = dataService;
        _bufferService = bufferService;
        _documentSelector = documentSelector;
    }

    /// <summary>
    /// Register with document selector (no special trigger characters needed for hover).
    /// </summary>
    protected override HoverRegistrationOptions CreateRegistrationOptions(
        HoverCapability capability,
        ClientCapabilities clientCapabilities) => new()
    {
        DocumentSelector = _documentSelector
    };

    /// <summary>
    /// Main hover entry point. Returns Hover with Markdown documentation or null.
    /// </summary>
    public override Task<Hover?> Handle(
        HoverParams request,
        CancellationToken cancellationToken)
    {
        var uri = request.TextDocument.Uri;

        // Get document text
        if (!_bufferService.TryGetValue(uri, out var buffer) || buffer is null)
            return Task.FromResult<Hover?>(null);

        var text = buffer.GetText();
        var position = request.Position;
        var line = buffer.GetLine(position) ?? string.Empty;
        var lineOffset = GetLineOffset(text, position);

        // CP3.4: Skip hover in comments
        if (Utilities.IsCommentLine(line) ||
            Utilities.IsInBlockComment(text, lineOffset))
            return Task.FromResult<Hover?>(null);

        // Get the word under cursor
        var word = SymbolParser.GetCurrentWord(text, lineOffset);
        if (string.IsNullOrEmpty(word))
            return Task.FromResult<Hover?>(null);

        // CP3.2: Multi-layer lookup
        string? markdown = BuildHoverMarkdown(text, line, word, lineOffset);

        if (markdown is null)
            return Task.FromResult<Hover?>(null);

        _logger.LogDebug("Hover: word='{Word}'", word);

        return Task.FromResult<Hover?>(new Hover
        {
            Contents = new MarkedStringsOrMarkupContent(
                new MarkupContent
                {
                    Kind = MarkupKind.Markdown,
                    Value = markdown
                }),
            Range = GetWordRange(text, lineOffset, word)
        });
    }

    // ─── CP3.2: Multi-layer lookup ──────────────────────────────────────

    /// <summary>
    /// Build hover documentation through a priority-ordered lookup chain.
    /// Returns Markdown string or null if nothing found.
    /// </summary>
    private string? BuildHoverMarkdown(string text, string line, string word, int offset)
    {
        // Layer 2: #pragma line → pragma directive
        if (SymbolParser.IsPragmaLine(line))
        {
            var pragma = _dataService.LookupPragma(word);
            if (pragma is not null)
                return FormatPragmaHover(pragma);
        }

        // Layer 3: Unity built-in (functions → variables → macros)
        var unityFn = LookupFunctionByCategory(word, "Unity");
        if (unityFn is not null)
            return FormatFunctionHover(unityFn);

        var unityVar = _dataService.LookupVariable(word);
        if (unityVar is not null)
            return FormatVariableHover(unityVar);

        var unityMacro = _dataService.LookupMacro(word);
        if (unityMacro is not null)
            return FormatMacroHover(unityMacro);

        // Layer 4: URP built-in
        var urpFn = LookupFunctionByCategory(word, "URP");
        if (urpFn is not null)
            return FormatFunctionHover(urpFn);

        // Layer 5: HLSL built-in (functions → keywords → data types)
        var hlslFn = LookupFunctionByCategory(word, "HLSL");
        if (hlslFn is not null)
            return FormatFunctionHover(hlslFn);

        var keyword = _dataService.LookupKeyword(word);
        if (keyword is not null)
            return FormatKeywordHover(keyword);

        var dataType = _dataService.LookupDataType(word);
        if (dataType is not null)
            return FormatDataTypeHover(dataType);

        // Layer 6: Document symbols (fallback)
        var docHover = BuildDocumentSymbolHover(text, word);
        if (docHover is not null)
            return docHover;

        return null;
    }

    /// <summary>
    /// Look up a function by name and optional category filter.
    /// </summary>
    private FunctionInfo? LookupFunctionByCategory(string name, string category)
    {
        var fn = _dataService.LookupFunction(name);
        if (fn is not null && fn.Category == category)
            return fn;
        return null;
    }

    // ─── CP3.3: Markdown documentation formatting ───────────────────────

    /// <summary>
    /// Format a function's hover with category, signature, description, and overloads.
    /// </summary>
    private static string FormatFunctionHover(FunctionInfo fn)
    {
        var sb = new System.Text.StringBuilder();

        // Category badge
        sb.Append("*(").Append(fn.Category).Append(" Function)*");

        // Name
        sb.Append("  **").Append(fn.Name).Append("**\n\n");

        // Description
        if (!string.IsNullOrEmpty(fn.Description))
            sb.Append(fn.Description).Append("\n\n");

        // Signatures
        if (fn.Signatures.Length > 0)
        {
            if (fn.Signatures.Length == 1)
            {
                sb.Append("```hlsl\n").Append(fn.Signatures[0]).Append("\n```\n");
            }
            else
            {
                sb.Append("**重载** (").Append(fn.Signatures.Length).Append("):\n```hlsl\n");
                foreach (var sig in fn.Signatures)
                    sb.Append(sig).Append('\n');
                sb.Append("```\n");
            }
        }

        return sb.ToString().TrimEnd();
    }

    /// <summary>
    /// Format a variable's hover with type and description.
    /// </summary>
    private static string FormatVariableHover(VariableInfo v)
    {
        var sb = new System.Text.StringBuilder();

        sb.Append("*(").Append(v.Category).Append(")*  `")
          .Append(v.Type).Append("`  **").Append(v.Name).Append("**\n\n");

        if (!string.IsNullOrEmpty(v.Description))
            sb.Append(v.Description);

        return sb.ToString().TrimEnd();
    }

    /// <summary>
    /// Format a macro's hover with synopsis (usage) and description.
    /// </summary>
    private static string FormatMacroHover(MacroInfo m)
    {
        var sb = new System.Text.StringBuilder();

        sb.Append("*(").Append(m.Category).Append(" Macro)*  **")
          .Append(m.Name).Append("**\n\n");

        if (!string.IsNullOrEmpty(m.Description))
            sb.Append(m.Description).Append("\n\n");

        if (!string.IsNullOrEmpty(m.Synopsis))
            sb.Append("**用法**: `").Append(m.Synopsis).Append('`');

        return sb.ToString().TrimEnd();
    }

    /// <summary>
    /// Format a pragma directive hover.
    /// </summary>
    private static string FormatPragmaHover(PragmaInfo p)
    {
        var sb = new System.Text.StringBuilder();

        sb.Append("*Pragma Directive*  **`").Append(p.Name).Append("`**\n\n");

        if (!string.IsNullOrEmpty(p.Description))
            sb.Append(p.Description);

        return sb.ToString().TrimEnd();
    }

    /// <summary>
    /// Format a keyword hover with type and description.
    /// </summary>
    private static string FormatKeywordHover(KeywordInfo kw)
    {
        var sb = new System.Text.StringBuilder();

        sb.Append("*(").Append(kw.Category).Append(' ')
          .Append(kw.KeywordType).Append(" Keyword)*  **")
          .Append(kw.Name).Append("**\n\n");

        if (!string.IsNullOrEmpty(kw.Description))
            sb.Append(kw.Description);

        return sb.ToString().TrimEnd();
    }

    /// <summary>
    /// Format a data type hover.
    /// </summary>
    private static string FormatDataTypeHover(DataTypeInfo dt)
    {
        var sb = new System.Text.StringBuilder();

        sb.Append("*(").Append(dt.Category).Append(" Data Type)*  **")
          .Append(dt.Name).Append("**\n\n");

        if (!string.IsNullOrEmpty(dt.Description))
            sb.Append(dt.Description);

        return sb.ToString().TrimEnd();
    }

    // ─── Document symbol fallback ────────────────────────────────────────

    /// <summary>
    /// Try to identify the word as a document-level symbol (function, variable, struct).
    /// </summary>
    private static string? BuildDocumentSymbolHover(string text, string word)
    {
        // Scan document for function definitions
        var functions = SymbolParser.ScanFunctions(text);
        if (functions.Contains(word, StringComparer.OrdinalIgnoreCase))
            return $"*(Document Function)*  **{word}**\n\nFunction defined in this document.";

        // Scan for variable declarations
        var variables = SymbolParser.ScanVariables(text);
        if (variables.Contains(word, StringComparer.OrdinalIgnoreCase))
            return $"*(Document Variable)*  **{word}**\n\nVariable declared in this document.";

        // Scan for struct definitions
        var structs = SymbolParser.ScanStructs(text);
        if (structs.Contains(word, StringComparer.OrdinalIgnoreCase))
            return $"*(Document Struct)*  **{word}**\n\nStruct defined in this document.";

        return null;
    }

    // ─── Helpers ─────────────────────────────────────────────────────────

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
    /// Create a Range covering the word at the given offset.
    /// </summary>
    private static OmniSharp.Extensions.LanguageServer.Protocol.Models.Range GetWordRange(
        string text, int offset, string word)
    {
        // Find word start by scanning left from offset
        int start = offset;
        while (start > 0 && char.IsLetterOrDigit(text[start - 1]) || text[start - 1] == '_')
            start--;

        int end = start + word.Length;

        // Convert offset to line/column
        int line = 0;
        int col = 0;
        for (int i = 0; i < start; i++)
        {
            if (text[i] == '\n') { line++; col = 0; }
            else col++;
        }

        int startLine = line, startCol = col;

        for (int i = start; i < end && i < text.Length; i++)
        {
            if (text[i] == '\n') { line++; col = 0; }
            else col++;
        }

        return new OmniSharp.Extensions.LanguageServer.Protocol.Models.Range
        {
            Start = new Position(startLine, startCol),
            End = new Position(line, col)
        };
    }
}