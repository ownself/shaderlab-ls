using System;
using System.Collections.Generic;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.LanguageServer.Protocol;
using ShaderLab.Syntax;

namespace ShaderLab.LanguageServer.Features
{
    public static class CompletionProvider
    {
        public static List<CompletionItem> Build(DocumentAnalysis analysis, int offset)
        {
            ArgumentNullException.ThrowIfNull(analysis);
            List<CompletionItem> result = new List<CompletionItem>();
            if (analysis.Parse == null || offset < 0 || offset > analysis.Source.Length) { return result; }
            IReadOnlyList<SyntaxToken> tokens = analysis.Parse.Lex.Tokens;
            foreach (SyntaxToken token in tokens)
            {
                foreach (SyntaxTrivia trivia in token.LeadingTrivia)
                {
                    bool comment = trivia.Kind == TriviaKind.LineComment || trivia.Kind == TriviaKind.BlockComment;
                    bool openEnd = trivia.Kind == TriviaKind.LineComment || !trivia.Text.EndsWith("*/", StringComparison.Ordinal);
                    if (comment && offset >= trivia.Span.Start && (offset < trivia.Span.End || offset == trivia.Span.End && openEnd)) { return result; }
                }
                if (token.Kind == SyntaxKind.EmbeddedCodeToken && offset >= token.Span.Start &&
                    (offset < token.Span.End || offset == analysis.Source.Length && offset == token.Span.End)) { return result; }
                if (token.Kind == SyntaxKind.StringToken && offset >= token.Span.Start &&
                    (offset < token.Span.End || offset == token.Span.End && !IsClosedString(token.Text))) { return result; }
            }

            ShaderLabNode context = FindContext(analysis.Parse.Root, offset);
            int bodyStart = 0;
            foreach (SyntaxNode element in context.Elements)
            {
                if (element is SyntaxToken token && token.Kind == SyntaxKind.OpenBraceToken && !token.IsMissing)
                { bodyStart = token.Span.End; break; }
            }
            List<SyntaxToken> segment = new List<SyntaxToken>();
            string prefix = "";
            int previousEnd = bodyStart;
            foreach (SyntaxToken token in tokens)
            {
                if (token.Span.Start < bodyStart || token.Kind == SyntaxKind.EndOfFileToken) { continue; }
                if (token.Span.Start >= offset) { break; }
                if (HasNewline(analysis.Source.Text, previousEnd, token.Span.Start)) { segment.Clear(); }
                bool numericTypePrefix = context.Kind == ShaderLabNodeKind.Properties &&
                    token.Kind == SyntaxKind.NumberToken && IsPropertyTypeSlot(segment);
                if ((IsWord(token) || numericTypePrefix) && offset <= token.Span.End)
                {
                    prefix = token.Text.Substring(0, offset - token.Span.Start);
                    previousEnd = offset;
                    break;
                }
                segment.Add(token);
                if (token.Kind == SyntaxKind.CloseBraceToken || token.Kind == SyntaxKind.OpenBraceToken) { segment.Clear(); }
                previousEnd = token.Span.End;
            }
            if (HasNewline(analysis.Source.Text, previousEnd, offset)) { segment.Clear(); }

            if (context.Kind == ShaderLabNodeKind.Properties)
            {
                if (IsOpenBracket(segment))
                {
                    Add(result, prefix, 14, "Property attribute", "HideInInspector", "NoScaleOffset", "Normal", "HDR", "Gamma", "PerRendererData", "MainTexture", "MainColor", "Toggle", "Enum", "KeywordEnum", "PowerSlider", "IntRange");
                }
                else if (IsPropertyTypeSlot(segment))
                {
                    Add(result, prefix, 14, "Property type", "Color", "Vector", "Float", "Range", "Int", "Integer", "2D", "3D", "Cube", "2DArray", "CubeArray");
                }
                return result;
            }
            if (IsOpenBracket(segment) && segment.Count > 1 && IsRenderState(segment[0].Text))
            {
                foreach (SyntaxNode element in analysis.Parse.Root.Elements)
                {
                    if (element is ShaderLabNode shader && shader.Kind == ShaderLabNodeKind.Shader &&
                        shader.Span.Start <= offset && offset <= shader.Span.End)
                    { AddPropertyNames(shader, result, prefix); break; }
                }
                return result;
            }
            // Command arguments are intentionally not treated as member positions.
            if (segment.Count != 0) { return result; }
            switch (context.Kind)
            {
                case ShaderLabNodeKind.Document:
                    Add(result, prefix, 14, "ShaderLab declaration", "Shader");
                    break;
                case ShaderLabNodeKind.Shader:
                    Add(result, prefix, 14, "Shader member", "Properties", "SubShader", "Fallback", "CustomEditor", "Dependency", "HLSLINCLUDE", "CGINCLUDE");
                    break;
                case ShaderLabNodeKind.SubShader:
                    Add(result, prefix, 14, "SubShader member", "Tags", "LOD", "Pass", "UsePass", "GrabPass", "HLSLINCLUDE", "CGINCLUDE");
                    AddRenderStates(result, prefix);
                    break;
                case ShaderLabNodeKind.Pass:
                    Add(result, prefix, 14, "Pass member", "Name", "Tags", "HLSLPROGRAM", "CGPROGRAM", "HLSLINCLUDE", "CGINCLUDE");
                    AddRenderStates(result, prefix);
                    break;
                case ShaderLabNodeKind.Stencil:
                    Add(result, prefix, 14, "Stencil command", "Ref", "ReadMask", "WriteMask", "Comp", "Pass", "Fail", "ZFail", "CompFront", "CompBack", "PassFront", "PassBack", "FailFront", "FailBack", "ZFailFront", "ZFailBack");
                    break;
            }
            return result;
        }

