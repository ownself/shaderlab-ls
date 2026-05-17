using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using OmniSharp.Extensions.LanguageServer.Protocol.Server;
using ShaderlabVS;
using Diagnostic = OmniSharp.Extensions.LanguageServer.Protocol.Models.Diagnostic;
using Range = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;

namespace ShaderlabLS.Analysis;

/// <summary>
/// Two-pass semantic analyzer for ShaderLab/HLSL documents.
///
/// Pass 1 — CollectDefinitions: scans for functions, structs, and variables
///   within CGPROGRAM/HLSLPROGRAM blocks, tracking brace-depth scoping.
///
/// Pass 2 — CheckUsage: for each collected definition, checks whether it
///   is referenced elsewhere in the document using word-boundary regex.
///
/// Produces Hint diagnostics for unused variables (non-parameter, non-global,
/// non-underscore-prefixed) and unused functions (non-entry-point).
///
/// Also provides a type-inference API for HoverHandler.
///
/// SEM.1–SEM.8
/// </summary>
public partial class SemanticAnalyzer
{
    private readonly ILogger<SemanticAnalyzer> _logger;
    private readonly ILanguageServerFacade _facade;

    // Debounce state per document
    private readonly ConcurrentDictionary<DocumentUri, DebounceState> _debounce =
        new();

    private record class DebounceState(CancellationTokenSource Cts, DateTime LastTrigger);

    private const int DebounceMs = 500;

    // ─── SEM.2: Data structures ───────────────────────────────────────

    public record VariableInfo(
        string Name, string Type, int Line, int Column,
        bool IsParameter, int ScopeDepth, string? ParentFunction)
    {
        public bool IsUsed { get; set; }
    }

    public record FunctionInfo(
        string Name, string ReturnType, List<VariableInfo> Parameters,
        int Line, int ScopeDepth)
    {
        public bool IsUsed { get; set; }
    }

    public record StructInfo(string Name, int Line);

    /// <summary>
    /// Cached analysis result per document (cleared on next change).
    /// </summary>
    private readonly ConcurrentDictionary<DocumentUri, AnalysisResult> _results = new();

    private record AnalysisResult(
        List<VariableInfo> Variables,
        List<FunctionInfo> Functions,
        List<StructInfo> Structs,
        string Text,
        DocumentUri Uri
    );

    // ─── Constructor ──────────────────────────────────────────────────

    public SemanticAnalyzer(
        ILogger<SemanticAnalyzer> logger,
        ILanguageServerFacade facade)
    {
        _logger = logger;
        _facade = facade;
    }

    // ─── SEM.7: Debounced trigger from TextDocumentSyncHandler ─────────

    /// <summary>
    /// Called by TextDocumentSyncHandler after each document change.
    /// Debounces 500ms before running analysis.
    /// </summary>
    public void OnDocumentChanged(DocumentUri uri, string text)
    {
        // Cancel any pending analysis for this document
        if (_debounce.TryGetValue(uri, out var existing))
        {
            existing.Cts.Cancel();
            existing.Cts.Dispose();
        }

        var cts = new CancellationTokenSource();
        var state = new DebounceState(cts, DateTime.UtcNow);
        _debounce[uri] = state;

        // Schedule debounced analysis
        _ = DebouncedAnalyzeAsync(uri, text, cts.Token);
    }

    /// <summary>
    /// Called by TextDocumentSyncHandler when a document is closed.
    /// Clears cached results and debounce state for the document.
    /// </summary>
    public void OnDocumentClosed(DocumentUri uri)
    {
        if (_debounce.TryRemove(uri, out var existing))
        {
            existing.Cts.Cancel();
            existing.Cts.Dispose();
        }

        _results.TryRemove(uri, out _);
    }

    private async Task DebouncedAnalyzeAsync(
        DocumentUri uri, string text, CancellationToken ct)
    {
        try
        {
            await Task.Delay(DebounceMs, ct);

            _logger.LogDebug("Semantic analysis starting for {Path}", uri.Path);

            var result = AnalyzeDocument(uri, text);

            _results[uri] = result;

            // SEM.5: Publish diagnostics
            var diagnostics = GenerateDiagnostics(result);
            _facade.SendNotification(TextDocumentNames.PublishDiagnostics,
                new PublishDiagnosticsParams
                {
                    Uri = uri,
                    Diagnostics = new Container<Diagnostic>(diagnostics)
                });

            _logger.LogDebug(
                "Semantic analysis complete for {Path}: {VarCount} vars, {FnCount} funcs, {DiagCount} diagnostics",
                uri.Path, result.Variables.Count, result.Functions.Count, diagnostics.Count);
        }
        catch (OperationCanceledException)
        {
            _logger.LogDebug("Semantic analysis cancelled for {Path} (newer change arrived)", uri.Path);
        }
        finally
        {
            _debounce.TryRemove(uri, out _);
        }
    }

