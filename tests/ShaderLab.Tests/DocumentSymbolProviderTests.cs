using System;
using System.Collections.Generic;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.LanguageServer.Features;
using ShaderLab.LanguageServer.Protocol;
using ShaderLab.Syntax;
using ShaderLab.Text;
using ShaderLab.Workspaces;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class DocumentSymbolProviderTests
    {
        [Fact]
        public void BuildsHierarchyWithPropertiesNamedAndNumberedPasses()
        {
            const string text = "Shader \"Example/Lit\" { Properties { [HDR] _Color (\"Color\", Color) = (1,1,1,1)\n_Value (\"Value\", Float) = 0 } SubShader { Tags { \"Queue\" = \"Geometry\" } Pass { Name \"Forward\"\nCull Back } Pass {} } SubShader { Pass {} } }";
            DocumentAnalysis analysis = Analyze(text);
            DocumentSymbol shader = Assert.Single(DocumentSymbolProvider.Build(analysis));
            Assert.Equal("Shader \"Example/Lit\"", shader.Name);
            Assert.Equal(5, shader.Kind);
            Assert.Equal(3, shader.Children.Count);
            DocumentSymbol properties = shader.Children[0];
            Assert.Equal("Properties", properties.Name);
            Assert.Equal(3, properties.Kind);
            Assert.Collection(properties.Children,
                symbol => { Assert.Equal("_Color", symbol.Name); Assert.Equal(7, symbol.Kind); Assert.Empty(symbol.Children); },
                symbol => Assert.Equal("_Value", symbol.Name));
            DocumentSymbol firstSubShader = shader.Children[1];
            Assert.Equal("SubShader 1", firstSubShader.Name);
            Assert.Equal(3, firstSubShader.Kind);
            Assert.Collection(firstSubShader.Children,
                symbol => { Assert.Equal("Pass \"Forward\"", symbol.Name); Assert.Equal(6, symbol.Kind); Assert.Empty(symbol.Children); },
                symbol => Assert.Equal("Pass 2", symbol.Name));
            Assert.Equal("SubShader 2", shader.Children[2].Name);
            Assert.Equal("Pass 1", Assert.Single(shader.Children[2].Children).Name);
            AssertSpan(analysis, shader.Range, 0, text.Length);
            AssertSpan(analysis, shader.SelectionRange, text.IndexOf("\"Example/Lit\"", StringComparison.Ordinal), "\"Example/Lit\"".Length);
            AssertSpan(analysis, properties.Children[0].SelectionRange, text.IndexOf("_Color", StringComparison.Ordinal), 6);
            AssertSpan(analysis, firstSubShader.Children[0].SelectionRange, text.IndexOf("\"Forward\"", StringComparison.Ordinal), 9);
            AssertValidRanges(shader, analysis.Source);
        }

        [Theory]
        [InlineData("HLSLPROGRAM", "ENDHLSL")]
        [InlineData("HLSLINCLUDE", "ENDHLSL")]
        [InlineData("CGPROGRAM", "ENDCG")]
        [InlineData("CGINCLUDE", "ENDCG")]
        public void EmbeddedHlslBlocksSelectStartMarkerAndExposeChildSymbols(string start, string end)
        {
            string text = "Shader \"T\" { SubShader { Pass { " + start.ToLowerInvariant() + "\nfloat4 hiddenFunction() { return 0; }\n" + end + " } } }";
            DocumentAnalysis analysis = Analyze(text);
            DocumentSymbol shader = Assert.Single(DocumentSymbolProvider.Build(analysis));
            DocumentSymbol program = Assert.Single(Assert.Single(Assert.Single(shader.Children).Children).Children);
            Assert.Equal(start, program.Name);
            Assert.Equal(2, program.Kind);
            DocumentSymbol fn = Assert.Single(program.Children);
            Assert.Equal("hiddenFunction", fn.Name);
            Assert.Equal(12, fn.Kind);
            int startOffset = text.IndexOf(start.ToLowerInvariant(), StringComparison.Ordinal);
            AssertSpan(analysis, program.SelectionRange, startOffset, start.Length);
            AssertSpan(analysis, program.Range, startOffset, text.IndexOf(end, StringComparison.Ordinal) + end.Length - startOffset);
            AssertValidRanges(shader, analysis.Source);
        }

        [Theory]
        [InlineData("GLSLPROGRAM", "ENDGLSL")]
        [InlineData("GLSLINCLUDE", "ENDGLSL")]
        public void EmbeddedGlslBlocksRemainOpaque(string start, string end)
        {
            string text = "Shader \"T\" { SubShader { Pass { " + start + "\nvoid main() {}\n" + end + " } } }";
            DocumentAnalysis analysis = Analyze(text);
            DocumentSymbol shader = Assert.Single(DocumentSymbolProvider.Build(analysis));
            DocumentSymbol program = Assert.Single(Assert.Single(Assert.Single(shader.Children).Children).Children);
            Assert.Equal(start, program.Name);
            Assert.Equal(2, program.Kind);
            Assert.Empty(program.Children);
            AssertValidRanges(shader, analysis.Source);
        }

        [Fact]
        public void IncludesRemainAtTheirOwningLevelAndTopLevelBlocksAreRetained()
        {
            const string text = "CGINCLUDE\nfloat external;\nENDCG\nShader \"T\" { HLSLINCLUDE\nfloat shared;\nENDHLSL\nSubShader { CGINCLUDE\nfloat local;\nENDCG\nPass {} } }";
            List<DocumentSymbol> symbols = DocumentSymbolProvider.Build(Analyze(text));
            Assert.Equal(2, symbols.Count);
            Assert.Equal("CGINCLUDE", symbols[0].Name);
            Assert.Equal("external", Assert.Single(symbols[0].Children).Name);
            Assert.Equal("HLSLINCLUDE", symbols[1].Children[0].Name);
            Assert.Equal("shared", Assert.Single(symbols[1].Children[0].Children).Name);
            Assert.Equal("CGINCLUDE", symbols[1].Children[1].Children[0].Name);
            Assert.Equal("local", Assert.Single(symbols[1].Children[1].Children[0].Children).Name);
            Assert.Equal("Pass 1", symbols[1].Children[1].Children[1].Name);
        }

        [Fact]
        public void StandaloneHlslAndComputeBuildHierarchicalSymbols()
        {
            const string text =
                "struct SurfaceData {\n" +
                "    float3 albedo;\n" +
                "    half alpha, smoothness;\n" +
                "};\n" +
                "cbuffer UnityPerMaterial {\n" +
                "    float4 _BaseColor;\n" +
                "}\n" +
                "float _GlobalScale;\n" +
                "[numthreads(8,8,1)]\n" +
                "void CSMain(uint3 id : SV_DispatchThreadID) {}\n";
            DocumentAnalysis analysis = Analyze(text, "hlsl");
            List<DocumentSymbol> symbols = DocumentSymbolProvider.Build(analysis);
            Assert.Equal(4, symbols.Count);
            Assert.Equal("SurfaceData", symbols[0].Name);
            Assert.Equal(23, symbols[0].Kind);
            Assert.Collection(symbols[0].Children,
                f => { Assert.Equal("albedo", f.Name); Assert.Equal(8, f.Kind); },
                f => { Assert.Equal("alpha", f.Name); Assert.Equal(8, f.Kind); },
                f => { Assert.Equal("smoothness", f.Name); Assert.Equal(8, f.Kind); });
            Assert.Equal("cbuffer UnityPerMaterial", symbols[1].Name);
            Assert.Equal(3, symbols[1].Kind);
            DocumentSymbol member = Assert.Single(symbols[1].Children);
            Assert.Equal("_BaseColor", member.Name);
            Assert.Equal(8, member.Kind);
            Assert.Equal("_GlobalScale", symbols[2].Name);
            Assert.Equal(13, symbols[2].Kind);
            Assert.Equal("CSMain", symbols[3].Name);
            Assert.Equal(12, symbols[3].Kind);
            foreach (DocumentSymbol symbol in symbols) { AssertValidRanges(symbol, analysis.Source); }
            for (int length = 0; length <= text.Length; length++)
            {
                DocumentAnalysis truncated = Analyze(text.Substring(0, length), "hlsl");
                foreach (DocumentSymbol symbol in DocumentSymbolProvider.Build(truncated)) { AssertValidRanges(symbol, truncated.Source); }
            }
        }

        [Fact]
        public void UsesUtf16PositionsAndExcludesLeadingTrivia()
        {
            const string text = "// heading\r\nShader \"😀/T\" {\r\n SubShader { Pass { Name \"😀Forward\" } }\r\n}";
            DocumentAnalysis analysis = Analyze(text);
            DocumentSymbol shader = Assert.Single(DocumentSymbolProvider.Build(analysis));
            Assert.Equal(1, shader.Range.Start.Line);
            Assert.Equal(0, shader.Range.Start.Character);
            Assert.Equal(7, shader.SelectionRange.Start.Character);
            Assert.Equal(13, shader.SelectionRange.End.Character);
            AssertValidRanges(shader, analysis.Source);
        }

        [Theory]
        [InlineData("Shader { SubShader { Pass {} } }")]
        [InlineData("Shader \"T\" { Properties { [HDR] }")]
        [InlineData("Shader \"T\" { SubShader { Pass { Name\n Pass { Name \"Next\" } } }")]
        [InlineData("Shader \"T\" { SubShader { Pass { HLSLPROGRAM\nfloat unfinished() { }")]
        public void MalformedNodesHaveSafeNamesAndContainedSelections(string text)
        {
            DocumentAnalysis analysis = Analyze(text);
            Assert.NotEmpty(analysis.Parse!.Diagnostics);
            List<DocumentSymbol> symbols = DocumentSymbolProvider.Build(analysis);
            Assert.NotEmpty(symbols);
            foreach (DocumentSymbol symbol in symbols) { AssertValidRanges(symbol, analysis.Source); }
        }

        [Fact]
        public void EveryTruncationHasValidRanges()
        {
            const string text = "Shader \"T\" { Properties { [HDR] _X (\"X\", Float) = 0 } SubShader { Pass { Name \"P\"\nHLSLPROGRAM\nfloat f() {}\nENDHLSL } Pass {} } }";
            for (int length = 0; length <= text.Length; length++)
            {
                DocumentAnalysis analysis = Analyze(text.Substring(0, length));
                foreach (DocumentSymbol symbol in DocumentSymbolProvider.Build(analysis)) { AssertValidRanges(symbol, analysis.Source); }
            }
        }

        [Fact]
        public void EmptyUnsupportedAndOversizedDocumentsHaveNoSymbols()
        {
            Assert.Empty(DocumentSymbolProvider.Build(Analyze("")));
            Assert.Empty(DocumentSymbolProvider.Build(Analyze("Shader \"T\" {}", "hlsl")));
            Assert.Empty(DocumentSymbolProvider.Build(Analyze(new string(' ', ShaderLabParser.MaximumSourceLength + 1))));
        }

        [Fact]
        public void MissingNameFallsBackAndRecoveryRetainsFollowingPass()
        {
            DocumentSymbol shader = Assert.Single(DocumentSymbolProvider.Build(Analyze("Shader { SubShader { Pass { Name\n Pass { Name \"Next\" } } }")));
            Assert.Equal("Shader", shader.Name);
            DocumentSymbol subShader = Assert.Single(shader.Children);
            Assert.Collection(subShader.Children,
                symbol => Assert.Equal("Pass 1", symbol.Name),
                symbol => Assert.Equal("Pass \"Next\"", symbol.Name));
        }

        private static DocumentAnalysis Analyze(string text, string languageId = "shaderlab")
        {
            DocumentStore store = new DocumentStore();
            store.Open("file:///outline.shader", languageId, text, 1);
            return new DocumentAnalysis(store.Get("file:///outline.shader")!);
        }

        private static void AssertSpan(DocumentAnalysis analysis, LspRange range, int start, int length)
        {
            TextPosition expectedStart = analysis.Source.GetPosition(start);
            TextPosition expectedEnd = analysis.Source.GetPosition(start + length);
            Assert.Equal(expectedStart.Line, range.Start.Line);
            Assert.Equal(expectedStart.Character, range.Start.Character);
            Assert.Equal(expectedEnd.Line, range.End.Line);
            Assert.Equal(expectedEnd.Character, range.End.Character);
        }

        private static void AssertValidRanges(DocumentSymbol symbol, TextSnapshot source)
        {
            Assert.False(string.IsNullOrWhiteSpace(symbol.Name));
            int start = Offset(source, symbol.Range.Start);
            int end = Offset(source, symbol.Range.End);
            Assert.InRange(start, 0, source.Length);
            Assert.InRange(end, start, source.Length);
            Assert.InRange(Offset(source, symbol.SelectionRange.Start), start, end);
            Assert.InRange(Offset(source, symbol.SelectionRange.End), Offset(source, symbol.SelectionRange.Start), end);
            foreach (DocumentSymbol child in symbol.Children)
            {
                Assert.InRange(Offset(source, child.Range.Start), start, end);
                Assert.InRange(Offset(source, child.Range.End), start, end);
                AssertValidRanges(child, source);
            }
        }

        private static int Offset(TextSnapshot source, LspPosition position)
        {
            return source.GetOffset(new TextPosition(position.Line, position.Character));
        }
    }
}