        private static ShaderLabNode FindContext(ShaderLabNode node, int offset)
        {
            foreach (SyntaxNode element in node.Elements)
            {
                if (element is not ShaderLabNode child) { continue; }
                SyntaxToken? open = null;
                SyntaxToken? close = null;
                foreach (SyntaxNode member in child.Elements)
                {
                    if (member is not SyntaxToken token) { continue; }
                    if (token.Kind == SyntaxKind.OpenBraceToken) { open = token; }
                    if (token.Kind == SyntaxKind.CloseBraceToken) { close = token; }
                }
                if (open != null && !open.IsMissing && close != null && open.Span.End <= offset && offset <= close.Span.Start)
                { return FindContext(child, offset); }
            }
            return node;
        }

        private static bool IsClosedString(string text)
        {
            if (text.Length < 2 || text[text.Length - 1] != '"') { return false; }
            int slashes = 0;
            for (int i = text.Length - 2; i >= 0 && text[i] == '\\'; i--) { slashes++; }
            return slashes % 2 == 0;
        }

        private static bool IsWord(SyntaxToken token)
        {
            return token.Kind == SyntaxKind.IdentifierToken || token.Kind == SyntaxKind.KeywordToken;
        }

        private static bool HasNewline(string text, int start, int end)
        {
            for (int i = start; i < end; i++) { if (text[i] == '\r' || text[i] == '\n') { return true; } }
            return false;
        }

        private static bool IsOpenBracket(List<SyntaxToken> segment)
        {
            int open = -1;
            for (int i = 0; i < segment.Count; i++)
            {
                if (segment[i].Kind == SyntaxKind.OpenBracketToken) { open = i; }
                if (segment[i].Kind == SyntaxKind.CloseBracketToken) { open = -1; }
            }
            return open >= 0 && open == segment.Count - 1;
        }

        private static bool IsPropertyTypeSlot(List<SyntaxToken> segment)
        {
            // Only the comma following the display name introduces a type, not Range's comma.
            int count = segment.Count;
            return count >= 4 && IsWord(segment[count - 4]) &&
                segment[count - 3].Kind == SyntaxKind.OpenParenToken &&
                segment[count - 2].Kind == SyntaxKind.StringToken && segment[count - 1].Kind == SyntaxKind.CommaToken;
        }

        private static bool IsRenderState(string name)
        {
            switch (name.ToUpperInvariant())
            {
                case "CULL": case "ZWRITE": case "ZTEST": case "ZCLIP": case "BLEND": case "BLENDOP":
                case "COLORMASK": case "ALPHATOMASK": case "OFFSET": case "REF": case "READMASK": case "WRITEMASK":
                case "COMP": case "PASS": case "FAIL": case "ZFAIL": case "COMPFRONT": case "COMPBACK":
                case "PASSFRONT": case "PASSBACK": case "FAILFRONT": case "FAILBACK": case "ZFAILFRONT": case "ZFAILBACK":
                    return true;
                default: return false;
            }
        }

        private static void AddRenderStates(List<CompletionItem> result, string prefix)
        {
            Add(result, prefix, 14, "Render state", "Cull", "ZWrite", "ZTest", "ZClip", "Blend", "BlendOp", "ColorMask", "AlphaToMask", "Offset", "Stencil", "Lighting", "AlphaTest");
        }

        private static void AddPropertyNames(ShaderLabNode node, List<CompletionItem> result, string prefix)
        {
            if (node.Kind == ShaderLabNodeKind.Property)
            {
                foreach (SyntaxNode element in node.Elements)
                {
                    if (element is SyntaxToken token && IsWord(token) && !token.IsMissing)
                    {
                        bool duplicate = result.Exists(item => item.Label == token.Text);
                        if (!duplicate) { Add(result, prefix, 6, "Shader property", token.Text); }
                        break;
                    }
                }
                return;
            }
            foreach (SyntaxNode element in node.Elements)
            {
                if (element is ShaderLabNode child) { AddPropertyNames(child, result, prefix); }
            }
        }

        private static void Add(List<CompletionItem> result, string prefix, int kind, string detail, params string[] labels)
        {
            foreach (string label in labels)
            {
                if (label.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                { result.Add(new CompletionItem { Label = label, Kind = kind, Detail = detail }); }
            }
        }
    }
}
