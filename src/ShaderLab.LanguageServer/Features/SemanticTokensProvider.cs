using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.LanguageServer.Protocol;
using ShaderLab.Semantics;
using ShaderLab.Syntax;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Text;

namespace ShaderLab.LanguageServer.Features
{
    public static class SemanticTokensProvider
    {
        private const int MaximumTokens = 16384;

        // Legend indices must stay synchronized with initialize capabilities.
        public static readonly string[] TokenTypes =
        {
            "namespace", // 0: cbuffer / tbuffer
            "type",      // 1: HLSL resource / built-in types
            "struct",    // 2: struct names
            "parameter", // 3: function parameters
            "variable",  // 4: variables
            "property",  // 5: struct fields / ShaderLab properties
            "function",  // 6: functions & HLSL intrinsics
            "macro",     // 7: macros & Unity attribute macros
            "keyword",   // 8: reserved
            "modifier",  // 9: HLSL semantics (SV_Target, POSITION, TEXCOORD0, ...)
            "comment"    // 10: inactive conditional branches
        };

        public static readonly string[] TokenModifiers =
        {
            "declaration", // bit 0 (1)
            "readonly",    // bit 1 (2)
            "deprecated"   // bit 2 (4)
        };

        private const int TypeNamespace = 0;
        private const int TypeType = 1;
        private const int TypeStruct = 2;
        private const int TypeParameter = 3;
        private const int TypeVariable = 4;
        private const int TypeProperty = 5;
        private const int TypeFunction = 6;
        private const int TypeMacro = 7;
        private const int TypeModifier = 9;
        private const int TypeComment = 10;

        private const int ModDeclaration = 1;

        private static readonly HashSet<string> ResourceTypes = new(StringComparer.Ordinal)
        {
            "Texture1D", "Texture1DArray", "Texture2D", "Texture2DArray", "Texture2DMS", "Texture2DMSArray",
            "Texture3D", "TextureCube", "TextureCubeArray", "RWTexture1D", "RWTexture1DArray", "RWTexture2D",
            "RWTexture2DArray", "RWTexture3D", "SamplerState", "SamplerComparisonState", "sampler2D", "sampler3D",
            "samplerCUBE", "Buffer", "RWBuffer", "ByteAddressBuffer", "RWByteAddressBuffer", "StructuredBuffer",
            "RWStructuredBuffer", "AppendStructuredBuffer", "ConsumeStructuredBuffer", "ConstantBuffer",
            "RaytracingAccelerationStructure"
        };

        private static readonly HashSet<string> UnityAttributeMacros = new(StringComparer.Ordinal)
        {
            "UNITY_BRANCH", "UNITY_FLATTEN", "UNITY_UNROLL", "UNITY_LOOP", "UNITY_FASTOPT",
            "UNITY_FORCECASE", "UNITY_CALL"
        };

        private readonly record struct RawToken(int Line, int Character, int Length, int Type, int Modifiers);

