using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using ShaderlabLS.Management;
using ShaderlabVS;
using Range = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;

namespace ShaderlabLS.Handlers;

/// <summary>
/// LSP DocumentSymbol handler — provides hierarchical outline of ShaderLab/HLSL files.
///
/// Two-layer architecture:
///   1. ShaderLab symbols: Shader, Properties, SubShader, Pass, pragma entry points (.shader only)
///   2. HLSL/CG symbols:   functions, structs, cbuffer/tbuffer, variables (all file types)
///
/// Uses a two-phase approach:
///   Phase 1 — collect symbols into a flat list of "specs" with parent references.
///   Phase 2 — build the tree with init-only Children populated in the constructor.
///
/// DOCSYM.1–DOCSYM.5
/// </summary>
public partial class DocumentSymbolHandler : DocumentSymbolHandlerBase
{
    private readonly ILogger<DocumentSymbolHandler> _logger;
    private readonly BufferService _bufferService;
    private readonly DocumentSelector _documentSelector;

    public DocumentSymbolHandler(
        ILogger<DocumentSymbolHandler> logger,
        BufferService bufferService,
        DocumentSelector documentSelector)
    {
        _logger = logger;
        _bufferService = bufferService;
        _documentSelector = documentSelector;
    }

    /// <summary>
    /// Register with the shared document selector (.shader / .cginc / .hlsl / .compute / .cg).
    /// </summary>
    protected override DocumentSymbolRegistrationOptions CreateRegistrationOptions(
        DocumentSymbolCapability capability,
        ClientCapabilities clientCapabilities) => new()
    {
        DocumentSelector = _documentSelector
    };

    /// <summary>
    /// Main entry point. Parses the full document and returns a hierarchical symbol tree.
    /// </summary>
    public override Task<SymbolInformationOrDocumentSymbolContainer?> Handle(
        DocumentSymbolParams request,
        CancellationToken cancellationToken)
    {
        var uri = request.TextDocument.Uri;

        if (!_bufferService.TryGetValue(uri, out var buffer) || buffer is null)
            return Task.FromResult<SymbolInformationOrDocumentSymbolContainer?>(null);

        var text = buffer.GetText();
        var filePath = Helpers.FromUri(uri);
        var isShader = filePath.EndsWith(".shader", StringComparison.OrdinalIgnoreCase);

        // DOCSYM.4: mask comments before parsing to avoid false positives
        var masked = Utilities.MaskCommentsPreserveLayout(text);

        var symbols = ParseDocumentSymbols(masked, isShader);

        _logger.LogDebug("DocumentSymbol: {Count} top-level symbols in {Path}",
            symbols.Count, Path.GetFileName(filePath));

        return Task.FromResult<SymbolInformationOrDocumentSymbolContainer?>(
            new SymbolInformationOrDocumentSymbolContainer(
                symbols.Select(s => new SymbolInformationOrDocumentSymbol(s))));
    }

    // ─── DOCSYM.2 + DOCSYM.3 + DOCSYM.5: Core parsing ──────────────────

    /// <summary>
    /// Phase 1: Collect raw symbol specs while tracking parent-child relationships.
    /// Phase 2: Build the final tree with init-only Children populated in the constructor.
    /// </summary>
    private static List<DocumentSymbol> ParseDocumentSymbols(string masked, bool isShader)
    {
        // Phase 1: collect specs
        var specs = CollectSymbolSpecs(masked, isShader);

        // Phase 2: build tree
        return BuildSymbolTree(specs);
    }

    /// <summary>
    /// Intermediate symbol specification collected during line scanning.
    /// </summary>
    private readonly record struct SymbolSpec(
        string Name,
        string? Detail,
        SymbolKind Kind,
        int StartLine,
        int StartCol,
        int EndLine,
        int EndCol,
        int ParentIndex // -1 means root
    );

