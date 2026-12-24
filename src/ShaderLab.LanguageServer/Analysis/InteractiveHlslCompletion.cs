using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using ShaderLab.LanguageServer.Features;
using ShaderLab.LanguageServer.Protocol;
using ShaderLab.Syntax;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Text;
using ShaderLab.Workspaces;

namespace ShaderLab.LanguageServer.Analysis
{
    // Interactive display-only HLSL completion fallback for mid-typing (incomplete statements
    // without trailing semicolons), incomplete URP preprocessing, and HLSL intrinsics/types.
    // Never mutates semantic analysis, diagnostics, or rename proofs.
    internal static class InteractiveHlslCompletion
    {
        private const int MaxFiles = 64;
        private const int MaxTotalChars = 4 * 1024 * 1024;
        private const int MaxItems = 512;
        private const int MaxCachedFiles = 256;

        private static readonly string[] HlslKeywordsAndTypes = new[]
        {
            "float", "float2", "float3", "float4", "float2x2", "float3x3", "float4x4", "float3x4", "float4x3",
            "half", "half2", "half3", "half4", "half2x2", "half3x3", "half4x4", "half3x4", "half4x3",
            "real", "real2", "real3", "real4", "real2x2", "real3x3", "real4x4", "real3x4", "real4x3",
            "fixed", "fixed2", "fixed3", "fixed4",
            "int", "int2", "int3", "int4", "uint", "uint2", "uint3", "uint4",
            "bool", "bool2", "bool3", "bool4", "double", "void",
            "struct", "cbuffer", "tbuffer", "static", "const", "uniform", "inline", "in", "out", "inout",
            "groupshared", "nointerpolation", "precise", "centroid", "linear", "noperspective",
            "return", "if", "else", "for", "while", "do", "switch", "case", "default", "break", "continue", "discard",
            "true", "false",
            "Texture1D", "Texture1DArray", "Texture2D", "Texture2DArray", "Texture3D", "TextureCube", "TextureCubeArray", "Texture2DMS", "Texture2DMSArray",
            "RWTexture1D", "RWTexture1DArray", "RWTexture2D", "RWTexture2DArray", "RWTexture3D",
            "FeedbackTexture2D", "FeedbackTexture2DArray", "SubpassInput", "SubpassInputMS",
            "SamplerState", "SamplerComparisonState", "sampler2D", "sampler3D", "samplerCUBE",
            "StructuredBuffer", "RWStructuredBuffer", "ByteAddressBuffer", "RWByteAddressBuffer",
            "Buffer", "RWBuffer", "AppendStructuredBuffer", "ConsumeStructuredBuffer",
            "PointStream", "LineStream", "TriangleStream",
            "RayDesc", "RayQuery", "RaytracingAccelerationStructure", "BuiltInTriangleIntersectionAttributes"
        };

        private static readonly HashSet<string> TypeModifiers = new(StringComparer.Ordinal)
        {
            "const", "static", "uniform", "extern", "inline", "in", "out", "inout",
            "row_major", "column_major", "groupshared", "precise", "volatile",
            "nointerpolation", "centroid", "linear", "noperspective", "sample", "globallycoherent"
        };

        private static readonly HashSet<string> NonStructTypeNames = new(StringComparer.Ordinal)
        {
            "void", "bool", "int", "uint", "dword", "half", "float", "double", "string",
            "bool1", "bool2", "bool3", "bool4",
            "int1", "int2", "int3", "int4", "uint1", "uint2", "uint3", "uint4",
            "half1", "half2", "half3", "half4", "float1", "float2", "float3", "float4",
            "double1", "double2", "double3", "double4",
            "float2x2", "float3x3", "float4x4", "float3x4", "float4x3",
            "half2x2", "half3x3", "half4x4", "half3x4", "half4x3",
            "int2x2", "int3x3", "int4x4", "uint2x2", "uint3x3", "uint4x4",
            "sampler", "sampler1D", "sampler2D", "sampler3D", "samplerCUBE",
            "SamplerState", "SamplerComparisonState",
            "return", "if", "else", "for", "while", "do", "switch", "case", "break", "continue", "discard", "struct", "cbuffer"
        };

        private sealed class FileSummary
        {
            public required string Text { get; init; }
            public long LastWriteTicks { get; init; }
            public long FileLength { get; init; }
            public required Dictionary<string, List<(string Name, string Type)>> Structs { get; init; }
            public required List<(string Name, string Signature)> Functions { get; init; }
            public required List<(string Name, string Type)> Globals { get; init; }
            public required List<(string Name, string Detail)> Macros { get; init; }
            public required List<(string Target, bool Angled)> Includes { get; init; }
        }

        private const int MaxCachedIncludePaths = 1024;
        private static readonly object CacheLock = new();
        private static readonly Dictionary<string, FileSummary> SummaryCache = new(StringComparer.OrdinalIgnoreCase);
        private static IncludeConfiguration? CachedIncludeConfig;
        private static readonly Dictionary<(string Dir, string Target, bool Angled), string> IncludePathCache = new();
        private static readonly ConditionalWeakTable<HlslParseResult, FileSummary> ParseSummaryCache = new();

        internal sealed record Result(CompletionList List, DependencySnapshot? Reads);

        internal sealed record SignatureQueryResult(SignatureHelpResult SignatureHelp, DependencySnapshot? Reads);

        private static readonly HashSet<string> NonCalleeKeywords = new(StringComparer.Ordinal)
        {
            "if", "else", "for", "while", "do", "switch", "case", "return", "sizeof", "typedef", "struct", "cbuffer", "tbuffer"
        };

        internal static SignatureQueryResult? QueryPhysicalSignatureHelp(
            DocumentAnalysis analysis,
            int offset,
            DocumentStore documents,
            WorkspaceFileProvider files,
            IncludeConfiguration? configuration,
            CancellationToken cancellation)
        {
            var parse = ParseAt(analysis, offset);
            if (parse == null || IsSuppressed(parse, offset)) { return null; }
            if (!TryFindEnclosingCall(parse, offset, out string calleeName, out int activeParameter)) { return null; }

            var rawSignatures = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            bool hasLocalMacro = false;

            void CollectFromSummary(FileSummary summary)
            {
                foreach (var (name, sig) in summary.Functions)
                {
                    if (name == calleeName && seen.Add(sig) && rawSignatures.Count < 16)
                    {
                        rawSignatures.Add(sig);
                    }
                }
                if (!hasLocalMacro)
                {
                    foreach (var (macroName, _) in summary.Macros)
                    {
                        if (macroName == calleeName) { hasLocalMacro = true; break; }
                    }
                }
            }

            foreach (var localSummary in LocalSummaries(analysis, parse, cancellation))
            {
                CollectFromSummary(localSummary);
            }

            DependencySnapshot? reads = null;
            if (configuration != null)
            {
                reads = new DependencySnapshot(files, captureReadFailures: false);
                foreach (var incSummary in WalkIncludedSummaries(analysis, parse, documents, files, configuration, reads, cancellation))
                {
                    CollectFromSummary(incSummary);
                }
                if (reads.Paths.Count == 0) { reads = null; }
            }

            var result = new SignatureHelpResult();
            if (rawSignatures.Count > 0)
            {
                foreach (string sig in rawSignatures)
                {
                    var item = BuildSignatureItem(
                        sig,
                        "Potential physical signature fallback (incomplete dependencies; overload/variant not selected).");
                    result.Signatures.Add(item);
                }
            }
            else if (!hasLocalMacro && IntrinsicDocumentation.TryGetSignature(calleeName, out string intrinsicSig, out string intrinsicSummary))
            {
                var item = BuildSignatureItem(
                    intrinsicSig,
                    intrinsicSummary + " (Possible HLSL intrinsic; spelling-only fallback when dependencies are incomplete.)");
                result.Signatures.Add(item);
            }
            else
            {
                return null;
            }

            if (activeParameter >= 0 && result.Signatures.Any(s => activeParameter < s.Parameters.Count))
            {
                result.ActiveParameter = activeParameter;
            }
            return new SignatureQueryResult(result, reads);
        }