    // ─── SEM.3 + SEM.4: Two-pass analysis ─────────────────────────────

    private AnalysisResult AnalyzeDocument(DocumentUri uri, string rawText)
    {
        var text = Utilities.MaskCommentsPreserveLayout(rawText);
        var lines = text.Split('\n');

        var variables = new List<VariableInfo>();
        var functions = new List<FunctionInfo>();
        var structs = new List<StructInfo>();

        // ── Pass 1: Collect definitions ────────────────────────────────
        CollectDefinitions(lines, variables, functions, structs);

        // ── Pass 2: Check usage ───────────────────────────────────────
        CheckUsage(lines, variables, functions);

        return new AnalysisResult(variables, functions, structs, rawText, uri);
    }

    /// <summary>
    /// Collect all variable/function/struct definitions from the document.
    /// Only analyzes lines inside CGPROGRAM/HLSLPROGRAM blocks.
    /// </summary>
    private static void CollectDefinitions(
        string[] lines,
        List<VariableInfo> variables,
        List<FunctionInfo> functions,
        List<StructInfo> structs)
    {
        int depth = 0;
        bool insideCG = false;
        int cgDepth = -1;

        // Track active function for parameter scoping
        FunctionInfo? currentFunction = null;

        for (int lineNum = 0; lineNum < lines.Length; lineNum++)
        {
            var rawLine = lines[lineNum];
            var trimmed = rawLine.AsSpan().TrimStart();
            int openBraces = CountChar(rawLine, '{');
            int closeBraces = CountChar(rawLine, '}');

            // CGPROGRAM / HLSLPROGRAM entry
            if (!insideCG &&
                (IsWordMatch(trimmed, "CGPROGRAM") || IsWordMatch(trimmed, "HLSLPROGRAM")))
            {
                insideCG = true;
                cgDepth = depth;
                goto AdvanceDepth;
            }

            // ENDCG / ENDHLSL exit
            if (insideCG &&
                (IsWordMatch(trimmed, "ENDCG") || IsWordMatch(trimmed, "ENDHLSL")))
            {
                insideCG = false;
                cgDepth = -1;
                currentFunction = null;
                goto AdvanceDepth;
            }

            if (!insideCG || trimmed.IsEmpty)
                goto AdvanceDepth;

            // Skip ShaderLab keywords that could appear inside CG blocks
            if (IsShaderLabKeyword(trimmed))
                goto AdvanceDepth;

            // Struct: struct Name [ : BaseType ]
            var structMatch = StructRegex().Match(rawLine);
            if (structMatch.Success)
            {
                structs.Add(new StructInfo(structMatch.Groups[1].Value, lineNum));
                goto AdvanceDepth;
            }

            // Function definition: returnType name(params)
            var fnMatch = FunctionRegex().Match(trimmed.ToString());
            if (fnMatch.Success)
            {
                var retType = fnMatch.Groups[1].Value;
                var fnName = fnMatch.Groups[2].Value;
                var paramStr = fnMatch.Groups[3].Value;

                if (!IsHLSLKeyword(fnName))
                {
                    var fnInfo = new FunctionInfo(fnName, retType, [], lineNum, depth);

                    // Parse parameters into VariableInfo items
                    ParseParameters(paramStr, lineNum, depth, fnName, fnInfo.Parameters);
                    foreach (var p in fnInfo.Parameters)
                        variables.Add(p);

                    functions.Add(fnInfo);
                    currentFunction = fnInfo;
                }
                goto AdvanceDepth;
            }

            // Multi-variable declaration: float a, b, c;
            var multiVarMatch = MultiVarRegex().Match(rawLine);
            if (multiVarMatch.Success)
            {
                var type = multiVarMatch.Groups[1].Value;
                var namesStr = multiVarMatch.Groups[2].Value;
                int col = rawLine.IndexOf(namesStr, StringComparison.Ordinal);

                foreach (var varName in namesStr.Split(','))
                {
                    var name = varName.Trim();
                    if (!string.IsNullOrEmpty(name) && !IsHLSLKeyword(name))
                    {
                        variables.Add(new VariableInfo(
                            name, type, lineNum, col, false, depth,
                            currentFunction?.Name));
                    }
                }
                goto AdvanceDepth;
            }

            // Single variable declaration: type name [= ...];
            var varMatch = VarRegex().Match(rawLine);
            if (varMatch.Success)
            {
                var varType = varMatch.Groups[1].Value;
                var varName = varMatch.Groups[2].Value;

                if (!IsHLSLKeyword(varName))
                {
                    int col = rawLine.IndexOf(varName, StringComparison.Ordinal);
                    variables.Add(new VariableInfo(
                        varName, varType,
                        lineNum, col >= 0 ? col : 0,
                        false, depth,
                        currentFunction?.Name));
                }
                goto AdvanceDepth;
            }

            // Struct member declaration inside a struct: type name;
            // (handled by VarRegex above as long as we're tracking struct depth)
            // TODO: More precise struct member handling in Phase 3

            AdvanceDepth:
            depth += openBraces - closeBraces;

            // Function scope exit
            if (currentFunction != null && depth <= currentFunction.ScopeDepth)
                currentFunction = null;
        }
    }