    /// <summary>
    /// Phase 1: Line-scan the document, collecting all symbols with parent index refs.
    /// Uses a scope stack to track nesting: Shader → Properties → SubShader → Pass.
    /// </summary>
    private static List<SymbolSpec> CollectSymbolSpecs(string masked, bool isShader)
    {
        var lines = masked.Split('\n');
        var specs = new List<SymbolSpec>();

        // Scope stack stores the *index* of the parent spec in the specs list.
        // -1 = root (no parent spec).
        var parentStack = new Stack<(int SpecIndex, int EntryDepth)>();

        bool insideCG = false;
        int cgEntryDepth = -1;
        int depth = 0; // brace depth at start of current line

        for (int lineNum = 0; lineNum < lines.Length; lineNum++)
        {
            var rawLine = lines[lineNum];
            var trimmed = rawLine.AsSpan().TrimStart();

            int openBraces = CountChar(rawLine, '{');
            int closeBraces = CountChar(rawLine, '}');

            // Pop scopes whose entry depth has been closed
            while (parentStack.Count > 0 && depth <= parentStack.Peek().EntryDepth)
                parentStack.Pop();

            // CGPROGRAM exit
            if (insideCG && cgEntryDepth >= 0 && depth <= cgEntryDepth)
            {
                insideCG = false;
                cgEntryDepth = -1;
            }

            if (trimmed.IsEmpty)
                goto AdvanceDepth;

            // ── ShaderLab structure (.shader only) ──────────────────────
            if (isShader)
            {
                // Shader "Name" (at depth 0 only)
                var shaderMatch = ShaderDeclRegex().Match(rawLine);
                if (shaderMatch.Success && depth == 0)
                {
                    var name = shaderMatch.Groups[1].Value;
                    int idx = AddSpec(specs, $"Shader \"{name}\"", name, SymbolKind.Module,
                        lineNum, 0, lineNum, rawLine.Length, CurrentParent(parentStack));
                    parentStack.Push((idx, depth));
                    goto AdvanceDepth;
                }

                // Properties block
                if (PropertiesKeywordRegex().Match(rawLine).Success)
                {
                    int idx = AddSpec(specs, "Properties", null, SymbolKind.Module,
                        lineNum, 0, lineNum, rawLine.Length, CurrentParent(parentStack));
                    parentStack.Push((idx, depth));
                    goto AdvanceDepth;
                }

                // Property declaration inside Properties block (parent is Properties SymbolKind.Module)
                if (parentStack.Count > 0 && specs[parentStack.Peek().SpecIndex].Kind == SymbolKind.Module)
                {
                    var propMatch = PropertyRegex().Match(rawLine);
                    if (propMatch.Success)
                    {
                        var propName = propMatch.Groups[1].Value;
                        var propType = propMatch.Groups[3].Value;
                        int col = rawLine.IndexOf(propName, StringComparison.Ordinal);
                        AddSpec(specs, propName, propType, SymbolKind.Property,
                            lineNum, col >= 0 ? col : 0, lineNum, rawLine.Length,
                            CurrentParent(parentStack));
                    }
                }

                // SubShader
                if (SubShaderKeywordRegex().Match(rawLine).Success)
                {
                    int idx = AddSpec(specs, "SubShader", null, SymbolKind.Namespace,
                        lineNum, 0, lineNum, rawLine.Length, CurrentParent(parentStack));
                    parentStack.Push((idx, depth));
                    goto AdvanceDepth;
                }

                // Pass [optional "Name"]
                var passMatch = PassRegex().Match(rawLine);
                if (passMatch.Success)
                {
                    string passName = passMatch.Groups[1].Success
                        ? $"Pass \"{passMatch.Groups[1].Value}\""
                        : "Pass";
                    string? passDetail = passMatch.Groups[1].Success ? passMatch.Groups[1].Value : null;
                    int idx = AddSpec(specs, passName, passDetail, SymbolKind.Method,
                        lineNum, 0, lineNum, rawLine.Length, CurrentParent(parentStack));
                    parentStack.Push((idx, depth));
                    goto AdvanceDepth;
                }
            }

            // ── CGPROGRAM / HLSLPROGRAM entry ──────────────────────────
            if (IsWordMatch(trimmed, "CGPROGRAM") || IsWordMatch(trimmed, "HLSLPROGRAM"))
            {
                insideCG = true;
                cgEntryDepth = depth;
                goto AdvanceDepth;
            }
            if (IsWordMatch(trimmed, "ENDCG") || IsWordMatch(trimmed, "ENDHLSL"))
            {
                insideCG = false;
                cgEntryDepth = -1;
                goto AdvanceDepth;
            }

            // ── HLSL/CG symbols (DOCSYM.3) ─────────────────────────────
            bool inHLSLContext = insideCG || !isShader;
            if (inHLSLContext)
            {
                int parentIdx = CurrentParent(parentStack);

                // #pragma vertex/fragment/geometry/hull/domain name
                var pragmaMatch = PragmaEntryRegex().Match(rawLine);
                if (pragmaMatch.Success)
                {
                    var entryType = pragmaMatch.Groups[1].Value;
                    var funcName = pragmaMatch.Groups[2].Value;
                    int col = rawLine.IndexOf(funcName, StringComparison.Ordinal);
                    AddSpec(specs, funcName, $"#pragma {entryType}", SymbolKind.Event,
                        lineNum, col >= 0 ? col : 0, lineNum, rawLine.Length, parentIdx);
                }

                // struct Name
                var structMatch = StructKeywordRegex().Match(rawLine);
                if (structMatch.Success)
                {
                    var structName = structMatch.Groups[1].Value;
                    int col = rawLine.IndexOf(structName, StringComparison.Ordinal);
                    AddSpec(specs, structName, "struct", SymbolKind.Struct,
                        lineNum, col >= 0 ? col : 0, lineNum, rawLine.Length, parentIdx);
                }

                // cbuffer / tbuffer Name
                var cbMatch = CBufferRegex().Match(rawLine);
                if (cbMatch.Success)
                {
                    var cbKind = cbMatch.Groups[1].Value;
                    var cbName = cbMatch.Groups[2].Value;
                    int col = rawLine.IndexOf(cbName, StringComparison.Ordinal);
                    AddSpec(specs, cbName, cbKind, SymbolKind.Struct,
                        lineNum, col >= 0 ? col : 0, lineNum, rawLine.Length, parentIdx);
                }

                // Function definition: returnType name(params)
                var fnMatch = FunctionDefRegex().Match(trimmed.ToString());
                if (fnMatch.Success)
                {
                    var retType = fnMatch.Groups[1].Value;
                    var fnName = fnMatch.Groups[2].Value;
                    if (!IsHLSLKeyword(fnName))
                    {
                        int rawCol = rawLine.IndexOf(fnName, StringComparison.Ordinal);
                        AddSpec(specs, fnName, $"{retType}({fnMatch.Groups[3].Value})",
                            SymbolKind.Function,
                            lineNum, rawCol >= 0 ? rawCol : 0, lineNum, rawLine.Length,
                            parentIdx);
                    }
                }

                // Variable declaration: samplerType name;
                var varMatch = SamplerVarRegex().Match(rawLine);
                if (varMatch.Success)
                {
                    var varType = varMatch.Groups[1].Value;
                    var varName = varMatch.Groups[2].Value;
                    if (!IsHLSLKeyword(varName))
                    {
                        int col = rawLine.IndexOf(varName, StringComparison.Ordinal);
                        AddSpec(specs, varName, varType, SymbolKind.Variable,
                            lineNum, col >= 0 ? col : 0, lineNum, rawLine.Length,
                            parentIdx);
                    }
                }
            }

            AdvanceDepth:
            depth += openBraces - closeBraces;
        }

        return specs;
    }