        private static bool TryFindEnclosingCall(HlslParseResult parse, int offset, out string calleeName, out int activeParameter)
        {
            calleeName = "";
            activeParameter = 0;
            var tokens = parse.Lex.Tokens;
            if (tokens.Count == 0) { return false; }

            // Never provide call signature help when cursor is inside a function header parameter list.
            if (IsInsideFunctionHeaderParameters(parse.Root, offset)) { return false; }

            int scan = tokens.Count - 1;
            for (int i = 0; i < tokens.Count; i++)
            {
                if (tokens[i].Span.Start >= offset)
                {
                    scan = i - 1;
                    break;
                }
            }

            int parenDepth = 0;
            int bracketDepth = 0;
            int braceDepth = 0;
            int commas = 0;
            int openParenIndex = -1;

            for (int i = scan; i >= 0; i--)
            {
                var tok = tokens[i];
                if (tok.Kind == HlslTokenKind.EndOfFile) { continue; }
                string text = tok.Text;
                if (text == ")") { parenDepth++; }
                else if (text == "(")
                {
                    if (parenDepth == 0 && bracketDepth == 0 && braceDepth == 0)
                    {
                        openParenIndex = i;
                        break;
                    }
                    if (parenDepth > 0) { parenDepth--; }
                }
                else if (text == "]") { bracketDepth++; }
                else if (text == "[") { if (bracketDepth > 0) { bracketDepth--; } }
                else if (text == "}") { braceDepth++; }
                else if (text == "{")
                {
                    if (braceDepth == 0) { return false; }
                    braceDepth--;
                }
                else if (text == ";" && parenDepth == 0 && bracketDepth == 0 && braceDepth == 0)
                {
                    return false;
                }
                else if (text == "," && parenDepth == 0 && bracketDepth == 0 && braceDepth == 0)
                {
                    commas++;
                }
            }

            if (openParenIndex <= 0) { return false; }
            var callee = tokens[openParenIndex - 1];
            if (callee.Kind != HlslTokenKind.Identifier || NonCalleeKeywords.Contains(callee.Text) || NonStructTypeNames.Contains(callee.Text))
            {
                return false;
            }
            if (openParenIndex >= 2)
            {
                string prev = tokens[openParenIndex - 2].Text;
                if (prev == "." || prev == "->" || prev == "::" || tokens[openParenIndex - 2].Kind == HlslTokenKind.Directive)
                {
                    return false;
                }
            }

            calleeName = callee.Text;
            activeParameter = commas;
            return true;
        }

        private static bool IsInsideFunctionHeaderParameters(HlslNode node, int offset)
        {
            if (offset < node.Span.Start || offset > node.Span.End) { return false; }
            if (node.Kind == HlslNodeKind.Function)
            {
                int openStart = -1;
                int closeEnd = -1;
                foreach (var el in node.Elements)
                {
                    if (el is HlslToken t)
                    {
                        if (t.Text == "(" && openStart < 0) { openStart = t.Span.Start; }
                        else if (t.Text == ")" && openStart >= 0) { closeEnd = t.Span.End; break; }
                    }
                }
                if (openStart >= 0 && closeEnd >= openStart && offset >= openStart && offset <= closeEnd)
                {
                    return true;
                }
            }
            foreach (var el in node.Elements)
            {
                if (el is HlslNode child && IsInsideFunctionHeaderParameters(child, offset)) { return true; }
            }
            return false;
        }

        private static SignatureInformation BuildSignatureItem(string signature, string documentation)
        {
            var item = new SignatureInformation
            {
                Label = signature,
                Documentation = documentation
            };
            int open = signature.IndexOf('(');
            int close = signature.LastIndexOf(')');
            if (open >= 0 && close > open + 1)
            {
                string paramList = signature.Substring(open + 1, close - open - 1).Trim();
                if (paramList.Length > 0 && !string.Equals(paramList, "void", StringComparison.Ordinal))
                {
                    int angle = 0, paren = 0, bracket = 0, start = 0;
                    for (int i = 0; i <= paramList.Length; i++)
                    {
                        char c = i < paramList.Length ? paramList[i] : ',';
                        if (c == '<') { angle++; }
                        else if (c == '>' && angle > 0) { angle--; }
                        else if (c == '(') { paren++; }
                        else if (c == ')' && paren > 0) { paren--; }
                        else if (c == '[') { bracket++; }
                        else if (c == ']' && bracket > 0) { bracket--; }
                        else if (c == ',' && angle == 0 && paren == 0 && bracket == 0)
                        {
                            string part = paramList.Substring(start, i - start).Trim();
                            if (part.Length > 0)
                            {
                                item.Parameters.Add(new ParameterInformation { Label = part });
                            }
                            start = i + 1;
                        }
                    }
                }
            }
            return item;
        }

        internal static bool IsSuppressed(HlslParseResult parse, int offset)
        {
            var tokens = parse.Lex.Tokens;
            foreach (var t in tokens)
            {
                if ((t.Kind == HlslTokenKind.Directive || t.Kind == HlslTokenKind.String || t.Kind == HlslTokenKind.Character)
                    && offset >= t.Span.Start && offset <= t.Span.End)
                {
                    return true;
                }
                foreach (var trivia in t.LeadingTrivia)
                {
                    if (trivia.Kind == HlslTriviaKind.LineComment)
                    {
                        if (offset >= trivia.Span.Start && offset <= trivia.Span.End) { return true; }
                    }
                    else if (trivia.Kind == HlslTriviaKind.BlockComment)
                    {
                        if (offset >= trivia.Span.Start && (offset < trivia.Span.End || offset == trivia.Span.End && !trivia.Text.EndsWith("*/", StringComparison.Ordinal)))
                        { return true; }
                    }
                }
            }
            return false;
        }

        private enum ChainStepKind { Ident, Call, Index }
        private readonly record struct ChainStep(ChainStepKind Kind, string Name);

