using System;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.LanguageServer.Features;
using ShaderLab.LanguageServer.Protocol;
using ShaderLab.Syntax;
using ShaderLab.Workspaces;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class HoverProviderTests
    {
        private static DocumentAnalysis Analyze(string text, string language = "shaderlab")
        {
            DocumentStore store = new DocumentStore();
            store.Open("file:///hover.shader", language, text, 1);
            return new DocumentAnalysis(store.Get("file:///hover.shader")!);
        }

        [Theory]
        [InlineData("Shader")]
        [InlineData("Properties")]
        [InlineData("SubShader")]
        [InlineData("Pass")]
        [InlineData("Tags")]
        [InlineData("Stencil")]
        [InlineData("GrabPass")]
        [InlineData("Cull")]
        [InlineData("ZWrite")]
        [InlineData("ZTest")]
        [InlineData("Blend")]
        [InlineData("BlendOp")]
        [InlineData("ColorMask")]
        [InlineData("Offset")]
        [InlineData("AlphaToMask")]
        [InlineData("Fallback")]
        [InlineData("CustomEditor")]
        [InlineData("Ref")]
        [InlineData("CompFront")]
        public void CommonKeywordsHavePlaintextAndExactTokenRanges(string keyword)
        {
            string text = "Shader \"T\" { Properties {} SubShader { Cull Back\nZWrite On\nZTest LEqual\nBlend One Zero\nBlendOp Add\nColorMask RGBA\nOffset 1, 2\nAlphaToMask On\nTags {} GrabPass {} Stencil { Ref 1\nCompFront Always } Pass {} } Fallback Off\nCustomEditor \"Editor\" }";
            DocumentAnalysis analysis = Analyze(text);
            int start = keyword == "Pass" ? text.IndexOf(" Pass {}", StringComparison.Ordinal) + 1 : text.IndexOf(keyword, StringComparison.Ordinal);
            for (int offset = start; offset < start + keyword.Length; offset++)
            {
                HoverResult hover = Assert.IsType<HoverResult>(HoverProvider.Build(analysis, offset));
                Assert.Equal("plaintext", hover.Contents.Kind);
                Assert.NotEmpty(hover.Contents.Value);
                Assert.Equal(analysis.Source.GetPosition(start).Line, hover.Range.Start.Line);
                Assert.Equal(analysis.Source.GetPosition(start).Character, hover.Range.Start.Character);
                Assert.Equal(analysis.Source.GetPosition(start + keyword.Length).Character, hover.Range.End.Character);
            }
            Assert.Null(HoverProvider.Build(analysis, start + keyword.Length));
        }

        [Fact]
        public void PropertyDeclarationsAndReferencesDescribeLabelTypeAndDefault()
        {
            const string text = "Shader \"T\" { Properties { [Enum(Off,0,Back,2)] _Cull (\"Face culling\", Range(0, 2)) = 2 } SubShader { Cull [_Cull] } }";
            DocumentAnalysis analysis = Analyze(text);
            HoverResult declaration = Assert.IsType<HoverResult>(HoverProvider.Build(analysis, text.IndexOf("_Cull", StringComparison.Ordinal)));
            HoverResult reference = Assert.IsType<HoverResult>(HoverProvider.Build(analysis, text.LastIndexOf("_Cull", StringComparison.Ordinal)));
            Assert.Equal(declaration.Contents.Value, reference.Contents.Value);
            Assert.Contains("_Cull", declaration.Contents.Value);
            Assert.Contains("\"Face culling\"", declaration.Contents.Value);
            Assert.Contains("Type: Range(0, 2)", declaration.Contents.Value);
            Assert.Contains("Default: 2", declaration.Contents.Value);
            Assert.Equal(5, reference.Range.End.Character - reference.Range.Start.Character);
        }

        [Theory]
        [InlineData("Float")]
        [InlineData("Range(0,1)")]
        [InlineData("Color")]
        [InlineData("Vector")]
        [InlineData("2D")]
        public void PropertyTypeKeywordsHaveHover(string type)
        {
            string text = "Shader \"T\" { Properties { _X (\"X\", " + type + ") = 0 } }";
            Assert.NotNull(HoverProvider.Build(Analyze(text), text.IndexOf(type, StringComparison.Ordinal)));
        }

        [Theory]
        [InlineData("// Cull Back\n", "Cull")]
        [InlineData("/* Cull Back */", "Cull")]
        [InlineData("Name \"Cull\"", "Cull")]
        [InlineData("LOD 123", "123")]
        [InlineData("Cull Back", "Back")]
        [InlineData("Mystery Float", "Float")]
        [InlineData("HLSLPROGRAM\nfloat4 Cull;\nENDHLSL", "Cull")]
        [InlineData("CGPROGRAM\nfloat4 Cull;\nENDCG", "Cull")]
        [InlineData("HLSLINCLUDE\nCull", "Cull")]
        [InlineData("CGINCLUDE\nCull", "Cull")]
        public void RejectsCommentsStringsNumbersValuesUnknownSyntaxAndEmbeddedBodies(string body, string target)
        {
            string text = "Shader \"T\" { SubShader { Pass { " + body + " } } }";
            Assert.Null(HoverProvider.Build(Analyze(text), text.IndexOf(target, StringComparison.Ordinal)));
        }

        [Fact]
        public void RejectsPropertyLabelsDefaultsAttributesAndReferencePunctuation()
        {
            const string text = "Shader \"T\" { Properties { [Toggle] _X (\"Cull\", Float) = 123 } SubShader { Cull [_X] } }";
            DocumentAnalysis analysis = Analyze(text);
            foreach (string target in new[] { "Toggle", "\"Cull\"", "123", "[_X]", "] }" })
            {
                Assert.Null(HoverProvider.Build(analysis, text.IndexOf(target, StringComparison.Ordinal)));
            }
        }

        [Fact]
        public void UsesUtf16PositionsAcrossCrLfAndNonBmpText()
        {
            const string text = "Shader \"😀\" {\r\n SubShader { /*😀*/ Cull Back } }";
            int offset = text.IndexOf("Cull", StringComparison.Ordinal);
            HoverResult hover = Assert.IsType<HoverResult>(HoverProvider.Build(Analyze(text), offset));
            Assert.Equal(1, hover.Range.Start.Line);
            Assert.Equal(" SubShader { /*😀*/ ".Length, hover.Range.Start.Character);
            Assert.Equal(hover.Range.Start.Character + 4, hover.Range.End.Character);
        }

        [Fact]
        public void OffsetBoundariesAreHalfOpenAndDoNotSnap()
        {
            const string text = "Cull Back ";
            DocumentAnalysis analysis = Analyze(text);
            Assert.NotNull(HoverProvider.Build(analysis, 0));
            foreach (int offset in new[] { -1, 4, 9, text.Length, text.Length + 1, int.MaxValue })
            {
                Assert.Null(HoverProvider.Build(analysis, offset));
            }
            Assert.Null(HoverProvider.Build(Analyze(""), 0));
        }

        [Fact]
        public void ReferencesRequireUniqueCaseSensitiveDeclarationInSameShader()
        {
            const string property = "Properties { _X (\"X\", Float) = 1 } ";
            foreach (string text in new[]
            {
                "Shader \"T\" { SubShader { Cull [_X] } }",
                "Shader \"T\" { " + property + "SubShader { Cull [_x] } }",
                "Shader \"A\" { " + property + "} Shader \"B\" { SubShader { Cull [_X] } }",
                "Shader \"T\" { " + property + property + "SubShader { Cull [_X] } }"
            })
            {
                Assert.Null(HoverProvider.Build(Analyze(text), text.LastIndexOf("[_", StringComparison.Ordinal) + 1));
            }
        }

        [Fact]
        public void StencilPassHasOperationDescriptionRatherThanBlockDescription()
        {
            const string text = "Shader \"T\" { SubShader { Stencil { Pass Replace } } }";
            HoverResult hover = Assert.IsType<HoverResult>(HoverProvider.Build(Analyze(text), text.IndexOf("Pass", StringComparison.Ordinal)));
            Assert.Contains("stencil operation", hover.Contents.Value);
        }

        [Theory]
        [InlineData("HLSLPROGRAM", "ENDHLSL")]
        [InlineData("HLSLINCLUDE", "ENDHLSL")]
        [InlineData("CGPROGRAM", "ENDCG")]
        [InlineData("CGINCLUDE", "ENDCG")]
        public void EmbeddedMarkersHaveHoverButBodyDoesNot(string start, string end)
        {
            string text = start + "\nCull\n" + end;
            DocumentAnalysis analysis = Analyze(text);
            Assert.NotNull(HoverProvider.Build(analysis, 0));
            Assert.Null(HoverProvider.Build(analysis, start.Length + 1));
            Assert.NotNull(HoverProvider.Build(analysis, text.IndexOf(end, StringComparison.Ordinal)));
        }

        [Fact]
        public void MalformedAndTruncatedInputDoesNotThrowOrInventMissingTokenHover()
        {
            const string text = "Shader \"T\" { Properties { [HDR] _X (\"X\", Range(0,1)) = 0 } SubShader { Cull [_X] } }";
            for (int length = 0; length <= text.Length; length++)
            {
                DocumentAnalysis analysis = Analyze(text.Substring(0, length));
                for (int offset = 0; offset <= length; offset++) { HoverProvider.Build(analysis, offset); }
                Assert.Null(HoverProvider.Build(analysis, length));
            }
            string malformed = "Shader \"T\" { SubShader { Cull";
            Assert.NotNull(HoverProvider.Build(Analyze(malformed), malformed.Length - 1));
        }

        [Fact]
        public void UnanalyzedDocumentsReturnNull()
        {
            Assert.Null(HoverProvider.Build(Analyze("Shader", "hlsl"), 0));
            Assert.Null(HoverProvider.Build(Analyze(new string(' ', ShaderLabParser.MaximumSourceLength + 1)), 0));
        }
    }
}