    /// <summary>
    /// Helper: add a symbol spec and return its index.
    /// </summary>
    private static int AddSpec(List<SymbolSpec> specs,
        string name, string? detail, SymbolKind kind,
        int startLine, int startCol, int endLine, int endCol,
        int parentIndex)
    {
        var spec = new SymbolSpec(name, detail, kind,
            startLine, startCol, endLine, endCol, parentIndex);
        specs.Add(spec);
        return specs.Count - 1;
    }

    /// <summary>
    /// Get the current parent spec index from the scope stack top, or -1 for root.
    /// </summary>
    private static int CurrentParent(Stack<(int SpecIndex, int EntryDepth)> stack)
    {
        return stack.Count > 0 ? stack.Peek().SpecIndex : -1;
    }

    /// <summary>
    /// Phase 2: Build the final DocumentSymbol tree from the flat spec list.
    /// Children are grouped by parent index and set via the init-only property.
    /// </summary>
    private static List<DocumentSymbol> BuildSymbolTree(List<SymbolSpec> specs)
    {
        if (specs.Count == 0)
            return [];

        // Group children by parent index
        var childrenByParent = new Dictionary<int, List<int>>();
        for (int i = 0; i < specs.Count; i++)
        {
            int parentIdx = specs[i].ParentIndex;
            if (!childrenByParent.TryGetValue(parentIdx, out var list))
            {
                list = [];
                childrenByParent[parentIdx] = list;
            }
            list.Add(i);
        }

        // Build DocumentSymbols with correct Children (init-only)
        var symbols = new List<DocumentSymbol>(specs.Count);
        for (int i = 0; i < specs.Count; i++)
        {
            symbols.Add(BuildOne(specs, childrenByParent, i));
        }

        // Return root symbols (parentIndex == -1)
        if (childrenByParent.TryGetValue(-1, out var rootIndices))
        {
            return rootIndices.Select(i => symbols[i]).ToList();
        }

        return [];
    }