        internal static bool IsAfterMemberOperator(HlslParseResult parse, int offset, out string prefix, out HlslToken? receiverToken, out bool isSimpleDot)
        {
            prefix = "";
            receiverToken = null;
            isSimpleDot = false;
            var tokens = parse.Lex.Tokens;
            HlslToken? prefixToken = tokens.LastOrDefault(t => (t.Kind == HlslTokenKind.Identifier || t.Kind == HlslTokenKind.Keyword) && t.Span.Start < offset && offset <= t.Span.End);
            prefix = prefixToken == null ? "" : prefixToken.Text.Substring(0, offset - prefixToken.Span.Start);
            int before = prefixToken?.Span.Start ?? offset;
            int prevIndex = -1;
            for (int i = tokens.Count - 1; i >= 0; i--)
            {
                if (tokens[i].Kind == HlslTokenKind.EndOfFile) { continue; }
                if (tokens[i].Span.End <= before) { prevIndex = i; break; }
            }
            if (prevIndex < 0) { return false; }
            string op = tokens[prevIndex].Text;
            if (op != "." && op != "->" && op != "::") { return false; }
            if (op == "." && prevIndex >= 1 && tokens[prevIndex - 1].Kind == HlslTokenKind.Identifier)
            {
                bool chained = prevIndex >= 2 && tokens[prevIndex - 2].Text is "." or "->" or "::" or ")" or "]";
                if (!chained)
                {
                    receiverToken = tokens[prevIndex - 1];
                    isSimpleDot = true;
                }
            }
            return true;
        }

        private static bool TryExtractMemberChain(HlslParseResult parse, int offset, out string prefix, out List<ChainStep> chain)
        {
            prefix = "";
            chain = new List<ChainStep>();
            var tokens = parse.Lex.Tokens;
            HlslToken? prefixToken = tokens.LastOrDefault(t => (t.Kind == HlslTokenKind.Identifier || t.Kind == HlslTokenKind.Keyword) && t.Span.Start < offset && offset <= t.Span.End);
            prefix = prefixToken == null ? "" : prefixToken.Text.Substring(0, offset - prefixToken.Span.Start);
            int before = prefixToken?.Span.Start ?? offset;
            int dotIndex = -1;
            for (int i = tokens.Count - 1; i >= 0; i--)
            {
                if (tokens[i].Kind == HlslTokenKind.EndOfFile) { continue; }
                if (tokens[i].Span.End <= before) { dotIndex = i; break; }
            }
            if (dotIndex < 1 || tokens[dotIndex].Text != ".") { return false; }

            int idx = dotIndex - 1;
            while (idx >= 0 && chain.Count < 8)
            {
                string tok = tokens[idx].Text;
                if (tok == "]")
                {
                    int depth = 1;
                    idx--;
                    while (idx >= 0 && depth > 0)
                    {
                        if (tokens[idx].Text == "]") { depth++; }
                        else if (tokens[idx].Text == "[") { depth--; }
                        idx--;
                    }
                    if (depth != 0) { return false; }
                    chain.Add(new ChainStep(ChainStepKind.Index, ""));
                    continue;
                }
                if (tok == ")")
                {
                    int depth = 1;
                    idx--;
                    while (idx >= 0 && depth > 0)
                    {
                        if (tokens[idx].Text == ")") { depth++; }
                        else if (tokens[idx].Text == "(") { depth--; }
                        idx--;
                    }
                    if (depth != 0 || idx < 0) { return false; }
                    if (tokens[idx].Kind != HlslTokenKind.Identifier && tokens[idx].Kind != HlslTokenKind.Keyword) { return false; }
                    chain.Add(new ChainStep(ChainStepKind.Call, tokens[idx].Text));
                    idx--;
                    if (idx >= 0 && tokens[idx].Text == ".")
                    {
                        idx--;
                        continue;
                    }
                    if (idx >= 0 && tokens[idx].Text is "->" or "::") { return false; }
                    break;
                }
                if (tokens[idx].Kind == HlslTokenKind.Identifier)
                {
                    chain.Add(new ChainStep(ChainStepKind.Ident, tokens[idx].Text));
                    idx--;
                    if (idx >= 0 && tokens[idx].Text == ".")
                    {
                        idx--;
                        continue;
                    }
                    if (idx >= 0 && tokens[idx].Text is "->" or "::") { return false; }
                    break;
                }
                return false;
            }

            if (chain.Count == 0) { return false; }
            chain.Reverse();
            return chain[0].Kind is ChainStepKind.Ident or ChainStepKind.Call;
        }

