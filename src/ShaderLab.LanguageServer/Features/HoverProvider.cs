using System;
using System.Collections.Generic;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.LanguageServer.Protocol;
using ShaderLab.Syntax;

namespace ShaderLab.LanguageServer.Features
{
    public static class HoverProvider
    {
        private static readonly Dictionary<string, string> Descriptions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "Shader", "Declares a ShaderLab shader and its name." },
            { "Properties", "Declares material properties exposed by this shader." },
            { "SubShader", "Groups passes and render state for a shader implementation." },
            { "Pass", "Defines a rendering pass." },
            { "Tags", "Associates ShaderLab metadata with this block." },
            { "Stencil", "Configures stencil comparison, masks and update operations." },
            { "GrabPass", "Captures the current framebuffer for use by subsequent passes." },
            { "Name", "Assigns a name to this pass." },
            { "LOD", "Sets the level-of-detail value of this SubShader." },
            { "UsePass", "Includes a named pass from another shader." },
            { "Fallback", "Selects a fallback shader, or Off to disable fallback." },
            { "CustomEditor", "Specifies the custom material inspector class." },
            { "CustomEditorForRenderPipeline", "Specifies the custom material inspector class for a specific render pipeline." },
            { "PackageRequirements", "Declares package version requirements for a SubShader or Pass." },
            { "Dependency", "Names a shader dependency." },
            { "Cull", "Selects which polygon faces are culled: Back, Front or Off." },
            { "ZWrite", "Enables or disables writing to the depth buffer." },
            { "ZTest", "Selects the depth comparison used to accept fragments." },
            { "ZClip", "Enables or disables depth clipping." },
            { "Blend", "Configures source and destination factors for framebuffer blending." },
            { "BlendOp", "Selects the operation used to combine source and destination colors." },
            { "ColorMask", "Selects the color channels written to the render target." },
            { "Offset", "Sets depth bias using a slope factor and a constant units value." },
            { "AlphaToMask", "Enables or disables alpha-to-coverage for multisample rendering." },
            { "Ref", "Sets the stencil reference value." },
            { "ReadMask", "Sets the bit mask applied when comparing stencil values." },
            { "WriteMask", "Sets the bit mask for stencil buffer writes." },
            { "Comp", "Selects the stencil comparison function." },
            { "CompFront", "Selects the stencil comparison for front-facing polygons." },
            { "CompBack", "Selects the stencil comparison for back-facing polygons." },
            { "Fail", "Selects the stencil operation when the stencil test fails." },
            { "ZFail", "Selects the stencil operation when stencil passes but depth fails." },
            { "PassFront", "Selects the stencil operation when both tests pass for front-facing polygons." },
            { "PassBack", "Selects the stencil operation when both tests pass for back-facing polygons." },
            { "FailFront", "Selects the stencil-failure operation for front-facing polygons." },
            { "FailBack", "Selects the stencil-failure operation for back-facing polygons." },
            { "ZFailFront", "Selects the depth-failure stencil operation for front-facing polygons." },
            { "ZFailBack", "Selects the depth-failure stencil operation for back-facing polygons." },
            { "Lighting", "Enables or disables legacy fixed-function lighting." },
            { "AlphaTest", "Configures the legacy fixed-function alpha test." },
            { "HLSLPROGRAM", "Begins an embedded HLSL shader program block." },
            { "HLSLINCLUDE", "Begins a shared embedded HLSL include block prepended to program blocks in scope." },
            { "ENDHLSL", "Ends an HLSL program or include block." },
            { "CGPROGRAM", "Begins an embedded Cg/HLSL shader program block." },
            { "CGINCLUDE", "Begins a shared embedded Cg/HLSL include block prepended to program blocks in scope." },
            { "ENDCG", "Ends a Cg program or include block." },
            { "GLSLPROGRAM", "Begins an opaque GLSL program block." },
            { "GLSLINCLUDE", "Begins an opaque shared GLSL include block." },
            { "ENDGLSL", "Ends a GLSL program or include block." }
        };

        private static readonly Dictionary<string, string> PropertyTypes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "Float", "A scalar floating-point material property." },
            { "Int", "A legacy integer-valued material property stored as a float." },
            { "Integer", "An integer material property." },
            { "Range", "A scalar material property with an inspector slider range." },
            { "Color", "A four-component color material property." },
            { "Vector", "A four-component vector material property." },
            { "2D", "A two-dimensional texture material property." },
            { "3D", "A three-dimensional texture material property." },
            { "Cube", "A cubemap material property." },
            { "2DArray", "A two-dimensional texture array material property." },
            { "CubeArray", "A cubemap array material property." }
        };

        public static HoverResult? Build(DocumentAnalysis analysis, int offset)
        {
            ArgumentNullException.ThrowIfNull(analysis);
            if (analysis.Parse == null || offset < 0 || offset >= analysis.Source.Length) { return null; }
            // Half-open token spans deliberately do not snap from whitespace or comments.
            SyntaxToken? token = HlslTokenLookup.FindSyntaxToken(analysis.Parse.Lex.Tokens, offset);
            if (token == null || token.IsMissing ||
                (token.Kind != SyntaxKind.IdentifierToken && token.Kind != SyntaxKind.KeywordToken)) { return null; }

            IReadOnlyList<ShaderLabNode> path = analysis.PathAt(offset);
            ShaderLabNode owner = path[path.Count - 1];
            string? description = null;
            if (owner.Kind == ShaderLabNodeKind.Property && ReferenceEquals(FirstToken(owner), token))
            {
                description = DescribeProperty(analysis, owner);
            }
            else if (owner.Kind == ShaderLabNodeKind.PropertyReference && IsReferenceName(owner, token))
            {
                ShaderLabNode? shader = null;
                foreach (ShaderLabNode node in path)
                {
                    if (node.Kind == ShaderLabNodeKind.Shader) { shader = node; }
                }
                if (shader != null)
                {
                    ShaderLabNode? declaration = null;
                    int matches = 0;
                    FindProperty(shader, token.Text, ref declaration, ref matches);
                    if (matches == 1 && declaration != null) { description = DescribeProperty(analysis, declaration); }
                }
            }
            else if (owner.Kind == ShaderLabNodeKind.PropertyType && ReferenceEquals(FirstToken(owner), token))
            {
                PropertyTypes.TryGetValue(token.Text, out description);
            }
            else if ((owner.Kind == ShaderLabNodeKind.Command || IsBlock(owner.Kind) || owner is EmbeddedProgramNode) &&
                (ReferenceEquals(FirstToken(owner), token) || owner is EmbeddedProgramNode embedded && ReferenceEquals(embedded.EndToken, token)))
            {
                if (owner.Kind == ShaderLabNodeKind.Command && token.Text.Equals("Pass", StringComparison.OrdinalIgnoreCase))
                {
                    description = "Selects the stencil operation when both stencil and depth tests pass.";
                }
                else { Descriptions.TryGetValue(token.Text, out description); }
            }
            return description == null ? null : new HoverResult
            {
                Contents = new MarkupContent { Kind = "plaintext", Value = description },
                Range = LspRange.From(analysis.Source, token.Span)
            };
        }

        private static bool IsBlock(ShaderLabNodeKind kind)
        {
            return kind == ShaderLabNodeKind.Shader || kind == ShaderLabNodeKind.Properties ||
                kind == ShaderLabNodeKind.SubShader || kind == ShaderLabNodeKind.Pass ||
                kind == ShaderLabNodeKind.Tags || kind == ShaderLabNodeKind.Stencil || kind == ShaderLabNodeKind.GrabPass;
        }

        private static SyntaxToken? FirstToken(ShaderLabNode node)
        {
            foreach (SyntaxNode element in node.Elements)
            {
                if (element is SyntaxToken token) { return token; }
            }
            return null;
        }

        private static bool IsReferenceName(ShaderLabNode node, SyntaxToken token)
        {
            return node.Elements.Count == 3 && node.Elements[0] is SyntaxToken open &&
                open.Kind == SyntaxKind.OpenBracketToken && ReferenceEquals(node.Elements[1], token) &&
                node.Elements[2] is SyntaxToken close && !close.IsMissing && close.Kind == SyntaxKind.CloseBracketToken;
        }

        private static void FindProperty(ShaderLabNode node, string name, ref ShaderLabNode? declaration, ref int matches)
        {
            foreach (SyntaxNode element in node.Elements)
            {
                if (element is not ShaderLabNode child || child.Kind == ShaderLabNodeKind.Shader) { continue; }
                if (child.Kind == ShaderLabNodeKind.Property)
                {
                    SyntaxToken? identifier = FirstToken(child);
                    if (identifier != null && !identifier.IsMissing && identifier.Text.Equals(name, StringComparison.Ordinal))
                    {
                        declaration = child;
                        matches++;
                    }
                }
                else { FindProperty(child, name, ref declaration, ref matches); }
            }
        }

        private static string DescribeProperty(DocumentAnalysis analysis, ShaderLabNode property)
        {
            SyntaxToken? name = FirstToken(property);
            string result = "Material property " + name?.Text;
            foreach (SyntaxNode element in property.Elements)
            {
                if (element is SyntaxToken label && label.Kind == SyntaxKind.StringToken && !label.IsMissing)
                {
                    result += " " + label.Text;
                }
                else if (element is ShaderLabNode child && child.Kind == ShaderLabNodeKind.PropertyType && child.Span.Length > 0)
                {
                    result += "\nType: " + analysis.Source.Text.Substring(child.Span.Start, child.Span.Length);
                }
                else if (element is ShaderLabNode value && value.Kind == ShaderLabNodeKind.PropertyDefault && value.Span.Length > 0)
                {
                    result += "\nDefault: " + analysis.Source.Text.Substring(value.Span.Start, value.Span.Length);
                }
            }
            return result;
        }
    }
}
