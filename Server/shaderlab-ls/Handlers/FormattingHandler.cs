using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using OmniSharp.Extensions.JsonRpc;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using ShaderlabLS.Management;
using Range = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;

namespace ShaderlabLS.Handlers;

/// <summary>
/// LSP Formatting handler — implements both textDocument/formatting and
/// textDocument/rangeFormatting using a brace-depth indent algorithm.
///
/// FMT.1–FMT.5
/// </summary>
public partial class FormattingHandler :
    IJsonRpcRequestHandler<DocumentFormattingParams, TextEditContainer>,
    IRegistration<DocumentFormattingRegistrationOptions, DocumentFormattingCapability>,
    IJsonRpcRequestHandler<DocumentRangeFormattingParams, TextEditContainer>,
    IRegistration<DocumentRangeFormattingRegistrationOptions, DocumentRangeFormattingCapability>
{
    private readonly ILogger<FormattingHandler> _logger;
    private readonly BufferService _bufferService;

    public FormattingHandler(
        ILogger<FormattingHandler> logger,
        BufferService bufferService)
    {
        _logger = logger;
        _bufferService = bufferService;
    }

    // ─── Registration ─────────────────────────────────────────────────

    DocumentFormattingRegistrationOptions IRegistration<DocumentFormattingRegistrationOptions, DocumentFormattingCapability>
        .GetRegistrationOptions(DocumentFormattingCapability capability, ClientCapabilities cc) => new();

    DocumentRangeFormattingRegistrationOptions IRegistration<DocumentRangeFormattingRegistrationOptions, DocumentRangeFormattingCapability>
        .GetRegistrationOptions(DocumentRangeFormattingCapability capability, ClientCapabilities cc) => new();

    // ─── FMT.1: Full document formatting ──────────────────────────────

    public Task<TextEditContainer> Handle(
        DocumentFormattingParams request,
        CancellationToken ct)
    {
        var uri = request.TextDocument.Uri;

        if (!_bufferService.TryGetValue(uri, out var buffer) || buffer is null)
            return Task.FromResult(new TextEditContainer());

        var text = buffer.GetText();
        var lines = text.Split('\n');
        var options = request.Options;

        var formatted = FormatLines(lines, options, 0, lines.Length);
        var newText = string.Join("\n", formatted) + (text.EndsWith('\n') ? "\n" : "");

        if (newText == text)
            return Task.FromResult(new TextEditContainer());

        var lastLine = lines.Length - 1;
        var edit = new TextEdit
        {
            Range = new Range(0, 0, lastLine, lines[lastLine].Length),
            NewText = newText
        };

        _logger.LogDebug("Formatting: full document for {Path}", uri.Path);
        return Task.FromResult(new TextEditContainer(edit));
    }

    // ─── FMT.1: Range formatting ──────────────────────────────────────

    public Task<TextEditContainer> Handle(
        DocumentRangeFormattingParams request,
        CancellationToken ct)
    {
        var uri = request.TextDocument.Uri;

        if (!_bufferService.TryGetValue(uri, out var buffer) || buffer is null)
            return Task.FromResult(new TextEditContainer());

        var text = buffer.GetText();
        var lines = text.Split('\n');
        var range = request.Range;
        var options = request.Options;

        int startLine = Math.Max(0, range.Start.Line);
        int endLine = Math.Min(lines.Length, range.End.Line + 1);

        // Include context before the range to compute correct base indent
        int contextStart = Math.Max(0, startLine - 1);
        var fullFormatted = FormatLines(lines, options, 0, lines.Length);
        var contextFormatted = FormatLines(lines, options, contextStart, endLine);

        // Extract only the range lines from the formatted result
        var rangeLines = fullFormatted.Skip(startLine).Take(endLine - startLine).ToArray();
        var newText = string.Join("\n", rangeLines);

        if (endLine < lines.Length || text.EndsWith('\n'))
            newText += "\n";

        var edit = new TextEdit
        {
            Range = new Range(startLine, 0,
                endLine - 1, lines[endLine - 1].Length),
            NewText = newText
        };

        _logger.LogDebug("Formatting: range {Start}-{End} for {Path}",
            startLine, endLine, uri.Path);
        return Task.FromResult(new TextEditContainer(edit));
    }

    // ─── FMT.2 + FMT.3: Brace indent algorithm ────────────────────────

    /// <summary>
    /// Format a range of lines using brace-depth indent.
    /// </summary>
    private static string[] FormatLines(
        string[] lines, FormattingOptions options, int startLine, int endLine)
    {
        var tabSize = options.TabSize;
        var insertSpaces = options.InsertSpaces;
        var indentChar = insertSpaces ? ' ' : '\t';
        var indentPerLevel = insertSpaces ? tabSize : 1;

        // First pass: compute indent levels for all lines
        var indentLevels = ComputeIndentLevels(lines, startLine, endLine);

        // Second pass: apply formatting
        var result = new string[lines.Length];
        Array.Copy(lines, result, lines.Length);

        for (int i = startLine; i < endLine; i++)
        {
            var rawLine = lines[i];
            var trimmed = rawLine.TrimStart();

            // FMT.2: Skip empty lines — keep as-is
            if (trimmed.Length == 0)
                continue;

            // FMT.2: Skip comment-only lines — keep as-is
            if (trimmed.StartsWith("//") || trimmed.StartsWith("/*"))
                continue;

            // FMT.3: ShaderLab keywords maintain current indent
            // (don't apply the computed indent for block-level keywords)
            bool isShaderLabKeyword = IsShaderLabBlockKeyword(trimmed);
            int level = indentLevels[i];

            // Build indent string
            string indent = new(indentChar, level * indentPerLevel);

            // FMT.4: Properties special formatting: _Name("Disp", Type) → _Name ("Disp", Type)
            string formattedLine = isShaderLabKeyword
                ? trimmed // don't re-indent block-level keywords
                : ApplyPropertiesSpacing(trimmed);

            result[i] = indent + formattedLine;
        }

        return result;
    }

    /// <summary>
    /// Compute the indent level for each line based on brace depth.
    /// Level increases after a line ending with '{', decreases before a line starting with '}'.
    /// ShaderLab block keywords (Pass, SubShader, etc.) inherit the current indent level.
    /// </summary>
    private static int[] ComputeIndentLevels(string[] lines, int startLine, int endLine)
    {
        var levels = new int[lines.Length];
        int currentLevel = 0;

        // Scan from the beginning to compute context for startLine
        for (int i = 0; i < endLine; i++)
        {
            var trimmed = lines[i].TrimStart();

            // FMT.2: Line starting with '}' → decrease level first
            if (trimmed.Length > 0 && trimmed[0] == '}' && !trimmed.StartsWith("/*"))
            {
                currentLevel = Math.Max(0, currentLevel - 1);
            }

            levels[i] = currentLevel;

            // Line ending with '{' (and not a comment) → increase level for next lines
            if (trimmed.Length > 0 && trimmed.EndsWith('{') &&
                !trimmed.StartsWith("//") && !trimmed.StartsWith("/*"))
            {
                currentLevel++;
            }
        }

        return levels;
    }

    // ─── FMT.4: Properties spacing ─────────────────────────────────────

    /// <summary>
    /// Normalize spacing in ShaderLab property declarations.
    /// _MainTex("Texture", 2D) → _MainTex ("Texture", 2D)
    /// </summary>
    private static string ApplyPropertiesSpacing(string line)
    {
        // Pattern: property name immediately followed by "(" → insert space
        // _Name(...) or _Name  (...)
        var match = PropertySpacingRegex().Match(line);
        if (match.Success && line.StartsWith('_') || char.IsLetter(match.Value[0]))
        {
            // Only apply to ShaderLab property lines (start with underscore)
            if (line.TrimStart().StartsWith('_'))
            {
                return PropertySpacingRegex().Replace(line.TrimStart(), "$1 ($2");
            }
        }

        return line.TrimStart();
    }

    [GeneratedRegex(@"^(\w+)\s*\(""", RegexOptions.Compiled)]
    private static partial Regex PropertySpacingRegex();

    // ─── FMT.3: ShaderLab keyword detection ────────────────────────────

    private static bool IsShaderLabBlockKeyword(string trimmed)
    {
        var lower = GetFirstWord(trimmed).ToLowerInvariant();
        return lower switch
        {
            "shader" or "properties" or "subshader" or "pass"
                or "cull" or "zwrite" or "ztest" or "blend" or "colormask"
                or "stencil" or "tags" or "lod" or "fallback" or "customeditor"
                or "cgprogram" or "endcg" or "hlslprogram" or "endhlsl"
                or "category" or "grabpass" or "usepass" or "offset" or "separatespecular"
                or "alphatest" or "fog" or "lighting" or "material" or "settexture"
                => true,
            _ => false
        };
    }

    private static string GetFirstWord(string text)
    {
        var span = text.AsSpan().TrimStart();
        int end = 0;
        while (end < span.Length && IsIdentChar(span[end]))
            end++;
        return end > 0 ? span[..end].ToString() : text;
    }

    private static bool IsIdentChar(char c) =>
        char.IsLetterOrDigit(c) || c == '_';
}