        internal static Result? CompleteMembers(
            DocumentAnalysis analysis,
            int offset,
            DocumentStore documents,
            WorkspaceFileProvider files,
            IncludeConfiguration? configuration,
            CancellationToken cancellation)
        {
            var parse = ParseAt(analysis, offset);
            if (parse == null || IsSuppressed(parse, offset)) { return null; }
            if (!TryExtractMemberChain(parse, offset, out string prefix, out var chain))
            {
                return null;
            }

            var localSummaries = LocalSummaries(analysis, parse, cancellation);
            List<FileSummary>? includedSummaries = null;
            DependencySnapshot? reads = null;

            List<FileSummary> GetIncludedSummaries()
            {
                if (includedSummaries != null) { return includedSummaries; }
                includedSummaries = new List<FileSummary>();
                if (configuration != null)
                {
                    reads = new DependencySnapshot(files, captureReadFailures: false);
                    foreach (var inc in WalkIncludedSummaries(analysis, parse, documents, files, configuration, reads, cancellation))
                    {
                        includedSummaries.Add(inc);
                    }
                    if (reads.Paths.Count == 0) { reads = null; }
                }
                return includedSummaries;
            }

            string? LookupStructFieldType(string structTypeName, string fieldName)
            {
                string bareStruct = BuiltinMemberCompletion.StripGenericArgs(structTypeName);
                foreach (var s in localSummaries)
                {
                    if (s.Structs.TryGetValue(bareStruct, out var list))
                    {
                        foreach (var (name, type) in list)
                        {
                            if (name == fieldName) { return ExtractFullTypeName(type); }
                        }
                    }
                }
                foreach (var s in GetIncludedSummaries())
                {
                    if (s.Structs.TryGetValue(bareStruct, out var list))
                    {
                        foreach (var (name, type) in list)
                        {
                            if (name == fieldName) { return ExtractFullTypeName(type); }
                        }
                    }
                }
                return null;
            }

            string? LookupFunctionReturnType(string funcName)
            {
                // Vector/matrix constructors like float3(...), half4x4(...), real3(...)
                if (BuiltinMemberCompletion.IsBuiltinNumericType(funcName)) { return funcName; }
                foreach (var s in localSummaries)
                {
                    foreach (var (name, sig) in s.Functions)
                    {
                        if (name == funcName) { return ExtractReturnTypeFromSignature(sig, funcName); }
                    }
                }
                foreach (var s in GetIncludedSummaries())
                {
                    foreach (var (name, sig) in s.Functions)
                    {
                        if (name == funcName) { return ExtractReturnTypeFromSignature(sig, funcName); }
                    }
                }
                return null;
            }

            string? currentType = null;
            if (chain[0].Kind == ChainStepKind.Ident)
            {
                currentType = ResolveReceiverType(analysis, parse, offset, chain[0].Name, cancellation);
                if (string.IsNullOrEmpty(currentType))
                {
                    foreach (var s in GetIncludedSummaries())
                    {
                        foreach (var (name, typeText) in s.Globals)
                        {
                            if (name == chain[0].Name) { currentType = ExtractFullTypeName(typeText); break; }
                        }
                        if (!string.IsNullOrEmpty(currentType)) { break; }
                    }
                }
            }
            else if (chain[0].Kind == ChainStepKind.Call)
            {
                currentType = LookupFunctionReturnType(chain[0].Name);
            }

            for (int stepIdx = 1; stepIdx < chain.Count && !string.IsNullOrEmpty(currentType); stepIdx++)
            {
                cancellation.ThrowIfCancellationRequested();
                var step = chain[stepIdx];
                if (step.Kind == ChainStepKind.Index)
                {
                    currentType = BuiltinMemberCompletion.TryProjectIndexType(currentType, out string elemType) ? elemType : null;
                }
                else if (step.Kind == ChainStepKind.Ident)
                {
                    if (BuiltinMemberCompletion.TryProjectMemberType(currentType, step.Name, out string projected))
                    {
                        currentType = projected;
                    }
                    else
                    {
                        currentType = LookupStructFieldType(currentType, step.Name);
                    }
                }
                else
                {
                    // Method call on a receiver (e.g. tex.Load(...), query.WorldRayOrigin())
                    currentType = null;
                }
            }

            if (string.IsNullOrEmpty(currentType)) { return null; }

            var builtin = BuiltinMemberCompletion.TryComplete(currentType, prefix);
            if (builtin != null)
            {
                return new Result(builtin, reads);
            }

            string typeName = BuiltinMemberCompletion.StripGenericArgs(currentType);
            if (string.IsNullOrEmpty(typeName) || IsNonStructType(typeName)) { return null; }

            var fields = new Dictionary<string, string>(StringComparer.Ordinal);
            void CollectFromSummary(FileSummary summary)
            {
                if (summary.Structs.TryGetValue(typeName, out var list))
                {
                    foreach (var (name, type) in list)
                    {
                        fields.TryAdd(name, type);
                    }
                }
            }

            // 1. Current document (entry + any HLSLINCLUDE/CGINCLUDE blocks in .shader).
            foreach (var localSummary in localSummaries)
            {
                CollectFromSummary(localSummary);
            }

            // 2. Transitive #include closure if not yet found (or to merge fields across includes).
            if (fields.Count == 0 && configuration != null)
            {
                foreach (var incSummary in GetIncludedSummaries())
                {
                    CollectFromSummary(incSummary);
                    if (fields.Count > 0) { break; }
                }
            }

            if (fields.Count == 0) { return null; }

            var items = new List<CompletionItem>();
            foreach (var kv in fields)
            {
                if (MatchesPrefix(kv.Key, prefix, out _))
                {
                    items.Add(new CompletionItem
                    {
                        Label = kv.Key,
                        Kind = 5,
                        Detail = kv.Value + " " + kv.Key
                    });
                }
            }
            items.Sort((a, b) => CompareRank(a.Label, b.Label, prefix));
            return new Result(new CompletionList { Items = items }, reads);
        }

        internal static Result? CompleteNames(
            DocumentAnalysis analysis,
            int offset,
            DocumentStore documents,
            WorkspaceFileProvider files,
            IncludeConfiguration? configuration,
            CompletionList existing,
            bool strictAccepted,
            CancellationToken cancellation)
        {
            var parse = ParseAt(analysis, offset);
            if (parse == null || IsSuppressed(parse, offset)) { return null; }
            if (IsAfterMemberOperator(parse, offset, out string prefix, out _, out _)) { return null; }

            // When strict completion already succeeded on an Accepted route, only enrich with
            // HLSL keywords/types and HLSL intrinsics matching prefix (preserving strict test counts).
            if (strictAccepted && existing.Items.Count > 0)
            {
                if (existing.IsIncomplete || existing.Items.Count >= MaxItems) { return null; }
                var seenStrict = new HashSet<string>(existing.Items.Select(i => i.Label), StringComparer.Ordinal);
                var enriched = new List<CompletionItem>(existing.Items);
                bool changed = false;
                foreach (string kw in HlslKeywordsAndTypes)
                {
                    if (enriched.Count >= MaxItems) { break; }
                    if (kw.StartsWith(prefix, StringComparison.Ordinal) && seenStrict.Add(kw))
                    {
                        enriched.Add(new CompletionItem { Label = kw, Kind = 14, Detail = "HLSL keyword/type" });
                        changed = true;
                    }
                }
                foreach (var (name, sig) in IntrinsicDocumentation.AllIntrinsics())
                {
                    if (enriched.Count >= MaxItems) { break; }
                    if (name.StartsWith(prefix, StringComparison.Ordinal) && seenStrict.Add(name))
                    {
                        enriched.Add(new CompletionItem { Label = name, Kind = 3, Detail = sig });
                        changed = true;
                    }
                }
                return changed ? new Result(new CompletionList { IsIncomplete = existing.IsIncomplete, Items = enriched }, null) : null;
            }

            // Degraded / mid-typing fallback: build comprehensive completion list from:
            // 1. existing items, 2. enclosing function locals/params, 3. current document declarations,
            // 4. transitive #include declarations, 5. HLSL keywords/types, 6. HLSL intrinsics.
            var candidates = new List<(CompletionItem Item, int Priority, int MatchRank)>();
            var seen = new HashSet<string>(StringComparer.Ordinal);

            void TryAdd(string label, int kind, string detail, int priority)
            {
                if (string.IsNullOrEmpty(label) || !seen.Add(label)) { return; }
                if (!MatchesPrefix(label, prefix, out int matchRank)) { return; }
                candidates.Add((new CompletionItem { Label = label, Kind = kind, Detail = detail }, priority, matchRank));
            }

            foreach (var item in existing.Items)
            {
                TryAdd(item.Label, item.Kind, item.Detail ?? "", 0);
            }

            // 1. Enclosing function parameters & local variables (works even mid-typing without ';').
            foreach (var (localName, localType) in CollectEnclosingLocals(parse, offset, cancellation))
            {
                TryAdd(localName, 6, localType + " " + localName, 1);
            }

            // 2. Current document top-level declarations (and HLSLINCLUDE/CGINCLUDE blocks).
            foreach (var localSummary in LocalSummaries(analysis, parse, cancellation))
            {
                AddSummaryCandidates(localSummary, basePriority: 2, TryAdd);
            }

            // 3. Transitive #include declarations (cached per file stat/overlay identity).
            DependencySnapshot? reads = null;
            if (configuration != null)
            {
                reads = new DependencySnapshot(files, captureReadFailures: false);
                foreach (var incSummary in WalkIncludedSummaries(analysis, parse, documents, files, configuration, reads, cancellation))
                {
                    AddSummaryCandidates(incSummary, basePriority: 3, TryAdd);
                }
                if (reads.Paths.Count == 0) { reads = null; }
            }

            // 4. HLSL keywords & types.
            foreach (string kw in HlslKeywordsAndTypes)
            {
                TryAdd(kw, 14, "HLSL keyword/type", 4);
            }

            // 5. HLSL intrinsics.
            foreach (var (name, sig) in IntrinsicDocumentation.AllIntrinsics())
            {
                TryAdd(name, 3, sig, 5);
            }

            candidates.Sort((a, b) =>
            {
                int cmp = a.MatchRank.CompareTo(b.MatchRank);
                if (cmp != 0) { return cmp; }
                cmp = a.Priority.CompareTo(b.Priority);
                if (cmp != 0) { return cmp; }
                return string.Compare(a.Item.Label, b.Item.Label, StringComparison.OrdinalIgnoreCase);
            });

            bool truncated = candidates.Count > MaxItems;
            var items = truncated
                ? candidates.Take(MaxItems).Select(c => c.Item).ToList()
                : candidates.Select(c => c.Item).ToList();
            return new Result(new CompletionList { IsIncomplete = truncated, Items = items }, reads);
        }

