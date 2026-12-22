using System.Collections.Generic;
using System.Linq;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.LanguageServer.Features;
using ShaderLab.LanguageServer.Protocol;
using ShaderLab.Workspaces;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class CompletionProviderTests
    {
        [Theory]
        [InlineData("Shader \"S\" { Properties { _Tex (\"Texture\", 2|) = \"\" {} } }", "2D")]
        [InlineData("Shader \"S\" { Properties { _Tex (\"Texture\", 2|) = \"\" {} } }", "2DArray")]
        [InlineData("Shader \"S\" { Properties { _Tex (\"Texture\", 3|) = \"\" {} } }", "3D")]
        [InlineData("|", "Shader")]
        [InlineData("Sha|", "Shader")]
        [InlineData("Shader \"S\" { | }", "SubShader")]
        [InlineData("Shader \"S\" { SubShader { | } }", "Pass")]
        [InlineData("Shader \"S\" { SubShader { Pass { | } } }", "HLSLPROGRAM")]
        [InlineData("Shader \"S\" { SubShader { Stencil { | } } }", "Ref")]
        [InlineData("Shader \"S\" { SubShader { Pass { Stencil { | } } } }", "Comp")]
        [InlineData("Shader \"S\" { SubShader { Pass { ZW| } } }", "ZWrite")]
        public void SuggestsMembersForTheirContainingBlock(string source, string expected)
        {
            Assert.Contains(Complete(source), item => item.Label == expected);
        }

        [Theory]
        [InlineData("Shader \"S\" { | }", "Cull")]
        [InlineData("Shader \"S\" { Properties { | } }", "Shader")]
        [InlineData("Shader \"S\" { SubShader { Stencil { | } } }", "SubShader")]
        [InlineData("Shader \"S\" { SubShader { Pass { | } } }", "Properties")]
        public void DoesNotMixUnrelatedMemberContexts(string source, string unexpected)
        {
            Assert.DoesNotContain(Complete(source), item => item.Label == unexpected);
        }

        [Theory]
        [InlineData("Shader \"S\" { SubShader { Pass { |", "Cull")]
        [InlineData("Shader \"S\" { Properties { _P (\"P\", |", "Float")]
        [InlineData("Shader \"S\" { Properties { [|", "HDR")]
        [InlineData("Shader \"S\" { Properties { [Hi|", "HideInInspector")]
        [InlineData("Shader \"S\" { Properties { [HDR] _P (\"P\", Co|", "Color")]
        [InlineData("Shader \"S\" { SubShader { Cull Back\n|", "Pass")]
        [InlineData("Shader \"S\" { SubShader { Pass {} |", "Pass")]
        [InlineData("Shader \"S\" { SubShader {} |", "Fallback")]
        [InlineData("Shader \"S\" {} |", "Shader")]
        public void HandlesIncompleteSyntaxAndTokenEndBoundaries(string source, string expected)
        {
            Assert.Contains(Complete(source), item => item.Label == expected);
        }

        [Theory]
        [InlineData("// |")]
        [InlineData("// comment|")]
        [InlineData("/* | */")]
        [InlineData("/* unterminated|")]
        [InlineData("Shader \"S|\" {}")]
        [InlineData("Shader \"S|")]
        [InlineData("Shader \"escaped\\\"|")]
        [InlineData("Shader \"S\" { SubShader { Pass { HLSLPROGRAM\n|\nENDHLSL } } }")]
        [InlineData("Shader \"S\" { SubShader { Pass { CGPROGRAM\nfloat x;|")]
        [InlineData("Shader \"S\" { HLSLINCLUDE|")]
        [InlineData("Shader \"S\" { CGINCLUDE\n|")]
        public void RejectsCommentsStringsAndOpaqueProgramsIncludingEof(string source)
        {
            Assert.Empty(Complete(source));
        }

        [Theory]
        [InlineData("Shader \"S\" { SubShader { Cull | } }")]
        [InlineData("Shader \"S\" { SubShader { Cull B| } }")]
        [InlineData("Shader \"S\" { SubShader { Pass { Blend SrcAlpha | } } }")]
        [InlineData("Shader \"S\" { SubShader { Stencil { Comp | } } }")]
        [InlineData("Shader |")]
        [InlineData("Shader \"S\" { Fallback | }")]
        [InlineData("Shader \"S\" { Properties { _P (\"P\", Range(0, |)) = 0 } }")]
        [InlineData("Shader \"S\" { Properties { _P (\"P\", Float) = | } }")]
        public void DoesNotOfferKeywordsInArgumentOrDefaultSlots(string source)
        {
            Assert.Empty(Complete(source));
        }

        [Fact]
        public void OffersOnlyDeclaredPropertiesInRenderStateReference()
        {
            List<CompletionItem> items = Complete("Shader \"S\" { Properties { [HDR] _Color (\"Color\", Color) = (1,1,1,1)\n_Cull (\"Cull\", Float) = 2 } SubShader { Cull [_C|] } }");
            Assert.Equal(new[] { "_Color", "_Cull" }, items.Select(item => item.Label));
            Assert.All(items, item => Assert.Equal(6, item.Kind));
        }

        [Fact]
        public void PropertyReferencesStayWithinTheContainingShader()
        {
            List<CompletionItem> items = Complete("Shader \"Other\" { Properties { _Other (\"Other\", Float) = 0 } } Shader \"Current\" { Properties { _Local (\"Local\", Float) = 1 } SubShader { Cull [|] } }");
            Assert.Equal(new[] { "_Local" }, items.Select(item => item.Label));
        }

        [Fact]
        public void DoesNotTreatClosedCommentsOrProgramEndsAsOpaque()
        {
            Assert.Contains(Complete("/* comment */|"), item => item.Label == "Shader");
            Assert.Contains(Complete("// comment\n|"), item => item.Label == "Shader");
            Assert.Contains(Complete("Shader \"S\" { SubShader { Pass { HLSLPROGRAM\nENDHLSL\n|"), item => item.Label == "Cull");
        }

        [Fact]
        public void UnavailableAnalysisAndInvalidOffsetsHaveNoCandidates()
        {
            DocumentAnalysis unsupported = Analyze("", "hlsl");
            Assert.Empty(CompletionProvider.Build(unsupported, 0));
            DocumentAnalysis analysis = Analyze("");
            Assert.Empty(CompletionProvider.Build(analysis, -1));
            Assert.Empty(CompletionProvider.Build(analysis, 1));
        }

        private static List<CompletionItem> Complete(string marked)
        {
            int offset = marked.IndexOf('|');
            Assert.True(offset >= 0);
            return CompletionProvider.Build(Analyze(marked.Remove(offset, 1)), offset);
        }

        private static DocumentAnalysis Analyze(string text, string languageId = "shaderlab")
        {
            DocumentStore store = new DocumentStore();
            store.Open("file:///completion.shader", languageId, text, 1);
            return new DocumentAnalysis(store.Get("file:///completion.shader")!);
        }
    }
}