    /// <summary>
    /// Parse function parameter list into VariableInfo items.
    /// Example: "float4 color, float3 normal, SamplerState sampl" → 3 VariableInfos
    /// </summary>
    private static void ParseParameters(
        string paramStr, int line, int depth, string fnName,
        List<VariableInfo> parameters)
    {
        if (string.IsNullOrWhiteSpace(paramStr))
            return;

        // Split by comma, then parse each param as "type name" possibly with qualifiers
        var paramRegex = ParamsRegex();
        foreach (Match pm in paramRegex.Matches(paramStr))
        {
            var pType = pm.Groups[1].Value;
            var pName = pm.Groups[2].Value;

            if (!string.IsNullOrEmpty(pName) && !IsHLSLKeyword(pName))
            {
                parameters.Add(new VariableInfo(
                    pName, pType, line, -1, IsParameter: true, depth, fnName));
            }
        }
    }

    // ─── Pass 2: Check usage ──────────────────────────────────────────

    private static void CheckUsage(
        string[] lines,
        List<VariableInfo> variables,
        List<FunctionInfo> functions)
    {
        foreach (var fn in functions)
        {
            var fnPattern = new Regex(
                $@"\b{Regex.Escape(fn.Name)}\s*\(",
                RegexOptions.Compiled);

            for (int lineNum = 0; lineNum < lines.Length; lineNum++)
            {
                if (lineNum == fn.Line) continue;
                if (fnPattern.IsMatch(lines[lineNum]))
                {
                    fn.IsUsed = true;
                    break;
                }
            }
        }

        foreach (var v in variables)
        {
            var varPattern = new Regex(
                $@"\b{Regex.Escape(v.Name)}\b",
                RegexOptions.Compiled);

            for (int lineNum = 0; lineNum < lines.Length; lineNum++)
            {
                if (lineNum == v.Line) continue;
                if (varPattern.IsMatch(lines[lineNum]))
                {
                    v.IsUsed = true;
                    break;
                }
            }
        }
    }

    // ─── SEM.5: Generate diagnostics ──────────────────────────────────

    /// <summary>
    /// Generate Hint diagnostics for unused variables and functions.
    /// </summary>
    private static List<Diagnostic> GenerateDiagnostics(AnalysisResult result)
    {
        var diagnostics = new List<Diagnostic>();

        // Entry-point function names that are always "used" (called by the render pipeline)
        var entryPoints = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "vert", "frag", "surf", "main", "vertex", "fragment"
        };

        // Unused variables: not a parameter, not global-scope, not underscore-prefixed
        foreach (var v in result.Variables)
        {
            if (v.IsUsed) continue;
            if (v.IsParameter) continue;
            if (v.Name.StartsWith('_')) continue; // _var convention = intentionally unused
            if (v.ParentFunction == null) continue; // global scope = may be used elsewhere

            diagnostics.Add(new Diagnostic
            {
                Severity = DiagnosticSeverity.Hint,
                Message = $"Variable '{v.Name}' is declared but never used",
                Range = new Range(v.Line, v.Column,
                    v.Line, v.Column + v.Name.Length),
                Tags = new Container<DiagnosticTag>(new[] { DiagnosticTag.Unnecessary }),
                Source = "shaderlab-semantic",
                Code = "unused-variable"
            });
        }

