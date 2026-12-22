using System;
using System.Collections.Generic;
using System.Linq;
using ShaderLab.Syntax;
using ShaderLab.Text;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class EmbeddedProgramTests
    {
        private static IEnumerable<ShaderLabNode> Nodes(ShaderLabNode node)
        {
            yield return node;
            foreach (ShaderLabNode child in node.Elements.OfType<ShaderLabNode>())
            {
                foreach (ShaderLabNode descendant in Nodes(child)) { yield return descendant; }
            }
        }

        [Theory]
        [InlineData("HLSLPROGRAM", "ENDHLSL", ShaderLabNodeKind.HlslProgram)]
        [InlineData("HLSLINCLUDE", "ENDHLSL", ShaderLabNodeKind.HlslInclude)]
        [InlineData("CGPROGRAM", "ENDCG", ShaderLabNodeKind.CgProgram)]
        [InlineData("CGINCLUDE", "ENDCG", ShaderLabNodeKind.CgInclude)]
        public void AllBlockKindsPreserveBodyAndAbsoluteOffsets(string start, string end, ShaderLabNodeKind kind)
        {
            string body = "\r\n float4 frag() { return @unknown; } // 中文😀\r\n ";
            string prefix = "Shader \"T\" { SubShader { Pass { " + start;
            string text = prefix + body + end + " } Pass {} } }";
            ShaderLabParseResult result = ShaderLabParser.Parse(new TextSnapshot(text, 1));
            Assert.Empty(result.Diagnostics);
            EmbeddedProgramNode program = Assert.Single(Nodes(result.Root).OfType<EmbeddedProgramNode>());
            Assert.Equal(kind, program.Kind);
            Assert.Equal(body, program.BodyToken.Text);
            Assert.Equal(new TextSpan(prefix.Length, body.Length), program.ContentSpan);
            Assert.True(program.HasMatchingEnd);
            Assert.Equal(2, Nodes(result.Root).Count(n => n.Kind == ShaderLabNodeKind.Pass));
            AssertLossless(result);
        }

        [Theory]
        [InlineData("HLSLPROGRAM ENDHLSL")]
        [InlineData("cginclude endcg")]
        [InlineData("HLSLINCLUDE/**/ENDHLSL")]
        public void EmptyAndCommentOnlyBodiesAreSupported(string text)
        {
            ShaderLabParseResult result = ShaderLabParser.Parse(new TextSnapshot(text, 1));
            EmbeddedProgramNode program = Assert.Single(Nodes(result.Root).OfType<EmbeddedProgramNode>());
            Assert.True(program.HasMatchingEnd);
            Assert.Empty(result.Diagnostics);
            AssertLossless(result);
        }

        [Fact]
        public void EndMarkersInCommentsQuotesAndLongerWordsDoNotTerminateBody()
        {
            string body = "\n// ENDHLSL\n/* ENDCG */\n\"escaped \\\" ENDHLSL\"; 'ENDHLSL';\nENDHLSL_suffix; prefixENDHLSL; 1ENDHLSL;\n// continued \\\r\nENDHLSL\r\n";
            ShaderLabParseResult result = ShaderLabParser.Parse(new TextSnapshot("HLSLPROGRAM" + body + "ENDHLSL", 1));
            EmbeddedProgramNode program = Assert.Single(Nodes(result.Root).OfType<EmbeddedProgramNode>());
            Assert.Equal(body, program.BodyToken.Text);
            Assert.Empty(result.Diagnostics);
            AssertLossless(result);
        }

        [Fact]
        public void MissingEndPreservesEverythingToEofInsteadOfGuessingOuterBraces()
        {
            const string body = "\nfloat4 f() { return 0; }\n } } Pass {}";
            ShaderLabParseResult result = ShaderLabParser.Parse(new TextSnapshot("Shader \"T\" { SubShader { Pass { HLSLPROGRAM" + body, 1));
            EmbeddedProgramNode program = Assert.Single(Nodes(result.Root).OfType<EmbeddedProgramNode>());
            Assert.False(program.IsTerminated);
            Assert.True(program.EndToken.IsMissing);
            Assert.Equal(body, program.BodyToken.Text);
            Assert.Contains(result.Diagnostics, d => d.Code == DiagnosticCode.UnterminatedProgram);
            Assert.Single(Nodes(result.Root), n => n.Kind == ShaderLabNodeKind.Pass);
            AssertLossless(result);
        }

        [Theory]
        [InlineData("HLSLPROGRAM", "ENDCG")]
        [InlineData("CGINCLUDE", "ENDHLSL")]
        public void WrongFamilyEndRecoversAndPreservesActualToken(string start, string end)
        {
            ShaderLabParseResult result = ShaderLabParser.Parse(new TextSnapshot("Shader \"T\" { SubShader { Pass { " + start + "\nfloat x;\n" + end + " } Pass {} } }", 1));
            EmbeddedProgramNode program = Assert.Single(Nodes(result.Root).OfType<EmbeddedProgramNode>());
            Assert.True(program.IsTerminated);
            Assert.False(program.HasMatchingEnd);
            Assert.Equal(end, program.EndToken.Text);
            Assert.Equal(DiagnosticCode.MismatchedProgramEnd, Assert.Single(result.Diagnostics).Code);
            Assert.Equal(2, Nodes(result.Root).Count(n => n.Kind == ShaderLabNodeKind.Pass));
            AssertLossless(result);
        }

        [Theory]
        [InlineData("/* unterminated ENDHLSL")]
        [InlineData("\"unterminated ENDHLSL")]
        public void UnclosedCommentOrQuoteDoesNotInventTerminator(string body)
        {
            ShaderLabParseResult result = ShaderLabParser.Parse(new TextSnapshot("HLSLPROGRAM " + body, 1));
            Assert.Contains(result.Diagnostics, d => d.Code == DiagnosticCode.UnterminatedProgram);
            Assert.False(Assert.Single(Nodes(result.Root).OfType<EmbeddedProgramNode>()).IsTerminated);
            AssertLossless(result);
        }

        [Fact]
        public void StartMarkersInsideShaderLabCommentsAndStringsDoNotStartBodies()
        {
            ShaderLabParseResult result = ShaderLabParser.Parse(new TextSnapshot("Shader \"HLSLPROGRAM\" { /* CGPROGRAM */ SubShader { Pass { Name \"CGINCLUDE\" } } }", 1));
            Assert.Empty(result.Diagnostics);
            Assert.Empty(Nodes(result.Root).OfType<EmbeddedProgramNode>());
            Assert.DoesNotContain(result.Lex.Tokens, t => t.Kind == SyntaxKind.EmbeddedCodeToken);
        }

        [Fact]
        public void MultipleBlocksAndEveryTruncationRemainLossless()
        {
            const string text = "Shader \"T\" { HLSLINCLUDE\nfloat shared;\nENDHLSL\nSubShader { Pass { CGPROGRAM\nvoid f() {}\nENDCG } } }";
            for (int length = 0; length <= text.Length; length++)
            {
                ShaderLabParseResult result = ShaderLabParser.Parse(new TextSnapshot(text.Substring(0, length), 1));
                AssertLossless(result);
            }
            ShaderLabParseResult full = ShaderLabParser.Parse(new TextSnapshot(text, 1));
            Assert.Empty(full.Diagnostics);
            Assert.Equal(2, Nodes(full.Root).OfType<EmbeddedProgramNode>().Count());
        }

        private static void AssertLossless(ShaderLabParseResult result)
        {
            string rebuilt = string.Concat(result.Lex.Tokens.Select(t => string.Concat(t.LeadingTrivia.Select(v => v.Text)) + t.Text));
            Assert.Equal(result.Lex.Source.Text, rebuilt);
            SyntaxToken[] treeTokens = Flatten(result.Root).Where(t => !t.IsMissing).ToArray();
            Assert.Equal(result.Lex.Tokens, treeTokens);
            foreach (EmbeddedProgramNode node in Nodes(result.Root).OfType<EmbeddedProgramNode>())
            {
                Assert.Equal(result.Lex.Source.GetText(node.ContentSpan), node.BodyToken.Text);
                Assert.InRange(node.FullSpan.End, node.ContentSpan.End, result.Lex.Source.Length);
            }
        }
        private static IEnumerable<SyntaxToken> Flatten(ShaderLabNode node)
        {
            foreach (SyntaxNode element in node.Elements)
            {
                if (element is SyntaxToken token) { yield return token; }
                else { foreach (SyntaxToken child in Flatten((ShaderLabNode)element)) { yield return child; } }
            }
        }
    }
}