        private static void AddSummaryCandidates(FileSummary summary, int basePriority, Action<string, int, string, int> add)
        {
            foreach (var (name, sig) in summary.Functions) { add(name, 3, sig, basePriority); }
            foreach (var structName in summary.Structs.Keys) { add(structName, 22, "struct " + structName, basePriority); }
            foreach (var (name, type) in summary.Globals) { add(name, 6, type + " " + name, basePriority); }
            foreach (var (name, detail) in summary.Macros) { add(name, 12, detail, basePriority + 1); }
        }

        private static bool MatchesPrefix(string label, string prefix, out int matchRank)
        {
            if (prefix.Length == 0) { matchRank = 0; return true; }
            if (label.StartsWith(prefix, StringComparison.Ordinal)) { matchRank = 0; return true; }
            if (label.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) { matchRank = 1; return true; }
            if (prefix.Length >= 2 && label.IndexOf(prefix, StringComparison.OrdinalIgnoreCase) >= 0) { matchRank = 2; return true; }
            matchRank = 3;
            return false;
        }

        private static int CompareRank(string left, string right, string prefix)
        {
            MatchesPrefix(left, prefix, out int lr);
            MatchesPrefix(right, prefix, out int rr);
            int cmp = lr.CompareTo(rr);
            return cmp != 0 ? cmp : string.Compare(left, right, StringComparison.OrdinalIgnoreCase);
        }

        private static HlslParseResult? ParseAt(DocumentAnalysis analysis, int offset)
        {
            if (analysis.Hlsl != null) { return analysis.Hlsl; }
            foreach (var embedded in analysis.EmbeddedHlsl)
            {
                if (offset >= embedded.Program.ContentSpan.Start &&
                    (offset < embedded.Program.ContentSpan.End || !embedded.Program.IsTerminated && offset == embedded.Program.ContentSpan.End))
                {
                    return embedded.Parse;
                }
            }
            return null;
        }

        private static List<FileSummary> LocalSummaries(DocumentAnalysis analysis, HlslParseResult activeParse, CancellationToken cancellation)
        {
            var summaries = new List<FileSummary> { GetOrSummarizeParse(activeParse, cancellation) };
            if (analysis.EmbeddedHlsl.Count > 1)
            {
                foreach (var embedded in analysis.EmbeddedHlsl)
                {
                    if (ReferenceEquals(embedded.Parse, activeParse) || embedded.Parse == null) { continue; }
                    if (embedded.Program.Kind is ShaderLabNodeKind.HlslInclude or ShaderLabNodeKind.CgInclude)
                    {
                        summaries.Add(GetOrSummarizeParse(embedded.Parse, cancellation));
                    }
                }
            }
            return summaries;
        }

        private static FileSummary GetOrSummarizeParse(HlslParseResult parse, CancellationToken cancellation)
        {
            if (ParseSummaryCache.TryGetValue(parse, out var cached)) { return cached; }
            var built = SummarizeParse(parse, 0, 0, cancellation);
            ParseSummaryCache.AddOrUpdate(parse, built);
            return built;
        }

        private static IEnumerable<FileSummary> WalkIncludedSummaries(
            DocumentAnalysis analysis,
            HlslParseResult activeParse,
            DocumentStore documents,
            WorkspaceFileProvider files,
            IncludeConfiguration configuration,
            DependencySnapshot reads,
            CancellationToken cancellation)
        {
            if (!Uri.TryCreate(analysis.Document.Uri, UriKind.Absolute, out var rootUri) || !rootUri.IsFile)
            {
                yield break;
            }
            string rootPath = WorkspaceFileProvider.Normalize(rootUri.LocalPath);
            var openOverlays = new Dictionary<string, TextSnapshot>(WorkspaceFileProvider.PathComparer);
            foreach (var doc in documents.CaptureAll())
            {
                if (Uri.TryCreate(doc.Uri, UriKind.Absolute, out var docUri) && docUri.IsFile)
                {
                    openOverlays[WorkspaceFileProvider.Normalize(docUri.LocalPath)] = doc.Snapshot;
                }
            }

            lock (CacheLock)
            {
                if (!ReferenceEquals(CachedIncludeConfig, configuration))
                {
                    IncludePathCache.Clear();
                    CachedIncludeConfig = configuration;
                }
            }

            IncludeResolver? resolver = null;
            var visited = new HashSet<string>(WorkspaceFileProvider.PathComparer) { rootPath };
            var queue = new Queue<(string CurrentPath, List<(string Target, bool Angled)> Includes)>();

            var initialIncludes = new List<(string Target, bool Angled)>();
            foreach (var localSummary in LocalSummaries(analysis, activeParse, cancellation))
            {
                initialIncludes.AddRange(localSummary.Includes);
            }
            queue.Enqueue((rootPath, initialIncludes));

            int fileCount = 0;
            long totalChars = 0;
            while (queue.Count > 0 && fileCount < MaxFiles)
            {
                cancellation.ThrowIfCancellationRequested();
                var (currentPath, includes) = queue.Dequeue();
                string currentDir = Path.GetDirectoryName(currentPath) ?? "";
                foreach (var (target, angled) in includes)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (fileCount >= MaxFiles) { yield break; }

                    string? resolvedPath = null;
                    lock (CacheLock)
                    {
                        IncludePathCache.TryGetValue((currentDir, target, angled), out resolvedPath);
                    }

                    FileSummary? summary = null;
                    if (resolvedPath != null)
                    {
                        if (!visited.Add(resolvedPath)) { continue; }
                        if (openOverlays.TryGetValue(resolvedPath, out var openSnap))
                        {
                            totalChars += openSnap.Length;
                            if (totalChars > MaxTotalChars) { yield break; }
                            fileCount++;
                            summary = GetOrBuildOverlaySummary(resolvedPath, openSnap, cancellation);
                        }
                        else if (TryGetCachedDiskSummary(resolvedPath, out var cachedDisk, out bool exists))
                        {
                            totalChars += cachedDisk.Text.Length;
                            if (totalChars > MaxTotalChars) { yield break; }
                            fileCount++;
                            summary = cachedDisk;
                        }
                        else if (exists)
                        {
                            var diskFile = files.Read(resolvedPath);
                            if (diskFile != null)
                            {
                                totalChars += diskFile.Snapshot.Length;
                                if (totalChars > MaxTotalChars) { yield break; }
                                fileCount++;
                                summary = BuildAndCacheDiskSummary(resolvedPath, diskFile.Snapshot, cancellation);
                            }
                        }
                        else
                        {
                            // Cached target disappeared on disk; evict and fall through to resolver.
                            visited.Remove(resolvedPath);
                            lock (CacheLock) { IncludePathCache.Remove((currentDir, target, angled)); }
                            resolvedPath = null;
                        }
                    }

                    if (resolvedPath == null)
                    {
                        resolver ??= new IncludeResolver(files);
                        IncludeResolution resolution;
                        try
                        {
                            resolution = resolver.Resolve(currentPath, target, angled, configuration, reads, cancellation);
                        }
                        catch (WorkspaceResourceLimitException)
                        {
                            continue;
                        }
                        if (resolution.File == null) { continue; }
                        resolvedPath = resolution.File.Path;
                        lock (CacheLock)
                        {
                            if (IncludePathCache.Count >= MaxCachedIncludePaths) { IncludePathCache.Clear(); }
                            IncludePathCache[(currentDir, target, angled)] = resolvedPath;
                        }
                        if (!visited.Add(resolvedPath)) { continue; }
                        totalChars += resolution.File.Snapshot.Length;
                        if (totalChars > MaxTotalChars) { yield break; }
                        fileCount++;
                        summary = resolution.File.IsOverlay
                            ? GetOrBuildOverlaySummary(resolvedPath, resolution.File.Snapshot, cancellation)
                            : BuildAndCacheDiskSummary(resolvedPath, resolution.File.Snapshot, cancellation);
                    }

                    if (summary == null) { continue; }
                    yield return summary;
                    if (summary.Includes.Count > 0)
                    {
                        queue.Enqueue((resolvedPath, summary.Includes));
                    }
                }
            }
        }