    private static DocumentSymbol BuildOne(
        List<SymbolSpec> specs,
        Dictionary<int, List<int>> childrenByParent,
        int index)
    {
        var spec = specs[index];
        var children = childrenByParent.TryGetValue(index, out var childIndices)
            ? childIndices.Select(i => BuildOne(specs, childrenByParent, i)).ToList()
            : (IReadOnlyList<DocumentSymbol>)[];

        return new DocumentSymbol
        {
            Name = spec.Name,
            Detail = spec.Detail,
            Kind = spec.Kind,
            Range = new Range(spec.StartLine, spec.StartCol, spec.EndLine, spec.EndCol),
            SelectionRange = new Range(spec.StartLine, spec.StartCol,
                spec.StartLine, spec.StartCol + spec.Name.Length),
            Children = new Container<DocumentSymbol>(children)
        };
    }

    // ─── Helpers ─────────────────────────────────────────────────────────

    /// <summary>
    /// Count occurrences of a character in a string.
    /// </summary>
    private static int CountChar(string s, char ch)
    {
        int count = 0;
        foreach (char c in s) { if (c == ch) count++; }
        return count;
    }

    /// <summary>
    /// Check if a span starts with the given keyword as a whole word.
    /// </summary>
    private static bool IsWordMatch(ReadOnlySpan<char> text, string keyword)
    {
        if (!text.StartsWith(keyword, StringComparison.OrdinalIgnoreCase))
            return false;
        if (text.Length == keyword.Length)
            return true;
        return !IsIdentChar(text[keyword.Length]);
    }

    private static bool IsIdentChar(char c) =>
        char.IsLetterOrDigit(c) || c == '_';

    /// <summary>
    /// Check whether a name is an HLSL language keyword to exclude from symbols.
    /// </summary>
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

    // ─── DOCSYM.2 + DOCSYM.3: Compiled regex patterns ───────────────────

    [GeneratedRegex(@"^\s*Shader\s+""([^""]+)""", RegexOptions.Compiled)]
    private static partial Regex ShaderDeclRegex();

    [GeneratedRegex(@"^\s*Properties\b", RegexOptions.Compiled)]
    private static partial Regex PropertiesKeywordRegex();

    [GeneratedRegex(@"^\s*SubShader\b", RegexOptions.Compiled)]
    private static partial Regex SubShaderKeywordRegex();

    [GeneratedRegex(@"^\s*Pass(?:\s+""([^""]*)"")?", RegexOptions.Compiled)]
    private static partial Regex PassRegex();

    [GeneratedRegex(@"^\s*(\w+)\s*\(""[^""]*""\s*,\s*(\w+)", RegexOptions.Compiled)]
    private static partial Regex PropertyRegex();

    [GeneratedRegex(@"^\s*struct\s+(\w+)", RegexOptions.Compiled)]
    private static partial Regex StructKeywordRegex();

    [GeneratedRegex(@"^\s*(cbuffer|tbuffer)\s+(\w+)", RegexOptions.Compiled)]
    private static partial Regex CBufferRegex();

    [GeneratedRegex(@"^\s*#pragma\s+(vertex|fragment|geometry|hull|domain)\s+(\w+)", RegexOptions.Compiled)]
    private static partial Regex PragmaEntryRegex();

    [GeneratedRegex(@"^\s*([\w]+(?:[<>,]\s*[\w]+)?)\s+(\w+)\s*\(([^)]*)\)",
        RegexOptions.Compiled)]
    private static partial Regex FunctionDefRegex();

    [GeneratedRegex(@"^\s*(sampler(?:1D|2D|3D|CUBE)?|SamplerState|Texture2D|Texture2DArray|Texture3D|TextureCube|TextureCubeArray)\s+(\w[\w\[\]]*)\s*[;=]",
        RegexOptions.Compiled)]
    private static partial Regex SamplerVarRegex();
}