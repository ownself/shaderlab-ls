using System;
using System.Linq;
using System.Threading;
using ShaderLab.Syntax;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Text;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class HlslLexerTests
    {
        [Theory]
        [InlineData("")]
        [InlineData(" //尾部😀\r\n")]
        [InlineData("float4 f(float2 uv:TEXCOORD0):SV_Target { return float4(uv,0,1); }")]
        [InlineData("/* comment */ Texture2D<float4> tex : register(t0); // tail")]
        [InlineData("#define F(x) x + \\\r\n 1\r\n#if TEST\nfloat a;\n#else\nint b;\n#endif")]
        [InlineData("'\\\'' \"escaped\\\"\" .5f 1e-2 0xFFu >>= << ++ :: @")]
        public void RoundTripsRawSource(string text) { Check(text); }

        [Fact]
        public void UsesLongestOperatorsAndKeepsCommonTypeNamesAsIdentifiers()
        {
            HlslLexResult result = Check("float float4 Texture2D 0xffu .5h 2.0e+3F >>= >> >= > ##");
            Assert.Equal(new[] { "float", "float4", "Texture2D", "0xffu", ".5h", "2.0e+3F", ">>=", ">>", ">=", ">", "##", "" }, result.Tokens.Select(t => t.Text));
            Assert.Equal(HlslTokenKind.Keyword, result.Tokens[0].Kind);
            Assert.Equal(HlslTokenKind.Identifier, result.Tokens[1].Kind);
            Assert.Equal(HlslTokenKind.Identifier, result.Tokens[2].Kind);
            Assert.All(result.Tokens.Skip(3).Take(3), t => Assert.Equal(HlslTokenKind.Number, t.Kind));
        }

        [Fact]
        public void ConditionalAlternativesHaveDistinctPathsWithoutEvaluation()
        {
            HlslLexResult result = Check("#if A\na\n#if B\nb\n#endif\n#elif C\nc\n#else\nd\n#endif\ne");
            HlslToken Find(string name) { return result.Tokens.Single(t => t.Text == name); }
            Assert.Single(Find("a").BranchPath);
            Assert.Equal(2, Find("b").BranchPath.Count);
            Assert.Equal(Find("a").BranchPath[0], Find("b").BranchPath[0]);
            Assert.NotEqual(Find("a").BranchPath[0], Find("c").BranchPath[0]);
            Assert.NotEqual(Find("c").BranchPath[0], Find("d").BranchPath[0]);
            Assert.Empty(Find("e").BranchPath);
            Assert.Equal(6, result.Directives.Count);
            Assert.Empty(result.Diagnostics);
        }

        [Fact]
        public void OnlyRecognizesHashAfterLogicalLineTrivia()
        {
            HlslLexResult result = Check("// #if ignored\n\"#endif\" #if no\n/* #else */ #pragma target 3.0\n#define F(x) \\\n x\nfloat a;");
            Assert.Equal(new[] { "pragma", "define" }, result.Directives.Select(d => d.Name));
            Assert.Contains("\n x", result.Directives[1].Token.Text);
            Assert.Empty(result.Diagnostics);
        }

        [Theory]
        [InlineData("#else\n", HlslDiagnosticCode.InvalidDirectiveNesting)]
        [InlineData("#endif\n", HlslDiagnosticCode.InvalidDirectiveNesting)]
        [InlineData("#if A\n#else\n#elif B\n#endif", HlslDiagnosticCode.InvalidDirectiveNesting)]
        [InlineData("#if A\nfloat x;", HlslDiagnosticCode.MissingEndif)]
        [InlineData("/* unfinished", HlslDiagnosticCode.UnterminatedComment)]
        [InlineData("\"unfinished\nfloat x;", HlslDiagnosticCode.UnterminatedLiteral)]
        public void ReportsLocalLexicalAndStructuralDirectiveErrors(string text, HlslDiagnosticCode code)
        {
            Assert.Contains(Check(text).Diagnostics, d => d.Code == code);
        }

        [Fact]
        public void EmbeddedRangesMapToHostAndMatchStandaloneLexing()
        {
            TextSnapshot host = new TextSnapshot("Shader \"中文😀\" { SubShader { Pass { HLSLPROGRAM\r\nfloat4 a;\r\nENDHLSL } } }", 2);
            ShaderLabNode shader = ShaderLabParser.Parse(host).Root.Elements.OfType<ShaderLabNode>().Single();
            ShaderLabNode subShader = shader.Elements.OfType<ShaderLabNode>().Single();
            ShaderLabNode pass = subShader.Elements.OfType<ShaderLabNode>().Single();
            EmbeddedProgramNode embedded = pass.Elements.OfType<EmbeddedProgramNode>().Single();
            HlslSource source = HlslSource.FromEmbedded(host, embedded);
            HlslLexResult result = HlslLexer.Lex(source);
            HlslLexResult standalone = Check(host.GetText(embedded.ContentSpan));
            Assert.Equal(standalone.Tokens.Select(t => t.Text), result.Tokens.Select(t => t.Text));
            for (int i = 0; i < result.Tokens.Count; i++)
            {
                Assert.Equal(source.ToDocumentOffset(standalone.Tokens[i].Span.Start), result.Tokens[i].Span.Start);
                Assert.Equal(standalone.Tokens[i].Span.Start, source.ToRelativeOffset(result.Tokens[i].Span.Start));
            }
            Assert.Throws<ArgumentOutOfRangeException>(() => source.ToDocumentOffset(-1));
        }

        [Fact]
        public void EveryTruncationAndDeterministicRandomTextPreservesCoverage()
        {
            string text = "#if A\r\n/* comment */ float4 f() { return .5e-2; }\n#else\n\"abc\\\"\"\n#endif";
            for (int length = 0; length <= text.Length; length++) { Check(text.Substring(0, length)); }
            Random random = new Random(31);
            const string alphabet = "abc012#{}[]<>!=/\\\"' \r\n*😀";
            for (int iteration = 0; iteration < 300; iteration++)
            {
                Check(new string(Enumerable.Range(0, random.Next(300)).Select(_ => alphabet[random.Next(alphabet.Length)]).ToArray()));
            }
        }

        [Fact]
        public void DirectiveCommentsRemainOpaqueAcrossPhysicalLines()
        {
            HlslLexResult result = Check("#define X /*\nfloat ghost;\n#if FAKE\n*/ float real;\nfloat f() { return ghost; }");
            Assert.Single(result.Directives);
            Assert.DoesNotContain(result.Tokens, t => t.Text == "ghost" && t.Span.Start < result.Directives[0].Token.Span.End);
            Assert.Empty(result.Diagnostics);
            Assert.Contains(result.Tokens, t => t.Text == "real");
            HlslLexResult quoted = Check("#define X \"/*\"\nfloat real;");
            Assert.Empty(quoted.Diagnostics);
            Assert.Contains(Check("#define X /* unfinished").Diagnostics, d => d.Code == HlslDiagnosticCode.UnterminatedComment);
            Assert.Equal(2, Check("#define X /*\n*/ #if A\n#endif").Directives.Count - 1);
        }

        [Fact]
        public void EnforcesCancellationSizeAndConditionalDepthBudgets()
        {
            using CancellationTokenSource cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            Assert.Throws<OperationCanceledException>(() => HlslLexer.Lex(new TextSnapshot("float a;", 0), cancelled.Token));
            Assert.Throws<ArgumentException>(() => HlslLexer.Lex(new TextSnapshot(new string(' ', HlslLexer.MaximumSourceLength + 1), 0)));
            string nested = string.Concat(Enumerable.Repeat("#if A\n", HlslLexer.MaximumConditionalDepth));
            Check(nested + string.Concat(Enumerable.Repeat("#endif\n", HlslLexer.MaximumConditionalDepth)));
            var depthLimit = Assert.Throws<HlslConditionalDepthLimitException>(() => Check(nested + "#if B\n"));
            Assert.Equal(HlslLexer.MaximumConditionalDepth, depthLimit.MaximumDepth);
            Assert.IsAssignableFrom<ArgumentException>(depthLimit);
            Check("/*" + new string('*', 100000) + "/");
        }

        private static HlslLexResult Check(string text)
        {
            using CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            HlslLexResult result = HlslLexer.Lex(new TextSnapshot(text, 0), timeout.Token);
            Assert.Equal(text, string.Concat(result.Tokens.Select(t => string.Concat(t.LeadingTrivia.Select(v => v.Text)) + t.Text)));
            Assert.Equal(HlslTokenKind.EndOfFile, result.Tokens.Last().Kind);
            Assert.Single(result.Tokens, t => t.Kind == HlslTokenKind.EndOfFile);
            int offset = 0;
            foreach (HlslToken token in result.Tokens)
            {
                Assert.Equal(offset, token.FullSpan.Start);
                foreach (HlslTrivia trivia in token.LeadingTrivia)
                {
                    Assert.Equal(offset, trivia.Span.Start);
                    Assert.Equal(trivia.Text, text.Substring(trivia.Span.Start, trivia.Span.Length));
                    offset = trivia.Span.End;
                }
                Assert.Equal(offset, token.Span.Start);
                Assert.Equal(token.Text, text.Substring(token.Span.Start, token.Span.Length));
                offset = token.Span.End;
                Assert.True(token.Kind == HlslTokenKind.EndOfFile || token.Span.Length > 0);
            }
            Assert.Equal(text.Length, offset);
            foreach (HlslDiagnostic diagnostic in result.Diagnostics) { Assert.InRange(diagnostic.Span.End, diagnostic.Span.Start, text.Length); }
            return result;
        }
    }
}