        private static bool TryGetCachedDiskSummary(string path, out FileSummary summary, out bool exists)
        {
            summary = null!;
            var info = new FileInfo(path);
            exists = info.Exists;
            if (!exists) { return false; }
            long ticks = info.LastWriteTimeUtc.Ticks;
            long len = info.Length;
            lock (CacheLock)
            {
                if (SummaryCache.TryGetValue(path, out var cached) &&
                    cached.LastWriteTicks == ticks && cached.FileLength == len && ticks != 0)
                {
                    summary = cached;
                    return true;
                }
            }
            return false;
        }

        private static FileSummary? GetOrBuildOverlaySummary(string path, TextSnapshot snapshot, CancellationToken cancellation)
        {
            lock (CacheLock)
            {
                if (SummaryCache.TryGetValue(path, out var cached) &&
                    (ReferenceEquals(cached.Text, snapshot.Text) ||
                     cached.Text.Length == snapshot.Length && string.Equals(cached.Text, snapshot.Text, StringComparison.Ordinal)))
                {
                    return cached;
                }
            }

            HlslParseResult parsed;
            try { parsed = HlslParser.Parse(snapshot, cancellation); }
            catch (ArgumentException) { return null; }

            var built = SummarizeParse(parsed, 0, 0, cancellation);
            lock (CacheLock)
            {
                if (SummaryCache.Count >= MaxCachedFiles) { SummaryCache.Clear(); }
                SummaryCache[path] = built;
            }
            return built;
        }

        private static FileSummary? BuildAndCacheDiskSummary(string path, TextSnapshot snapshot, CancellationToken cancellation)
        {
            long ticks = 0;
            long len = 0;
            try
            {
                var info = new FileInfo(path);
                if (info.Exists) { ticks = info.LastWriteTimeUtc.Ticks; len = info.Length; }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }

            lock (CacheLock)
            {
                if (SummaryCache.TryGetValue(path, out var cached) &&
                    cached.Text.Length == snapshot.Length &&
                    string.Equals(cached.Text, snapshot.Text, StringComparison.Ordinal))
                {
                    if (ticks != 0 && (cached.LastWriteTicks != ticks || cached.FileLength != len))
                    {
                        SummaryCache[path] = new FileSummary
                        {
                            Text = cached.Text,
                            LastWriteTicks = ticks,
                            FileLength = len,
                            Structs = cached.Structs,
                            Functions = cached.Functions,
                            Globals = cached.Globals,
                            Macros = cached.Macros,
                            Includes = cached.Includes
                        };
                    }
                    return cached;
                }
            }

            HlslParseResult parsed;
            try { parsed = HlslParser.Parse(snapshot, cancellation); }
            catch (ArgumentException) { return null; }

            var built = SummarizeParse(parsed, ticks, len, cancellation);
            lock (CacheLock)
            {
                if (SummaryCache.Count >= MaxCachedFiles) { SummaryCache.Clear(); }
                SummaryCache[path] = built;
            }
            return built;
        }

