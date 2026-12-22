using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using ShaderLab.Syntax;
using ShaderLab.Text;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class ShaderLabLexerTests
    {
        private static LexResult Lex(string text)
        {
            LexResult result = ShaderLabLexer.Lex(new TextSnapshot(text, 1));
            AssertLossless(result);
            return result;
        }

        private static void AssertLossless(LexResult result)
        {
            int offset = 0;
            StringBuilder rebuilt = new StringBuilder();
            foreach (SyntaxToken token in result.Tokens)
            {
                Assert.Equal(offset, token.FullSpan.Start);
                foreach (SyntaxTrivia trivia in token.LeadingTrivia)
                {
                    Assert.Equal(offset, trivia.Span.Start);
                    Assert.Equal(result.Source.GetText(trivia.Span), trivia.Text);
                    rebuilt.Append(trivia.Text);
                    offset = trivia.Span.End;
                }
                Assert.Equal(offset, token.Span.Start);
                Assert.Equal(result.Source.GetText(token.Span), token.Text);
                rebuilt.Append(token.Text);
                offset = token.Span.End;
                Assert.Equal(offset, token.FullSpan.End);
                Assert.False(token.IsMissing);
                if (token.Kind != SyntaxKind.EndOfFileToken && token.Kind != SyntaxKind.EmbeddedCodeToken) { Assert.True(token.Span.Length > 0); }
            }
            Assert.Equal(result.Source.Length, offset);
            Assert.Equal(result.Source.Text, rebuilt.ToString());
            Assert.Equal(SyntaxKind.EndOfFileToken, result.Tokens[result.Tokens.Count - 1].Kind);
            Assert.Single(result.Tokens, t => t.Kind == SyntaxKind.EndOfFileToken);
            foreach (SyntaxDiagnostic diagnostic in result.Diagnostics)
            {
                Assert.InRange(diagnostic.Span.Start, 0, result.Source.Length);
                Assert.InRange(diagnostic.Span.End, diagnostic.Span.Start, result.Source.Length);
                Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
            }
        }

        [Fact]
        public void RecognizesShaderTokensWithExactRanges()
        {
            LexResult result = Lex("Shader \"Test\" { _Value = -1.25e+2 }");
            SyntaxKind[] expected = { SyntaxKind.KeywordToken, SyntaxKind.StringToken, SyntaxKind.OpenBraceToken,
                SyntaxKind.IdentifierToken, SyntaxKind.EqualsToken, SyntaxKind.MinusToken, SyntaxKind.NumberToken,
                SyntaxKind.CloseBraceToken, SyntaxKind.EndOfFileToken };
            Assert.Equal(expected, result.Tokens.Select(t => t.Kind));
            Assert.Equal(new TextSpan(7, 6), result.Tokens[1].Span);
            Assert.Equal(new TextSpan(6, 7), result.Tokens[1].FullSpan);
            Assert.Empty(result.Diagnostics);
        }

        [Theory]
        [InlineData("Shader", true)]
        [InlineData("sHaDeR", true)]
        [InlineData("endhlsl", true)]
        [InlineData("ZFailBack", true)]
        [InlineData("ShaderExtra", false)]
        [InlineData("float4", false)]
        [InlineData("On", false)]
        public void KeywordsAreCaseInsensitiveWholeWords(string text, bool expected)
        {
            Assert.Equal(expected, ShaderLabKeywords.IsKeyword(text));
            Assert.Equal(expected ? SyntaxKind.KeywordToken : SyntaxKind.IdentifierToken, Lex(text).Tokens[0].Kind);
        }

        [Fact]
        public void PunctuationIsTokenizedIndividually()
        {
            LexResult result = Lex("{}()[],.:;=+-*/%<>!&|^~?#");
            Assert.Equal(26, result.Tokens.Count);
            Assert.DoesNotContain(result.Tokens, token => token.Kind == SyntaxKind.BadToken);
            Assert.Empty(result.Diagnostics);
        }

        [Theory]
        [InlineData("0 12 1. .5 1.2 3e-2 4E+8")]
        [InlineData("_a value2 中文 2D 3D Cube")]
        [InlineData("\"escaped \\\" quote \\\\ slash \\n \\r \\t \\0\"")]
        public void AcceptsSupportedLiteralsAndIdentifiers(string text)
        {
            Assert.Empty(Lex(text).Diagnostics);
        }

        [Fact]
        public void DigitPrefixedTextureTypesRemainWholeIdentifiers()
        {
            LexResult result = Lex("2D 3D 2DArray");
            Assert.Equal(new[] { "2D", "3D", "2DArray", "" }, result.Tokens.Select(t => t.Text));
            Assert.All(result.Tokens.Take(3), token => Assert.Equal(SyntaxKind.IdentifierToken, token.Kind));
        }

        [Fact]
        public void CommentsAndStringsDoNotEmitStructuralBraces()
        {
            LexResult result = Lex("// {\r\n /* } */ \"{ }\" /* tail */\n");
            Assert.Equal(2, result.Tokens.Count);
            Assert.Equal(SyntaxKind.StringToken, result.Tokens[0].Kind);
            Assert.Equal(TriviaKind.LineComment, result.Tokens[0].LeadingTrivia[0].Kind);
            Assert.Equal(TriviaKind.EndOfLine, result.Tokens[0].LeadingTrivia[1].Kind);
            Assert.Contains(result.Tokens[1].LeadingTrivia, t => t.Kind == TriviaKind.BlockComment);
            Assert.Empty(result.Diagnostics);
        }

        [Theory]
        [InlineData("")]
        [InlineData(" \t\r\n\r\n")]
        [InlineData("// comment")]
        [InlineData("/* comment */")]
        public void EofOwnsTrailingTrivia(string text)
        {
            LexResult result = Lex(text);
            SyntaxToken eof = Assert.Single(result.Tokens);
            Assert.Equal(new TextSpan(text.Length, 0), eof.Span);
            Assert.Equal(new TextSpan(0, text.Length), eof.FullSpan);
        }

        [Theory]
        [InlineData("@", DiagnosticCode.UnexpectedCharacter)]
        [InlineData("\"abc", DiagnosticCode.UnterminatedString)]
        [InlineData("/*abc", DiagnosticCode.UnterminatedComment)]
        [InlineData("\"a\\q\"", DiagnosticCode.InvalidEscape)]
        [InlineData("1e+", DiagnosticCode.InvalidNumber)]
        public void InvalidInputHasLocalDiagnostic(string text, DiagnosticCode expected)
        {
            Assert.Equal(expected, Assert.Single(Lex(text).Diagnostics).Code);
        }

        [Fact]
        public void UnterminatedStringRecoversAtNewline()
        {
            LexResult result = Lex("\"bad\\\r\nPass {}");
            Assert.Equal(DiagnosticCode.UnterminatedString, Assert.Single(result.Diagnostics).Code);
            Assert.Equal("Pass", result.Tokens[1].Text);
            Assert.Equal(SyntaxKind.OpenBraceToken, result.Tokens[2].Kind);
        }

        [Fact]
        public void MissingTokensAndCollectionsAreImmutable()
        {
            SyntaxToken token = SyntaxToken.Missing(SyntaxKind.CloseBraceToken, 7);
            Assert.True(token.IsMissing);
            Assert.Equal(new TextSpan(7, 0), token.Span);
            Assert.Equal(token.Span, token.FullSpan);
            Assert.Empty(token.Text);
            Assert.Throws<ArgumentOutOfRangeException>(() => SyntaxToken.Missing(SyntaxKind.CloseBraceToken, -1));
            LexResult result = Lex(" /*x*/ Shader");
            Assert.Throws<NotSupportedException>(() => ((IList<SyntaxToken>)result.Tokens).Clear());
            Assert.Throws<NotSupportedException>(() => ((IList<SyntaxTrivia>)result.Tokens[0].LeadingTrivia).Clear());
            Assert.Throws<NotSupportedException>(() => ((IList<SyntaxDiagnostic>)result.Diagnostics).Clear());
        }

        [Fact]
        public void TruncationAndRandomUtf16AlwaysTerminateAndPreserveInput()
        {
            string sample = "Shader \"测试😀\" { Properties { [HDR] _X (\"X\", 2D) = \"white\" {} } /* tail */ }";
            for (int length = 0; length <= sample.Length; length++) { Lex(sample.Substring(0, length)); }
            Random random = new Random(3741);
            const string alphabet = "abc_0129e.+-/*\\\"{}[]()\r\n\t@中文😀\0";
            for (int iteration = 0; iteration < 300; iteration++)
            {
                char[] chars = new char[random.Next(200)];
                for (int index = 0; index < chars.Length; index++) { chars[index] = alphabet[random.Next(alphabet.Length)]; }
                Lex(new string(chars));
            }
        }

        [Fact]
        public void CancellationAndNullAreRejected()
        {
            Assert.Throws<ArgumentNullException>(() => ShaderLabLexer.Lex(null!));
            using CancellationTokenSource source = new CancellationTokenSource();
            source.Cancel();
            Assert.Throws<OperationCanceledException>(() => ShaderLabLexer.Lex(new TextSnapshot("", 1), source.Token));
        }
    }
}