        // Unused functions (excluding entry points)
        foreach (var fn in result.Functions)
        {
            if (fn.IsUsed) continue;
            if (entryPoints.Contains(fn.Name)) continue;

            diagnostics.Add(new Diagnostic
            {
                Severity = DiagnosticSeverity.Hint,
                Message = $"Function '{fn.Name}' is declared but never used",
                Range = new Range(fn.Line, 0, fn.Line, 100),
                Tags = new Container<DiagnosticTag>(new[] { DiagnosticTag.Unnecessary }),
                Source = "shaderlab-semantic",
                Code = "unused-function"
            });
        }

        return diagnostics;
    }

    // ─── SEM.6: Type inference API ────────────────────────────────────

    /// <summary>
    /// Get the inferred type of a variable at or before the given line.
    /// Returns null if no definition is found in the cached analysis.
    /// Used by HoverHandler as a fallback to enhance hover tooltips.
    /// </summary>
    public string? GetVariableType(DocumentUri uri, string variableName, int line)
    {
        if (!_results.TryGetValue(uri, out var result))
            return null;

        // Find the most recent variable definition at or before the given line
        VariableInfo? best = null;
        foreach (var v in result.Variables)
        {
            if (!v.Name.Equals(variableName, StringComparison.Ordinal))
                continue;
            if (v.Line > line) continue;

            if (best == null || v.Line > best.Line)
                best = v;
        }

        return best?.Type;
    }

    // ─── Helpers ──────────────────────────────────────────────────────

    private static int CountChar(string s, char ch)
    {
        int count = 0;
        foreach (char c in s) { if (c == ch) count++; }
        return count;
    }

    private static bool IsWordMatch(ReadOnlySpan<char> text, string keyword)
    {
        if (!text.StartsWith(keyword, StringComparison.OrdinalIgnoreCase))
            return false;
        if (text.Length == keyword.Length) return true;
        return !IsIdentChar(text[keyword.Length]);
    }

    private static bool IsIdentChar(char c) =>
        char.IsLetterOrDigit(c) || c == '_';

    private static bool IsShaderLabKeyword(ReadOnlySpan<char> trimmed)
    {
        return IsWordMatch(trimmed, "Shader") ||
               IsWordMatch(trimmed, "Properties") ||
               IsWordMatch(trimmed, "SubShader") ||
               IsWordMatch(trimmed, "Pass") ||
               IsWordMatch(trimmed, "Tags") ||
               IsWordMatch(trimmed, "LOD") ||
               IsWordMatch(trimmed, "Cull") ||
               IsWordMatch(trimmed, "ZWrite") ||
               IsWordMatch(trimmed, "ZTest") ||
               IsWordMatch(trimmed, "Blend") ||
               IsWordMatch(trimmed, "ColorMask") ||
               IsWordMatch(trimmed, "Stencil") ||
               IsWordMatch(trimmed, "Fallback") ||
               IsWordMatch(trimmed, "CustomEditor");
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
                or "int2" or "int3" or "int4" or "uint2" or "uint3" or "uint4"
                or "bool2" or "bool3" or "bool4" or "double2" or "double3" or "double4"
                or "pass" or "subshader" or "shader" or "properties" or "fallback"
                or "cgprogram" or "endcg" or "hlslprogram" or "endhlsl"
                or "pragma" or "true" or "false"
                => true,
            _ => false
        };
    }

    // ─── Compiled regexes (source-generated) ─────────────────────────

    [GeneratedRegex(@"^\s*struct\s+(\w+)", RegexOptions.Compiled)]
    private static partial Regex StructRegex();

    [GeneratedRegex(@"^\s*([\w]+(?:[<>,]\s*[\w]+)?)\s+(\w+)\s*\(([^)]*)\)",
        RegexOptions.Compiled)]
    private static partial Regex FunctionRegex();

    [GeneratedRegex(@"^\s*(\w+(?:<\w+>)?)\s+(\w+)\s*(?:=\s*[^;]*)?\s*;",
        RegexOptions.Compiled)]
    private static partial Regex VarRegex();

    [GeneratedRegex(@"^\s*(\w+)\s+([\w\s,]+)\s*;", RegexOptions.Compiled)]
    private static partial Regex MultiVarRegex();

    [GeneratedRegex(@"\b(\w+(?:[<>]\w+)?)\s+(\w+)\b", RegexOptions.Compiled)]
    private static partial Regex ParamsRegex();
}