        public static SemanticTokens Build(DocumentAnalysis analysis, CancellationToken cancellation = default)
        {
            ArgumentNullException.ThrowIfNull(analysis);
            cancellation.ThrowIfCancellationRequested();
            var raw = new List<RawToken>();
            TextSnapshot source = analysis.Source;

            void Emit(TextSpan span, int type, int modifiers = 0)
            {
                if (span.Length <= 0 || raw.Count >= MaximumTokens) { return; }
                TextPosition start = source.GetPosition(span.Start);
                TextPosition end = source.GetPosition(span.End);
                if (start.Line != end.Line || end.Character <= start.Character) { return; }
                raw.Add(new RawToken(start.Line, start.Character, end.Character - start.Character, type, modifiers));
            }

            if (analysis.Parse != null)
            {
                CollectShaderLabProperties(analysis.Parse.Root, Emit, cancellation);
                foreach (var embedded in analysis.EmbeddedHlsl)
                {
                    if (embedded.Semantics != null)
                    {
                        CollectHlsl(analysis, embedded.Semantics, Emit, cancellation);
                    }
                }
            }
            else if (analysis.HlslSemantics != null)
            {
                CollectHlsl(analysis, analysis.HlslSemantics, Emit, cancellation);
            }

            if (raw.Count == 0) { return new SemanticTokens(); }
            raw.Sort((a, b) => a.Line != b.Line ? a.Line.CompareTo(b.Line) : a.Character.CompareTo(b.Character));

            var data = new List<int>(raw.Count * 5);
            int prevLine = 0;
            int prevChar = 0;
            int lastLine = -1;
            int lastEnd = -1;
            foreach (var tok in raw)
            {
                // Skip overlapping tokens (first sorted emission wins).
                if (tok.Line == lastLine && tok.Character < lastEnd) { continue; }
                int deltaLine = tok.Line - prevLine;
                int deltaStart = deltaLine == 0 ? tok.Character - prevChar : tok.Character;
                data.Add(deltaLine);
                data.Add(deltaStart);
                data.Add(tok.Length);
                data.Add(tok.Type);
                data.Add(tok.Modifiers);
                prevLine = tok.Line;
                prevChar = tok.Character;
                lastLine = tok.Line;
                lastEnd = tok.Character + tok.Length;
            }
            return new SemanticTokens { Data = data };
        }

        private static void CollectShaderLabProperties(ShaderLabNode root, Action<TextSpan, int, int> emit, CancellationToken cancellation)
        {
            var stack = new Stack<ShaderLabNode>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                cancellation.ThrowIfCancellationRequested();
                ShaderLabNode node = stack.Pop();
                if (node.Kind == ShaderLabNodeKind.Property)
                {
                    foreach (var el in node.Elements)
                    {
                        if (el is SyntaxToken tok && tok.Kind == SyntaxKind.IdentifierToken)
                        {
                            emit(tok.Span, TypeProperty, ModDeclaration);
                            break;
                        }
                    }
                }
                foreach (var el in node.Elements)
                {
                    if (el is ShaderLabNode child) { stack.Push(child); }
                }
            }
        }