        private static FileSummary SummarizeParse(HlslParseResult parse, long lastWriteTicks, long fileLength, CancellationToken cancellation)
        {
            var text = parse.Lex.Source.Document.Text;
            var structs = new Dictionary<string, List<(string Name, string Type)>>(StringComparer.Ordinal);
            var functions = new List<(string Name, string Signature)>();
            var globals = new List<(string Name, string Type)>();
            var macros = new List<(string Name, string Detail)>();
            var includes = new List<(string Target, bool Angled)>();

            foreach (var directive in parse.Lex.Directives)
            {
                cancellation.ThrowIfCancellationRequested();
                if (directive.Name is "include" or "include_with_pragmas")
                {
                    string arg = text.Substring(directive.ArgumentsSpan.Start, directive.ArgumentsSpan.Length).Trim();
                    bool angled = arg.StartsWith("<", StringComparison.Ordinal);
                    char close = angled ? '>' : '"';
                    int end = arg.Length > 1 ? arg.IndexOf(close, 1) : -1;
                    if ((angled || arg.StartsWith("\"", StringComparison.Ordinal)) && end > 1)
                    {
                        includes.Add((arg.Substring(1, end - 1), angled));
                    }
                }
                else if (directive.Name == "define")
                {
                    string raw = text.Substring(directive.ArgumentsSpan.Start, directive.ArgumentsSpan.Length).Trim();
                    if (raw.Length == 0) { continue; }
                    int end = 0;
                    while (end < raw.Length && (char.IsLetterOrDigit(raw[end]) || raw[end] == '_')) { end++; }
                    if (end == 0) { continue; }
                    string macroName = raw.Substring(0, end);
                    string detail = "#define " + (raw.Length > 80 ? raw.Substring(0, 80) + "..." : raw);
                    macros.Add((macroName, detail));
                }
            }

            void VisitTopLevel(HlslNode container)
            {
                foreach (var element in container.Elements)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (element is not HlslNode node) { continue; }
                    if (node.Kind == HlslNodeKind.Struct)
                    {
                        var structTokens = node.Elements.OfType<HlslToken>().ToArray();
                        HlslToken? nameTok = structTokens.Length >= 2 ? structTokens[1] : null;
                        if (nameTok == null || nameTok.IsMissing || nameTok.Kind != HlslTokenKind.Identifier) { continue; }
                        if (!structs.TryGetValue(nameTok.Text, out var fieldList))
                        {
                            fieldList = new List<(string Name, string Type)>();
                            structs[nameTok.Text] = fieldList;
                        }
                        foreach (var field in node.Elements.OfType<HlslNode>().Where(n => n.Kind == HlslNodeKind.Declaration))
                        {
                            if (field.Elements.Count >= 2 &&
                                field.Elements[0] is HlslNode typeNode && typeNode.Kind == HlslNodeKind.Type &&
                                field.Elements[1] is HlslToken id && !id.IsMissing && id.Kind == HlslTokenKind.Identifier)
                            {
                                string fieldType = CompactWhitespace(text.Substring(typeNode.Span.Start, typeNode.Span.Length));
                                fieldList.Add((id.Text, fieldType));
                            }
                        }
                    }
                    else if (node.Kind == HlslNodeKind.Function)
                    {
                        if (node.Elements.Count >= 2 &&
                            node.Elements[0] is HlslNode typeNode && typeNode.Kind == HlslNodeKind.Type &&
                            node.Elements[1] is HlslToken id && !id.IsMissing && id.Kind == HlslTokenKind.Identifier)
                        {
                            // Signature up to closing ')' of parameter list.
                            int sigEnd = id.Span.End;
                            foreach (var el in node.Elements)
                            {
                                if (el is HlslToken t && t.Text == ")") { sigEnd = t.Span.End; break; }
                            }
                            string sig = sigEnd > typeNode.Span.Start && sigEnd - typeNode.Span.Start <= 240
                                ? CompactWhitespace(text.Substring(typeNode.Span.Start, sigEnd - typeNode.Span.Start))
                                : CompactWhitespace(text.Substring(typeNode.Span.Start, typeNode.Span.Length)) + " " + id.Text + "(...)";
                            functions.Add((id.Text, sig));
                        }
                    }
                    else if (node.Kind == HlslNodeKind.Declaration)
                    {
                        if (node.Elements.Count >= 2 &&
                            node.Elements[0] is HlslNode typeNode && typeNode.Kind == HlslNodeKind.Type &&
                            node.Elements[1] is HlslToken id && !id.IsMissing && id.Kind == HlslTokenKind.Identifier)
                        {
                            string typeStr = CompactWhitespace(text.Substring(typeNode.Span.Start, typeNode.Span.Length));
                            if (HasArrayDeclarator(node)) { typeStr += "[]"; }
                            globals.Add((id.Text, typeStr));
                        }
                    }
                    else if (node.Kind == HlslNodeKind.ConstantBuffer)
                    {
                        VisitTopLevel(node);
                    }
                }
            }

