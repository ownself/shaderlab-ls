using System;
using System.Collections.Generic;
using System.Linq;
using ShaderLab.Syntax;
using ShaderLab.Text;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class ShaderLabParserTests
    {
        private static IEnumerable<ShaderLabNode> Nodes(ShaderLabNode root)
        {
            yield return root;
            foreach (ShaderLabNode child in root.Elements.OfType<ShaderLabNode>())
            {
                foreach (ShaderLabNode descendant in Nodes(child)) { yield return descendant; }
            }
        }
        private static IEnumerable<SyntaxToken> Tokens(ShaderLabNode root)
        {
            foreach (SyntaxNode element in root.Elements)
            {
                if (element is SyntaxToken token) { yield return token; }
                else
                {
                    foreach (SyntaxToken child in Tokens((ShaderLabNode)element)) { yield return child; }
                }
            }
        }
        private static ShaderLabParseResult Parse(string text)
        {
            ShaderLabParseResult result = ShaderLabParser.Parse(new TextSnapshot(text, 1));
            Assert.Equal(result.Lex.Tokens, Tokens(result.Root).Where(t => !t.IsMissing));
            foreach (ShaderLabNode node in Nodes(result.Root))
            {
                Assert.InRange(node.Span.Start, 0, text.Length);
                Assert.InRange(node.Span.End, node.Span.Start, text.Length);
                Assert.True(node.FullSpan.Start <= node.Span.Start);
                Assert.True(node.FullSpan.End >= node.Span.End);
            }
            return result;
        }

        [Fact]
        public void ParsesStructureTagsAndCommonCommands()
        {
            ShaderLabParseResult result = Parse("Shader \"Test\" { SubShader { Tags { \"Queue\" = \"Geometry\" } LOD 100\nCull Back\nPass { Name \"P\"\n ZWrite On\n ZTest LEqual\n Blend SrcAlpha OneMinusSrcAlpha, One Zero\n BlendOp Add\n ColorMask RGBA\n Offset -1, -2\n Stencil { Ref 1 Comp Always Pass Replace Fail Keep ZFail Keep } } UsePass \"Other/P\"\nGrabPass { \"_Grab\" } } Fallback Off\nCustomEditor \"Editor\" }");
            Assert.Empty(result.Diagnostics);
            Assert.Single(Nodes(result.Root), n => n.Kind == ShaderLabNodeKind.Shader);
            Assert.Single(Nodes(result.Root), n => n.Kind == ShaderLabNodeKind.Pass);
            Assert.Single(Nodes(result.Root), n => n.Kind == ShaderLabNodeKind.Tag);
            Assert.Single(Nodes(result.Root), n => n.Kind == ShaderLabNodeKind.Stencil);
            Assert.Single(Nodes(result.Root), n => n.Kind == ShaderLabNodeKind.GrabPass);
        }

        [Fact]
        public void ParsesPropertyAttributesTypesAndDefaults()
        {
            ShaderLabParseResult result = Parse("Shader \"Test\" { Properties { [HDR] [Toggle(FEATURE)] _Color (\"Color\", Color) = (1, 0, 0, 1)\n _Value (\"Value\", Range(0, 1)) = -0.5\n _Tex (\"Texture\", 2D) = \"white\" {} } SubShader {} }");
            Assert.Empty(result.Diagnostics);
            Assert.Equal(3, Nodes(result.Root).Count(n => n.Kind == ShaderLabNodeKind.Property));
            Assert.Equal(2, Nodes(result.Root).Count(n => n.Kind == ShaderLabNodeKind.Attribute));
            Assert.Contains(Tokens(result.Root), token => token.Text == "Range");
        }

        [Fact]
        public void MultilineDefaultsAndAttributesPreserveFollowingProperties()
        {
            ShaderLabParseResult result = Parse("Shader \"T\" { Properties { [Enum(A, 0,\n B, 1)] _A (\"A\", Vector) = (1,\n 2, 3, 4)\n_B (\"B\", Float) = 0 } }");
            Assert.Empty(result.Diagnostics);
            Assert.Equal(2, Nodes(result.Root).Count(n => n.Kind == ShaderLabNodeKind.Property));
        }

        [Fact]
        public void MissingDelimiterRecoversAtNextProperty()
        {
            ShaderLabParseResult result = Parse("Shader \"T\" { Properties { _A (\"A\", Vector) = (1, 2\n_B (\"B\", Float) = 0 } SubShader {} }");
            Assert.Equal(2, Nodes(result.Root).Count(n => n.Kind == ShaderLabNodeKind.Property));
            Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == DiagnosticCode.ExpectedToken);
        }

        [Fact]
        public void PropertyReferencesRemainStructured()
        {
            ShaderLabParseResult result = Parse("Shader \"T\" { SubShader { Cull [_Cull]\nPass { ZWrite [_Write] } } }");
            Assert.Empty(result.Diagnostics);
            Assert.Equal(2, Nodes(result.Root).Count(n => n.Kind == ShaderLabNodeKind.PropertyReference));
        }

        [Theory]
        [InlineData("Shader { SubShader {} }")]
        [InlineData("Shader \"T\" Properties {} SubShader {} }")]
        [InlineData("Shader \"T\" { Properties { _X (\"X\", Float) = } SubShader {} }")]
        [InlineData("Shader \"T\" { SubShader { Pass { ZWrite\n } Pass {} } }")]
        [InlineData("Shader \"T\" { SubShader { Tags { \"Queue\" \"Geometry\" } Pass {} } }")]
        public void MissingSyntaxProducesDiagnosticsAndRetainsFollowingStructure(string text)
        {
            ShaderLabParseResult result = Parse(text);
            Assert.Contains(result.Diagnostics, d => d.Code == DiagnosticCode.ExpectedToken);
            Assert.Contains(Tokens(result.Root), token => token.IsMissing);
            Assert.Contains(Nodes(result.Root), n => n.Kind == ShaderLabNodeKind.SubShader);
        }

        [Fact]
        public void MissingPassCloseDoesNotSwallowNextPass()
        {
            ShaderLabParseResult result = Parse("Shader \"T\" { SubShader { Pass { ZWrite On\n Pass { Name \"Next\" } } }");
            Assert.Equal(2, Nodes(result.Root).Count(n => n.Kind == ShaderLabNodeKind.Pass));
            Assert.Contains(result.Diagnostics, d => d.Code == DiagnosticCode.ExpectedToken);
        }

        [Fact]
        public void UnknownSyntaxIsNotSilentlyAccepted()
        {
            ShaderLabParseResult result = Parse("Shader \"T\" { SubShader { Mystery 42\n Pass {} } }");
            Assert.Contains(Nodes(result.Root), n => n.Kind == ShaderLabNodeKind.Unknown);
            Assert.Contains(result.Diagnostics, d => d.Code == DiagnosticCode.UnsupportedSyntax);
            Assert.Single(Nodes(result.Root), n => n.Kind == ShaderLabNodeKind.Pass);
        }

        [Fact]
        public void TruncationRandomEditsAndDeepBlocksPreserveTokensWithoutRecursingUnboundedly()
        {
            string sample = "Shader \"T\" { Properties { [HDR] _X (\"X\", Range(0,1)) = 0 } SubShader { Pass { Cull [_Cull] } } }";
            for (int length = 0; length <= sample.Length; length++) { Parse(sample.Substring(0, length)); }
            Random random = new Random(77);
            const string chars = "ab\"{}()[]=, \n@";
            for (int iteration = 0; iteration < 200; iteration++)
            {
                char[] input = new char[random.Next(150)];
                for (int index = 0; index < input.Length; index++) { input[index] = chars[random.Next(chars.Length)]; }
                Parse(new string(input));
            }
            ShaderLabParseResult deep = Parse(string.Concat(Enumerable.Repeat("Shader \"T\" {", 300)) + new string('}', 300));
            Assert.NotEmpty(deep.Diagnostics);
            ShaderLabParseResult nested = Parse("Shader \"T\" {" + string.Concat(Enumerable.Repeat("Tags {", 300)) + new string('}', 301));
            Assert.Contains(nested.Diagnostics, d => d.Code == DiagnosticCode.NestingLimit);
        }

        [Fact]
        public void SupportsBomHeaderKeywordsGlslBlocksPackageRequirementsAndPipelineCustomEditor()
        {
            string text = "\uFEFFShader \"T\" { Properties { [Header(Properties set programmatically)] _A (\"A\", Float) = 0 [Header(Stencil Pass)] _B (\"B\", Float) = 1 } SubShader { PackageRequirements { \"com.unity.render-pipelines.universal\" = \"10.0.0\" } Pass { GLSLPROGRAM\nvoid main() {}\nENDGLSL } } CustomEditorForRenderPipeline \"MyGui\" \"UniversalRenderPipelineAsset\" }";
            ShaderLabParseResult result = Parse(text);
            Assert.Empty(result.Diagnostics);
            Assert.Equal(2, Nodes(result.Root).Count(n => n.Kind == ShaderLabNodeKind.Property));
            Assert.Single(Nodes(result.Root), n => n.Kind == ShaderLabNodeKind.GlslProgram);
            Assert.Single(Nodes(result.Root), n => n.Kind == ShaderLabNodeKind.PackageRequirements);
        }
    }
}