        private static void CollectHlsl(DocumentAnalysis analysis, HlslSemanticResult semantics, Action<TextSpan, int, int> emit, CancellationToken cancellation)
        {
            var parse = semantics.Parse;
            string text = analysis.Source.Text;
            var declarations = new Dictionary<TextSpan, HlslSymbol>(semantics.Symbols.Count);
            foreach (var sym in semantics.Symbols)
            {
                declarations.TryAdd(sym.Declaration, sym);
            }
            var bindings = new Dictionary<TextSpan, HlslBinding>(semantics.Bindings.Count);
            foreach (var bind in semantics.Bindings)
            {
                bindings.TryAdd(bind.Span, bind);
            }

            // Collect #define macro names and emit their declarations.
            var definedMacros = new HashSet<string>(StringComparer.Ordinal);
            foreach (var directive in parse.Lex.Directives)
            {
                cancellation.ThrowIfCancellationRequested();
                if (directive.Name != "define") { continue; }
                int start = directive.ArgumentsSpan.Start;
                int end = directive.ArgumentsSpan.End;
                while (start < end && char.IsWhiteSpace(text[start])) { start++; }
                int nameEnd = start;
                while (nameEnd < end && (char.IsLetterOrDigit(text[nameEnd]) || text[nameEnd] == '_')) { nameEnd++; }
                if (nameEnd > start)
                {
                    string macro = text.Substring(start, nameEnd - start);
                    definedMacros.Add(macro);
                    emit(new TextSpan(start, nameEnd - start), TypeMacro, ModDeclaration);
                }
            }

            // Collect HLSL semantic annotation tokens (: SV_Target, : POSITION, : TEXCOORD0, etc.).
            var semanticAnnotations = new HashSet<TextSpan>();
            var stack = new Stack<HlslNode>();
            stack.Push(parse.Root);
            while (stack.Count > 0)
            {
                cancellation.ThrowIfCancellationRequested();
                HlslNode node = stack.Pop();
                if (node.Kind == HlslNodeKind.Annotation && node.Elements.Count >= 2 &&
                    node.Elements[0] is HlslToken colon && colon.Text == ":" &&
                    node.Elements[1] is HlslToken semTok && !semTok.IsMissing)
                {
                    semanticAnnotations.Add(semTok.Span);
                }
                foreach (var el in node.Elements)
                {
                    if (el is HlslNode child) { stack.Push(child); }
                }
            }

            // Determine active offsets if a concrete routed entry exists so inactive conditional branches can be dimmed.
            HashSet<int>? activeTokenStarts = null;
            var route = analysis.RoutedEntries.FirstOrDefault(r => r.Span.Start <= parse.Lex.Source.ContentSpan.Start && parse.Lex.Source.ContentSpan.End <= r.Span.End);
            if (route != null && route.Analysis.Status == ShaderLab.Preprocessing.GuardedAnalysisStatus.Accepted && route.Analysis.Regions.Count > 0)
            {
                activeTokenStarts = new HashSet<int>();
                foreach (var region in route.Analysis.Regions)
                {
                    cancellation.ThrowIfCancellationRequested();
                    foreach (var mapped in region.Composition.Map)
                    {
                        if (mapped.Origin.Uri == analysis.Document.Uri)
                        {
                            activeTokenStarts.Add(mapped.Origin.Span.Start);
                        }
                    }
                }
            }

            var tokens = parse.Lex.Tokens;
            for (int i = 0; i < tokens.Count; i++)
            {
                cancellation.ThrowIfCancellationRequested();
                HlslToken tok = tokens[i];
                if (tok.IsMissing || tok.Kind == HlslTokenKind.EndOfFile) { continue; }

                // Inactive branch dimming under active profile/variant (only for tokens inside a conditional branch).
                if (activeTokenStarts != null && tok.BranchPath.Count > 0 && !activeTokenStarts.Contains(tok.Span.Start) &&
                    tok.Kind is HlslTokenKind.Identifier or HlslTokenKind.Keyword)
                {
                    emit(tok.Span, TypeComment, 0);
                    continue;
                }

                if (semanticAnnotations.Contains(tok.Span))
                {
                    emit(tok.Span, TypeModifier, 0);
                    continue;
                }

                if (tok.Kind != HlslTokenKind.Identifier) { continue; }

                if (declarations.TryGetValue(tok.Span, out var decl))
                {
                    emit(tok.Span, MapSymbolKind(decl.Kind), ModDeclaration);
                    continue;
                }

                if (bindings.TryGetValue(tok.Span, out var bind) && bind.Candidates.Count > 0)
                {
                    emit(tok.Span, MapSymbolKind(bind.Candidates[0].Kind), 0);
                    continue;
                }

                if (ResourceTypes.Contains(tok.Text))
                {
                    emit(tok.Span, TypeType, 0);
                    continue;
                }

                if (definedMacros.Contains(tok.Text) || UnityAttributeMacros.Contains(tok.Text))
                {
                    emit(tok.Span, TypeMacro, 0);
                    continue;
                }

                if (i + 1 < tokens.Count && tokens[i + 1].Text == "(" && IntrinsicDocumentation.IsKnownIntrinsic(tok.Text))
                {
                    emit(tok.Span, TypeFunction, 0);
                    continue;
                }

                if (LooksLikeAllCapsMacro(tok.Text))
                {
                    emit(tok.Span, TypeMacro, 0);
                }
            }
        }

        private static int MapSymbolKind(HlslSymbolKind kind) => kind switch
        {
            HlslSymbolKind.ConstantBuffer => TypeNamespace,
            HlslSymbolKind.Structure => TypeStruct,
            HlslSymbolKind.Parameter => TypeParameter,
            HlslSymbolKind.Field => TypeProperty,
            HlslSymbolKind.Function => TypeFunction,
            _ => TypeVariable
        };

        private static bool LooksLikeAllCapsMacro(string text)
        {
            if (text.Length < 4 || !text.Contains('_')) { return false; }
            bool hasLetter = false;
            foreach (char c in text)
            {
                if (c is >= 'a' and <= 'z') { return false; }
                if (c is >= 'A' and <= 'Z') { hasLetter = true; }
            }
            return hasLetter;
        }
    }
}