            VisitTopLevel(parse.Root);
            CollectUnityMacroGlobals(parse.Lex.Tokens, globals, cancellation);
            return new FileSummary
            {
                Text = text,
                LastWriteTicks = lastWriteTicks,
                FileLength = fileLength,
                Structs = structs,
                Functions = functions,
                Globals = globals,
                Macros = macros,
                Includes = includes
            };
        }

        private static string? ResolveReceiverType(
            DocumentAnalysis analysis,
            HlslParseResult parse,
            int offset,
            string receiverName,
            CancellationToken cancellation)
        {
            // 1. Check enclosing function parameters and locals (AST + lexical fallback).
            string? found = null;
            foreach (var (name, typeText) in CollectEnclosingLocals(parse, offset, cancellation))
            {
                if (name == receiverName) { found = ExtractFullTypeName(typeText); }
            }
            if (!string.IsNullOrEmpty(found)) { return found; }

            // 2. Check top-level globals in current document (and HLSLINCLUDE/CGINCLUDE).
            foreach (var summary in LocalSummaries(analysis, parse, cancellation))
            {
                foreach (var (name, typeText) in summary.Globals)
                {
                    if (name == receiverName) { return ExtractFullTypeName(typeText); }
                }
            }
            return null;
        }

        private static bool HasArrayDeclarator(HlslNode declaration)
        {
            foreach (var el in declaration.Elements)
            {
                if (el is HlslToken t && t.Text == "[") { return true; }
                if (el is HlslNode n && n.Kind == HlslNodeKind.Annotation && n.Elements.Count > 0 &&
                    n.Elements[0] is HlslToken first && first.Text == "[") { return true; }
            }
            return false;
        }

        private static void CollectUnityMacroGlobals(IReadOnlyList<HlslToken> tokens, List<(string Name, string Type)> globals, CancellationToken cancellation)
        {
            for (int i = 0; i + 3 < tokens.Count; i++)
            {
                cancellation.ThrowIfCancellationRequested();
                if (tokens[i].Kind != HlslTokenKind.Identifier || tokens[i + 1].Text != "(") { continue; }
                string macro = tokens[i].Text;
                string? singleArgType = macro switch
                {
                    "TEXTURE2D" or "TEXTURE2D_X" or "TEXTURE2D_FLOAT" or "TEXTURE2D_HALF" or "TEXTURE2D_SHADOW"
                        or "TEXTURE2D_X_FLOAT" or "TEXTURE2D_X_HALF" or "TEXTURE2D_X_UINT" or "TEXTURE2D_X_INT" => "Texture2D",
                    "TEXTURE2D_ARRAY" or "TEXTURE2D_ARRAY_SHADOW" => "Texture2DArray",
                    "TEXTURE3D" => "Texture3D",
                    "TEXTURECUBE" or "TEXTURECUBE_SHADOW" => "TextureCube",
                    "TEXTURECUBE_ARRAY" => "TextureCubeArray",
                    "SAMPLER" => "SamplerState",
                    "SAMPLER_CMP" => "SamplerComparisonState",
                    _ => null
                };
                if (singleArgType != null &&
                    tokens[i + 2].Kind == HlslTokenKind.Identifier &&
                    tokens[i + 3].Text == ")")
                {
                    globals.Add((tokens[i + 2].Text, singleArgType));
                    i += 3;
                    continue;
                }

                // Two-argument macros: TEXTURE2D_MS(type, name), RW_TEXTURE2D(type, name), etc.
                string? twoArgPrefix = macro switch
                {
                    "TEXTURE2D_MS" or "TEXTURE2D_X_MS" => "Texture2DMS",
                    "TEXTURE2D_ARRAY_MS" => "Texture2DMSArray",
                    "RW_TEXTURE2D" or "RW_TEXTURE2D_X" => "RWTexture2D",
                    "RW_TEXTURE2D_ARRAY" => "RWTexture2DArray",
                    "RW_TEXTURE3D" => "RWTexture3D",
                    _ => null
                };
                if (twoArgPrefix != null && i + 5 < tokens.Count &&
                    (tokens[i + 2].Kind == HlslTokenKind.Identifier || tokens[i + 2].Kind == HlslTokenKind.Keyword) &&
                    tokens[i + 3].Text == "," &&
                    tokens[i + 4].Kind == HlslTokenKind.Identifier &&
                    tokens[i + 5].Text == ")")
                {
                    globals.Add((tokens[i + 4].Text, $"{twoArgPrefix}<{tokens[i + 2].Text}>"));
                    i += 5;
                }
            }
        }

        private static List<(string Name, string Type)> CollectEnclosingLocals(HlslParseResult parse, int offset, CancellationToken cancellation)
        {
            var results = new List<(string Name, string Type)>();
            var text = parse.Lex.Source.Document.Text;
            HlslNode? fn = FindEnclosingFunction(parse.Root, offset);
            if (fn != null)
            {
                var stack = new Stack<HlslNode>();
                stack.Push(fn);
                while (stack.Count > 0)
                {
                    cancellation.ThrowIfCancellationRequested();
                    var node = stack.Pop();
                    if (node.Kind is HlslNodeKind.Parameter or HlslNodeKind.Declaration)
                    {
                        if (node.Span.Start < offset &&
                            node.Elements.Count >= 2 &&
                            node.Elements[0] is HlslNode typeNode && typeNode.Kind == HlslNodeKind.Type &&
                            node.Elements[1] is HlslToken id && !id.IsMissing && id.Kind == HlslTokenKind.Identifier &&
                            id.Span.End <= offset)
                        {
                            string typeStr = CompactWhitespace(text.Substring(typeNode.Span.Start, typeNode.Span.Length));
                            if (HasArrayDeclarator(node)) { typeStr += "[]"; }
                            results.Add((id.Text, typeStr));
                        }
                    }
                    foreach (var child in node.Elements.OfType<HlslNode>())
                    {
                        if (child.Span.Start < offset) { stack.Push(child); }
                    }
                }
            }

            // Lexical fallback inside the enclosing function (or backwards from offset) so mid-typing
            // syntax errors that cut off a function AST node still preserve earlier local/param types.
            var tokens = parse.Lex.Tokens;
            int scanStart = fn?.Span.Start ?? Math.Max(0, offset - 8192);
            int idxStart = 0;
            for (int i = 0; i < tokens.Count; i++)
            {
                if (tokens[i].Span.Start >= scanStart) { idxStart = i; break; }
            }
            var seen = new HashSet<string>(results.Select(r => r.Name), StringComparer.Ordinal);
            for (int i = idxStart; i + 1 < tokens.Count; i++)
            {
                cancellation.ThrowIfCancellationRequested();
                var cur = tokens[i];
                if (cur.Span.Start >= offset) { break; }
                var next = tokens[i + 1];
                if (next.Span.End > offset) { break; }
                if ((cur.Kind == HlslTokenKind.Identifier || cur.Kind == HlslTokenKind.Keyword) &&
                    next.Kind == HlslTokenKind.Identifier &&
                    !TypeModifiers.Contains(cur.Text) &&
                    !IsControlKeyword(cur.Text))
                {
                    // Must be preceded by statement/param delimiter or type modifier (not '.', '=', '+', etc.).
                    bool validLead = i == 0 || tokens[i - 1].Text is ";" or "{" or "}" or "(" or "," || TypeModifiers.Contains(tokens[i - 1].Text) || tokens[i - 1].Kind == HlslTokenKind.Directive;
                    // Must be followed by ';', '=', ',', ')', '[', or ':' (not '(' which would be a function declaration).
                    bool validFollow = i + 2 < tokens.Count && tokens[i + 2].Text is ";" or "=" or "," or ")" or "[" or ":";
                    if (validLead && validFollow && seen.Add(next.Text))
                    {
                        string localType = tokens[i + 2].Text == "[" ? cur.Text + "[]" : cur.Text;
                        results.Add((next.Text, localType));
                    }
                }
            }
            return results;
        }

        private static HlslNode? FindEnclosingFunction(HlslNode root, int offset)
        {
            foreach (var child in root.Elements.OfType<HlslNode>())
            {
                if (child.Span.Start <= offset && offset <= child.Span.End)
                {
                    if (child.Kind == HlslNodeKind.Function) { return child; }
                    var nested = FindEnclosingFunction(child, offset);
                    if (nested != null) { return nested; }
                }
            }
            return null;
        }

        private static string? ExtractFullTypeName(string typeText)
        {
            if (string.IsNullOrWhiteSpace(typeText)) { return null; }
            string trimmed = typeText.Trim();
            // Strip leading type modifiers (const, static, in, out, row_major, etc.) while preserving generic arguments <...> and [].
            while (true)
            {
                int sp = trimmed.IndexOf(' ');
                if (sp <= 0) { break; }
                string first = trimmed.Substring(0, sp);
                if (TypeModifiers.Contains(first))
                {
                    trimmed = trimmed.Substring(sp + 1).TrimStart();
                    continue;
                }
                break;
            }
            return trimmed.Length > 0 ? trimmed : null;
        }

        private static string? ExtractReturnTypeFromSignature(string signature, string funcName)
        {
            int idx = signature.IndexOf(funcName + "(", StringComparison.Ordinal);
            if (idx <= 0) { idx = signature.IndexOf(" " + funcName, StringComparison.Ordinal); }
            if (idx <= 0) { return null; }
            return ExtractFullTypeName(signature.Substring(0, idx));
        }

        private static string? ExtractCoreTypeName(string typeText)
        {
            var parts = typeText.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            for (int i = parts.Length - 1; i >= 0; i--)
            {
                string part = parts[i];
                if (!TypeModifiers.Contains(part))
                {
                    int generic = part.IndexOf('<');
                    return generic > 0 ? part.Substring(0, generic) : part;
                }
            }
            return null;
        }

        private static bool IsNonStructType(string name)
        {
            if (NonStructTypeNames.Contains(name)) { return true; }
            if (name.StartsWith("Texture", StringComparison.Ordinal) || name.StartsWith("RW", StringComparison.Ordinal) ||
                name.StartsWith("StructuredBuffer", StringComparison.Ordinal) || name.StartsWith("Buffer", StringComparison.Ordinal))
            {
                return true;
            }
            return false;
        }

        private static bool IsControlKeyword(string text)
            => text is "return" or "if" or "else" or "for" or "while" or "do" or "switch" or "case" or "default" or "break" or "continue" or "discard" or "struct" or "cbuffer" or "tbuffer";

        private static string CompactWhitespace(string raw)
        {
            var chars = new char[raw.Length];
            int count = 0;
            bool inWs = false;
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                if (char.IsWhiteSpace(c))
                {
                    if (!inWs && count > 0) { chars[count++] = ' '; inWs = true; }
                }
                else
                {
                    chars[count++] = c;
                    inWs = false;
                }
            }
            if (count > 0 && chars[count - 1] == ' ') { count--; }
            return new string(chars, 0, count);
        }
    }
}
