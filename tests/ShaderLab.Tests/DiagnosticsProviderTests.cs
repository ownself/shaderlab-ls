using System;
using System.Linq;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.LanguageServer.Features;
using ShaderLab.LanguageServer.Protocol;
using ShaderLab.Syntax;
using ShaderLab.Workspaces;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class DiagnosticsProviderTests
    {
        private const string Uri = "untitled:diagnostics.shader";

        private static DocumentAnalysis Analyze(string text, string languageId = "shaderlab", int version = 7)
        {
            DocumentStore documents = new DocumentStore();
            documents.Open(Uri, languageId, text, version);
            return new DocumentAnalysis(documents.Get(Uri)!);
        }

        [Fact]
        public void ValidDocumentHasNoDiagnosticsAndPreservesSnapshotIdentity()
        {
            DocumentAnalysis analysis = Analyze("Shader \"T\" { SubShader { Pass {} } }", version: 42);
            PublishDiagnosticsParams result = DiagnosticsProvider.Build(analysis);

            Assert.Equal(Uri, result.Uri);
            Assert.Equal(42, result.Version);
            Assert.Empty(result.Diagnostics);
        }

        [Fact]
        public void MapsEveryParserDiagnosticWithCodeMessageAndSeverity()
        {
            DocumentAnalysis analysis = Analyze("Shader \"T\" { SubShader { Mystery 42\n Pass { ZWrite\n } } }");
            PublishDiagnosticsParams result = DiagnosticsProvider.Build(analysis);

            Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Severity == 1);
            Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Severity == 2);
            Assert.Equal(analysis.Parse!.Diagnostics.Count, result.Diagnostics.Count);
            for (int index = 0; index < result.Diagnostics.Count; index++)
            {
                SyntaxDiagnostic expected = analysis.Parse.Diagnostics[index];
                LspDiagnostic actual = result.Diagnostics[index];
                Assert.Equal(expected.Code.ToString(), actual.Code);
                Assert.Equal(expected.Message, actual.Message);
                Assert.Equal(expected.Severity == DiagnosticSeverity.Error ? 1 : 2, actual.Severity);
                Assert.Equal("shaderlab-ls", actual.Source);
                LspRange range = LspRange.From(analysis.Source, expected.Span);
                AssertRange(actual, range.Start.Line, range.Start.Character, range.End.Line, range.End.Character);
            }
        }

        [Fact]
        public void UsesAbsoluteUtf16PositionsAfterCrLfAndAstralCharacters()
        {
            DocumentAnalysis analysis = Analyze("// header\r\nShader \"😀\" { SubShader { Mystery\r\n} }");
            LspDiagnostic diagnostic = Assert.Single(DiagnosticsProvider.Build(analysis).Diagnostics);

            Assert.Equal("UnsupportedSyntax", diagnostic.Code);
            AssertRange(diagnostic, 1, 26, 1, 33);
        }

        [Fact]
        public void PreservesZeroWidthDiagnosticAtEndOfFile()
        {
            DocumentAnalysis analysis = Analyze("Shader \"T\" {\r\n");
            LspDiagnostic diagnostic = Assert.Single(DiagnosticsProvider.Build(analysis).Diagnostics);

            Assert.Equal("ExpectedToken", diagnostic.Code);
            Assert.Equal(1, diagnostic.Severity);
            AssertRange(diagnostic, 1, 0, 1, 0);
        }

        [Fact]
        public void IncludesLexerDiagnosticsOnlyOnceWithMultilineRanges()
        {
            DocumentAnalysis analysis = Analyze("Shader \"T\" {}\r\n/* unfinished\r\ncomment");
            LspDiagnostic diagnostic = Assert.Single(DiagnosticsProvider.Build(analysis).Diagnostics);

            Assert.Equal("UnterminatedComment", diagnostic.Code);
            Assert.Equal(1, diagnostic.Severity);
            AssertRange(diagnostic, 1, 0, 2, 7);
        }

        [Fact]
        public void OverBudgetShaderLabHasOneBoundedLimitationDiagnostic()
        {
            DocumentAnalysis analysis = Analyze(new string(' ', ShaderLabParser.MaximumSourceLength + 1), "ShaderLab");
            PublishDiagnosticsParams result = DiagnosticsProvider.Build(analysis);
            LspDiagnostic diagnostic = Assert.Single(result.Diagnostics);

            Assert.Null(analysis.Parse);
            Assert.Equal(Uri, result.Uri);
            Assert.Equal(7, result.Version);
            Assert.Equal(2, diagnostic.Severity);
            Assert.Equal("AnalysisLimit", diagnostic.Code);
            Assert.Equal(analysis.Limitation, diagnostic.Message);
            AssertRange(diagnostic, 0, 0, 0, 0);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void UnsupportedLanguageDoesNotProduceDiagnosticNoise(bool oversized)
        {
            string text = oversized ? new string(' ', ShaderLabParser.MaximumSourceLength + 1) : "not shader syntax";
            DocumentAnalysis analysis = Analyze(text, "hlsl");
            PublishDiagnosticsParams result = DiagnosticsProvider.Build(analysis);

            Assert.Null(analysis.Parse);
            Assert.Equal(Uri, result.Uri);
            Assert.Equal(7, result.Version);
            Assert.Empty(result.Diagnostics);
        }

        [Fact]
        public void EmbeddedHlslDoesNotProduceSemanticDiagnostics()
        {
            DocumentAnalysis analysis = Analyze("Shader \"T\" { SubShader { Pass {\nHLSLPROGRAM\nthis is not valid HLSL @@@\nENDHLSL\n} } }");
            Assert.Empty(DiagnosticsProvider.Build(analysis).Diagnostics);
        }

        [Fact]
        public void BuildsIndependentResultsWithoutMutatingAnalysis()
        {
            DocumentAnalysis analysis = Analyze("Shader \"T\" {");
            PublishDiagnosticsParams first = DiagnosticsProvider.Build(analysis);
            first.Diagnostics.Single().Message = "changed";
            first.Diagnostics.Clear();

            LspDiagnostic second = Assert.Single(DiagnosticsProvider.Build(analysis).Diagnostics);
            Assert.Equal(analysis.Parse!.Diagnostics.Single().Message, second.Message);
        }

        [Fact]
        public void RejectsNullAnalysis()
        {
            Assert.Throws<ArgumentNullException>(() => DiagnosticsProvider.Build(null!));
        }

        private static void AssertRange(LspDiagnostic diagnostic, int startLine, int startCharacter, int endLine, int endCharacter)
        {
            Assert.Equal(startLine, diagnostic.Range.Start.Line);
            Assert.Equal(startCharacter, diagnostic.Range.Start.Character);
            Assert.Equal(endLine, diagnostic.Range.End.Line);
            Assert.Equal(endCharacter, diagnostic.Range.End.Character);
        }
    }
}
