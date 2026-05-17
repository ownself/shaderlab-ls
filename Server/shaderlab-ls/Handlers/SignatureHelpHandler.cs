using MediatR;
using Microsoft.Extensions.Logging;
using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using ShaderlabLS.Services;
using ShaderlabVS;

namespace ShaderlabLS.Handlers;

/// <summary>
/// LSP SignatureHelp handler for ShaderLab/HLSL files.
/// Triggered by '(' and ',' to show function overload signatures
/// with active parameter highlighting.
/// </summary>
public class SignatureHelpHandler : SignatureHelpHandlerBase
{
    private readonly ILogger<SignatureHelpHandler> _logger;
    private readonly DataService _dataService;
    private readonly BufferService _bufferService;
    private readonly DocumentSelector _documentSelector;

    public SignatureHelpHandler(
        ILogger<SignatureHelpHandler> logger,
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
    /// Register trigger characters '(' and ',' with the document selector.
    /// </summary>
    protected override SignatureHelpRegistrationOptions CreateRegistrationOptions(
        SignatureHelpCapability capability,
        ClientCapabilities clientCapabilities) => new()
    {
        DocumentSelector = _documentSelector,
        TriggerCharacters = new Container<string>("(", ",")
    };

    /// <summary>
    /// Main signature help entry point.
    /// </summary>
    public override Task<SignatureHelp?> Handle(
        SignatureHelpParams request,
        CancellationToken cancellationToken)
    {
        var uri = request.TextDocument.Uri;

        if (!_bufferService.TryGetValue(uri, out var buffer) || buffer is null)
            return Task.FromResult<SignatureHelp?>(null);

        var text = buffer.GetText();
        var position = request.Position;
        var line = buffer.GetLine(position) ?? string.Empty;
        var lineOffset = GetLineOffset(text, position);

        // Skip in comments
        if (Utilities.IsCommentLine(line) ||
            Utilities.IsInBlockComment(text, lineOffset))
            return Task.FromResult<SignatureHelp?>(null);

        // CP4.2 + CP4.3: Detect function call context
        var context = ParseFunctionCallContext(text, lineOffset);
        if (context is null)
            return Task.FromResult<SignatureHelp?>(null);

        // CP4.4: Look up function and get overload signatures
        var fn = _dataService.LookupFunction(context.Value.FunctionName);
        if (fn is null || fn.Signatures.Length == 0)
            return Task.FromResult<SignatureHelp?>(null);

        // CP4.5: Build SignatureHelp response
        var signatures = fn.Signatures
            .Select((sig, i) => BuildSignatureInformation(sig, i))
            .ToList();

        _logger.LogDebug("SignatureHelp: '{Name}' param={Param} overloads={Count}",
            context.Value.FunctionName, context.Value.ActiveParameter, signatures.Count);

        return Task.FromResult<SignatureHelp?>(new SignatureHelp
        {
            Signatures = signatures,
            ActiveSignature = 0,
            ActiveParameter = context.Value.ActiveParameter
        });
    }

    // ─── CP4.2 + CP4.3: Function call context parsing ───────────────────

    /// <summary>
    /// Parse the function call context around the cursor:
    /// find the function name and current parameter index.
    /// Returns null if the cursor is not inside a function call.
    /// </summary>
    private static FunctionCallContext? ParseFunctionCallContext(string text, int offset)
    {
        if (offset < 0 || offset >= text.Length) return null;

        // Step 1: Find the opening '(' that matches the current position
        int openParen = FindMatchingOpenParen(text, offset);
        if (openParen < 0) return null;

        // Step 2: Read the function name before '('
        string? fnName = ReadIdentBackward(text, openParen);
        if (string.IsNullOrEmpty(fnName)) return null;

        // Step 3: Count parameters from '(' to cursor
        int activeParam = CountParameters(text, openParen, offset);

        return new FunctionCallContext(fnName, activeParam);
    }

    /// <summary>
    /// Find the index of the '(' that opens the current argument list.
    /// Scans backward from offset, tracking parentheses depth.
    /// Skips string literals to avoid false matches.
    /// </summary>
    private static int FindMatchingOpenParen(string text, int offset)
    {
        int depth = 0;
        bool inString = false;
        char stringChar = '"';

        for (int i = offset - 1; i >= 0; i--)
        {
            char c = text[i];

            // Handle string literals
            if ((c == '"' || c == '\'') && (i == 0 || text[i - 1] != '\\'))
            {
                if (inString && c == stringChar)
                    inString = false;
                else if (!inString)
                {
                    inString = true;
                    stringChar = c;
                }
                continue;
            }
            if (inString) continue;

            // Track parentheses
            if (c == ')') depth++;
            else if (c == '(')
            {
                if (depth == 0) return i;
                depth--;
            }
        }

        return -1;
    }

    /// <summary>
    /// Read an identifier backwards from just before the given position.
    /// Skips whitespace between the '(' and the identifier.
    /// </summary>
    private static string? ReadIdentBackward(string text, int openParen)
    {
        // Skip whitespace before '('
        int end = openParen - 1;
        while (end >= 0 && char.IsWhiteSpace(text[end]))
            end--;

        if (end < 0) return null;

        // Read identifier backwards
        int start = end;
        while (start >= 0 && IsIdentChar(text[start]))
            start--;
        start++; // move past the non-identifier char

        int len = end - start + 1;
        if (len <= 0) return null;

        return text.Substring(start, len);
    }

    /// <summary>
    /// Count parameters from openParen to cursorOffset at depth 1 only.
    /// Each comma at depth 1 increments the parameter index.
    /// Skips string literals and nested parentheses.
    /// </summary>
    private static int CountParameters(string text, int openParen, int cursorOffset)
    {
        int depth = 0;
        int paramCount = 0;
        bool inString = false;
        char stringChar = '"';

        for (int i = openParen + 1; i < cursorOffset && i < text.Length; i++)
        {
            char c = text[i];

            // Handle string literals
            if ((c == '"' || c == '\'') && (i == 0 || text[i - 1] != '\\'))
            {
                if (inString && c == stringChar)
                    inString = false;
                else if (!inString)
                {
                    inString = true;
                    stringChar = c;
                }
                continue;
            }
            if (inString) continue;

            // Track depth
            if (c == '(') depth++;
            else if (c == ')')
            {
                if (depth > 0) depth--;
                else break; // hit unmatched ')', stop
            }
            else if (c == ',' && depth == 0)
            {
                paramCount++;
            }
        }

        return paramCount;
    }

    // ─── CP4.5: SignatureInformation generation ─────────────────────────

    /// <summary>
    /// Build a SignatureInformation from a raw signature string.
    /// Parses the signature to extract label, parameters, and documentation.
    /// </summary>
    private static SignatureInformation BuildSignatureInformation(string signature, int index)
    {
        // Parse parameters from the signature string
        var paramList = ParseParameters(signature);
        var parameters = paramList
            .Select(p => new ParameterInformation
            {
                Label = p.Trim(),
                Documentation = $"`{p.Trim()}`"
            })
            .ToList();

        return new SignatureInformation
        {
            Label = signature,
            Parameters = parameters.Count > 0 ? parameters : null,
            Documentation = $"```hlsl\n{signature}\n```"
        };
    }

    /// <summary>
    /// Extract parameter list from a function signature string.
    /// Example: "float4 UnityObjectToClipPos(float3 pos)" → ["float3 pos"]
    /// Example: "half3 LightingLambert(half3 lightColor, half3 lightDir, half3 normal)" → ["half3 lightColor", "half3 lightDir", "half3 normal"]
    /// </summary>
    private static string[] ParseParameters(string signature)
    {
        int parenStart = signature.IndexOf('(');
        int parenEnd = signature.LastIndexOf(')');

        if (parenStart < 0 || parenEnd < 0 || parenEnd <= parenStart)
            return [];

        string paramStr = signature.Substring(parenStart + 1, parenEnd - parenStart - 1).Trim();
        if (string.IsNullOrEmpty(paramStr))
            return [];

        // Split by comma, respecting nested angle brackets
        var result = new List<string>();
        int depth = 0;
        int start = 0;

        for (int i = 0; i < paramStr.Length; i++)
        {
            char c = paramStr[i];
            if (c == '<') depth++;
            else if (c == '>') depth--;
            else if (c == ',' && depth == 0)
            {
                result.Add(paramStr[start..i].Trim());
                start = i + 1;
            }
        }

        // Last parameter
        if (start < paramStr.Length)
            result.Add(paramStr[start..].Trim());

        return [.. result];
    }

    // ─── Helpers ─────────────────────────────────────────────────────────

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

    private static bool IsIdentChar(char c)
    {
        return char.IsLetterOrDigit(c) || c == '_';
    }

    /// <summary>
    /// Result of parsing a function call context.
    /// </summary>
    private readonly record struct FunctionCallContext(string FunctionName, int ActiveParameter);
}