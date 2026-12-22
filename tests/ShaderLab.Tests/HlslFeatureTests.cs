using System.Linq;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.LanguageServer.Features;
using ShaderLab.Workspaces;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class HlslFeatureTests
    {
        private static DocumentAnalysis Analyze(string source, string language = "hlsl")
        {
            DocumentStore store = new DocumentStore(); store.Open("file:///test", language, source, 1);
            return new DocumentAnalysis(store.Get("file:///test")!);
        }
        [Theory]
        [InlineData("float", "scalar")]
        [InlineData("float2", "2-component vector")]
        [InlineData("half4x4", "4-row, 4-column matrix")]
        [InlineData("uint3", "unsigned integer")]
        [InlineData("bool", "Boolean")]
        [InlineData("void", "no return value")]
        public void BuiltinTypeHoverExplainsShapeAndElement(string name, string expected)
        {
            DocumentAnalysis analysis = Analyze(name + " value;");
            var hover = HlslFeatureProvider.Hover(analysis, 1);
            Assert.NotNull(hover);
            Assert.Contains(expected, hover!.Contents.Value);
            Assert.Equal(0, hover.Range.Start.Character);
            Assert.Equal(name.Length, hover.Range.End.Character);
        }
        [Theory]
        [InlineData("float5")]
        [InlineData("float2x5")]
        [InlineData("TextureCustom")]
        public void UnknownTypeSpellingsDoNotInventBuiltinHover(string name)
        { Assert.Null(HlslFeatureProvider.Hover(Analyze(name + " value;"), 1)); }

        [Fact]
        public void BuiltinTypeHoverRespectsEmbeddedRangesAndComments()
        {
            string source = "Shader \"中😀\" { SubShader { Pass { HLSLPROGRAM\nfloat2 value; // float2\nENDHLSL } } }";
            DocumentAnalysis analysis = Analyze(source, "shaderlab");
            var hover = HlslFeatureProvider.Hover(analysis, source.IndexOf("float2", System.StringComparison.Ordinal) + 1);
            Assert.NotNull(hover);
            Assert.Equal(1, hover!.Range.Start.Line);
            Assert.Null(HlslFeatureProvider.Hover(analysis, source.LastIndexOf("float2", System.StringComparison.Ordinal) + 1));
        }

        [Fact]
        public void FunctionHoverPreservesSignatureAndAllOverloadCandidatesWithoutBodies()
        {
            string source = "static float4 Shade(in float2 uv, float scale = 1) : SV_Target { return 0; }\nfloat Shade(float value);\nfloat f(){ return Shade(1); }";
            var hover = HlslFeatureProvider.Hover(Analyze(source), source.LastIndexOf("Shade", System.StringComparison.Ordinal) + 1);
            Assert.NotNull(hover);
            Assert.Contains("static float4 Shade(in float2 uv, float scale = 1) : SV_Target", hover!.Contents.Value);
            Assert.Contains("float Shade(float value)", hover.Contents.Value);
            Assert.Contains("Multiple candidates", hover.Contents.Value);
            Assert.DoesNotContain("return 0", hover.Contents.Value);
        }

        [Theory]
        [InlineData("float f() { float local; }", false)]
        [InlineData("float f() { float local; ", true)]
        [InlineData("float f() { float local; { }", true)]
        public void CompletionAtScopeEndDistinguishesClosedAndUnfinishedBodies(string source, bool expected)
        {
            var items = HlslFeatureProvider.Completion(Analyze(source), source.Length);
            Assert.Equal(expected, items.Any(i => i.Label == "local"));
        }
        [Theory]
        [InlineData("float f() { for(int i=0;i<1;i++) {}", false)]
        [InlineData("float f() { for(int i=0;i<1;i++) i++;", false)]
        [InlineData("float f() { for(int i=0;i<1;i++) {", true)]
        public void LoopCompletionRespectsBodyCompletion(string source, bool visible)
        {
            Assert.Equal(visible, HlslFeatureProvider.Completion(Analyze(source), source.Length).Any(i => i.Label == "i"));
        }
        [Fact]
        public void DirectiveCommentDoesNotCreateGhostDeclarationsOrDefinitions()
        {
            string source = "#define X /*\nfloat ghost;\n#if FAKE\n*/\nfloat real;\nfloat f() { return ghost; }";
            DocumentAnalysis analysis = Analyze(source);
            Assert.DoesNotContain(analysis.HlslSemantics!.Symbols, s => s.Name == "ghost");
            Assert.Empty(HlslFeatureProvider.Definitions(analysis, source.LastIndexOf("ghost", System.StringComparison.Ordinal)));
            Assert.DoesNotContain(HlslFeatureProvider.Completion(analysis, source.LastIndexOf("ghost", System.StringComparison.Ordinal)), i => i.Label == "ghost");
        }

        [Fact]
        public void DefinitionsAndHoverUseLexicalBinding()
        {
            string source = "float value; float f(float value) { return value; }";
            DocumentAnalysis analysis = Analyze(source);
            int offset = source.LastIndexOf("value", System.StringComparison.Ordinal);
            Assert.Equal(source.IndexOf("value)", System.StringComparison.Ordinal), HlslFeatureProvider.Definitions(analysis, offset).Single().Range.Start.Character);
            Assert.Contains("Parameter float value", HlslFeatureProvider.Hover(analysis, offset)!.Contents.Value);
        }
        [Fact]
        public void CompletionUsesKnownMembersAndLocalScope()
        {
            string source = "struct S { float field; }; float f(S input) { float local; input. }";
            DocumentAnalysis analysis = Analyze(source);
            int offset = source.IndexOf("input. }", System.StringComparison.Ordinal) + 6;
            Assert.Contains(HlslFeatureProvider.Completion(analysis, offset), i => i.Label == "field");
            Assert.DoesNotContain(HlslFeatureProvider.Completion(analysis, offset), i => i.Label == "local");
            int localOffset = source.IndexOf("input. }", System.StringComparison.Ordinal);
            Assert.Contains(HlslFeatureProvider.Completion(analysis, localOffset), i => i.Label == "local");
        }
        [Theory]
        [InlineData("float f() { // abc", "abc")]
        [InlineData("float f() { /* abc */ }", "abc")]
        [InlineData("float f() { \"abc\"; }", "abc")]
        public void CommentsAndStringsDoNotOfferSemanticResults(string source, string marker)
        {
            DocumentAnalysis analysis = Analyze(source); int offset = source.IndexOf(marker, System.StringComparison.Ordinal) + 1;
            Assert.Empty(HlslFeatureProvider.Completion(analysis, offset));
            Assert.Empty(HlslFeatureProvider.Definitions(analysis, offset));
            Assert.Null(HlslFeatureProvider.Hover(analysis, offset));
        }
        [Fact]
        public void EmbeddedDefinitionsHaveHostPositionsAndRemainIsolated()
        {
            string source = "Shader \"中😀\" { SubShader { Pass { HLSLPROGRAM\nfloat x; float f(){return x;}\nENDHLSL } Pass { HLSLPROGRAM\nfloat f(){return x;}\nENDHLSL } } }";
            DocumentAnalysis analysis = Analyze(source, "shaderlab");
            Assert.Single(HlslFeatureProvider.Definitions(analysis, source.IndexOf("return x", System.StringComparison.Ordinal) + 7));
            Assert.Empty(HlslFeatureProvider.Definitions(analysis, source.LastIndexOf("return x", System.StringComparison.Ordinal) + 7));
        }
        [Fact]
        public void PublishesOnlyCertainLexicalErrorsNotMacroParseFailures()
        {
            Assert.Empty(DiagnosticsProvider.Build(Analyze("MACRO(X)\nfloat f( {")).Diagnostics);
            Assert.Single(DiagnosticsProvider.Build(Analyze("float f() { /* unfinished")).Diagnostics);
        }
    }
}
