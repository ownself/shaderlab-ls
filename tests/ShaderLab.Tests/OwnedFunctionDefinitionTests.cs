using System;
using System.Threading;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.Text;
using ShaderLab.Workspaces;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class OwnedFunctionDefinitionTests
    {
        private static DocumentAnalysis Host(string text)
        {
            var documents = new DocumentStore();
            const string uri = "file:///owned.shader";
            documents.Open(uri, "shaderlab", "Shader \"T\" { SubShader { Pass { HLSLPROGRAM\n#error unrelated strict failure\n" + text + "\nENDHLSL\n} } }", 1);
            return new DocumentAnalysis(documents.Get(uri)!);
        }
        [Theory]
        [InlineData("v.vertex", "v", "VertexInput v")]
        [InlineData("o.clipPos", "o", "VertexOutput o")]
        [InlineData("ComputeScreenPos(ase_clipPos)", "ase_clipPos", "float4 ase_clipPos")]
        [InlineData("= screenPos", "screenPos", "float4 screenPos")]
        [InlineData("= positionCS", "positionCS", "float4 positionCS")]
        public void ConstantBufferEndDoesNotHideFollowingVertexFunction(string use, string name, string declaration)
        {
            const string text = "struct VertexInput { float4 vertex : POSITION; UNITY_VERTEX_INPUT_INSTANCE_ID };\n" +
                "struct VertexOutput { float4 clipPos : SV_POSITION; float4 uv : TEXCOORD0; UNITY_VERTEX_OUTPUT_STEREO };\n" +
                "CBUFFER_START(UnityPerMaterial)\nfloat4 _MainTextureUV;\nCBUFFER_END\n\n" +
                "VertexOutput VertexFunction(VertexInput v) {\nVertexOutput o = (VertexOutput)0;\n" +
                "UNITY_SETUP_INSTANCE_ID(v); UNITY_TRANSFER_INSTANCE_ID(v,o); UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);\n" +
                "float4 ase_clipPos = TransformObjectToHClip((v.vertex).xyz);\n" +
                "float4 screenPos = ComputeScreenPos(ase_clipPos); o.uv = screenPos;\n" +
                "float3 positionWS = TransformObjectToWorld(v.vertex.xyz);\n" +
                "float4 positionCS = TransformWorldToHClip(positionWS); o.clipPos = positionCS; return o; }";
            var documents = new DocumentStore(); const string uri = "file:///constant-buffer.shader";
            string pass = "Pass { HLSLPROGRAM\n#include \"missing.hlsl\"\n" + text + "\nENDHLSL\n}";
            documents.Open(uri, "shaderlab", "Shader \"T\" { SubShader { " + pass + pass + " } }", 1);
            var host = new DocumentAnalysis(documents.Get(uri)!);
            int start = 0;
            for (int i = 0; i < 2; i++)
            {
                start = host.Source.Text.IndexOf(text, start, StringComparison.Ordinal);
                int offset = start + text.IndexOf(use, StringComparison.Ordinal) + use.IndexOf(name, StringComparison.Ordinal);
                var result = OwnedFunctionDefinition.Query(host, offset) ?? OwnedFunctionDefinition.QueryPotential(host, offset);
                Assert.NotNull(result);
                var location = Assert.Single(result.Locations);
                var expected = host.Source.GetPosition(start + text.IndexOf(declaration, StringComparison.Ordinal) + declaration.LastIndexOf(' ') + 1);
                Assert.Equal(expected.Line, location.Range.Start.Line);
                Assert.Equal(expected.Character, location.Range.Start.Character);
                start += text.Length;
            }
        }

        [Theory]
        [InlineData("float Foo(float input){return @input;}", "float input")]
        [InlineData("float Foo(float x){if(x); else; return @x;}", "float x")]
        [InlineData("float Foo(float x){if(x){x++;} else if(x); else {x--;} return @x;}", "float x")]
        [InlineData("float Foo(float x){while(x); for(;;); do; while(x); return @x;}", "float x")]
        [InlineData("float Foo(float x){switch(x){default: break;} return @x;}", "float x")]
        [InlineData("float Foo(float x){if(x)[branch]; else [flatten]; return @x;}", "float x")]
        [InlineData("float Foo(float x){while(x)[loop]{} for(;;)[loop]; return @x;}", "float x")]
        [InlineData("float Foo(float x){[branch][flatten] if(x)[branch]{} return @x;}", "float x")]
        [InlineData("float Foo(float x){if(x)[branch] while(x)[loop]; return @x;}", "float x")]
        [InlineData("float Foo(float input){float local=input; return @local;}", "float local")]
        [InlineData("float Foo(float x){{float x=1; x++;} return @x;}", "float x")]
        [InlineData("float Foo(float x){{float x=1; @x++;} return x;}", "float x=1")]
        [InlineData("float Foo(float x){{@x++; float x=1;} return x;}", "float x")]
        [InlineData("float Foo(float x){for(int x=0;x<2;x++){@x++;} return x;}", "int x")]
        [InlineData("float Foo(float x){for(int x=0;x<2;x++){} return @x;}", "float x")]
        [InlineData("float Foo(float x){for(int x=0;x<2;@x++){} return x;}", "int x")]
        public void CompleteOwnedFunctionUsesLexicalVisibility(string marked, string declaration)
        {
            int marker = marked.IndexOf('@');
            var host = Host(marked.Remove(marker, 1));
            int start = host.Source.Text.IndexOf(marked.Remove(marker, 1), StringComparison.Ordinal);
            var result = OwnedFunctionDefinition.Query(host, start + marker);
            Assert.NotNull(result);
            Assert.Equal("OwnedFunctionLocal", result.Outcome);
            Assert.Equal("NotRequested", result.SemanticStatus);
            var expected = host.Source.GetPosition(host.Source.Text.IndexOf(declaration, StringComparison.Ordinal) + declaration.IndexOf(' ') + 1);
            var location = Assert.Single(result.Locations);
            Assert.Equal(expected.Line, location.Range.Start.Line); Assert.Equal(expected.Character, location.Range.Start.Character);
            Assert.Empty(host.RoutedEntries); Assert.Null(host.DependencySnapshot);
        }
        [Theory]
        [InlineData("float Foo(float @input){return input;}")]
        [InlineData("float Foo(float input){float @local=input; return local;}")]
        [InlineData("float3 Foo(){/*😀*/LodLevelInputData lodLevelInputData = GetLodLevelInputDataInit(); uint _METALLIC = 0; float3 @WorldTangent = float3(0,0,1), WorldBiTangent = float3(1,0,0);return WorldTangent;}")]
        [InlineData("float3 Foo(){/*😀*/LodLevelInputData lodLevelInputData = GetLodLevelInputDataInit(); uint _METALLIC = 0; float3 WorldTangent = float3(0,0,1), @WorldBiTangent = float3(1,0,0);return WorldTangent;}")]
        [InlineData("float Foo(){float @first=outer(inner()),second=1;return first;}")]
        [InlineData("float3 Foo(){float3 @WorldTangent=float3(0,0,1),WorldBiTangent=float3(1,0,0);return WorldTangent;}")]
        [InlineData("float3 Foo(){float3 WorldTangent=float3(0,0,1),@WorldBiTangent=float3(1,0,0);return WorldTangent;}")]
        [InlineData("float Foo(){/*😀*/float @first=0,second=1,third=2;return third;}")]
        [InlineData("float Foo(){/*😀*/float first=0,@second=1,third=2;return third;}")]
        [InlineData("float Foo(){/*😀*/float first=0,second=1,@third=2;return third;}")]
        public void RecognizedOriginalDeclarationNameNavigatesToItself(string marked)
        {
            int marker = marked.IndexOf('@'); string text = marked.Remove(marker, 1);
            var host = Host(text);
            int offset = host.Source.Text.IndexOf(text, StringComparison.Ordinal) + marker;
            var result = OwnedFunctionDefinition.Query(host, offset);
            Assert.NotNull(result);
            Assert.Equal("PhysicalDeclarationSelf", result.Outcome);
            var location = Assert.Single(result.Locations);
            var expected = host.Source.GetPosition(offset);
            Assert.Equal(expected.Line, location.Range.Start.Line);
            Assert.Equal(expected.Character, location.Range.Start.Character);
            Assert.Equal(expected.Character + result.Candidates[0].Signature.Length, location.Range.End.Character);
            Assert.Equal(expected.Line, location.Range.End.Line);
            Assert.Contains("not an expression binding", result.Interpretation);
            Assert.Empty(host.RoutedEntries);
        }
        [Theory]
        [InlineData("float Foo(float input){float @local=0;float local=1;return input;}")]
        [InlineData("float Foo(){float @first=0,second=1,second=2;return first;}")]
        [InlineData("float Foo(){float first=0,@second=1;float first=2;return second;}")]
        [InlineData("float Foo(){float @first=0,second;return first;}")]
        [InlineData("float Foo(){float first,@second=1;return second;}")]
        [InlineData("float Foo(){float @first=0,second=();return first;}")]
        [InlineData("float Foo(){float @first=0,second=float3();return first;}")]
        [InlineData("float Foo(){float @first=0,second=42();return first;}")]
        [InlineData("float Foo(){float @first=0,second=42(1);return first;}")]
        [InlineData("float Foo(){float first=float3(0,0,),@second=1;return second;}")]
        [InlineData("float Foo(){float @first=0,second=1;float other=float3(0,);return first;}")]
        [InlineData("float Foo(){float @first=0,second=1;float Inner(){return first;}return first;}")]
        [InlineData("float Foo(){float @first=0,\n#if A\nsecond=1;\n#endif\nreturn first;}")]
        [InlineData("float Foo(){float @first=0,second=1,;return first;}")]
        [InlineData("float Foo(float @input){return input; if(input)}")]
        [InlineData("float Foo(float input){float @local=;return input;}")]
        [InlineData("float @global; float Foo(){return global;}")]
        public void UncertainOrUnsupportedDeclarationNamesDoNotBecomeUseBindings(string marked)
        {
            int marker = marked.IndexOf('@'); string text = marked.Remove(marker, 1);
            var host = Host(text);
            Assert.Null(OwnedFunctionDefinition.Query(host, host.Source.Text.IndexOf(text, StringComparison.Ordinal) + marker));
        }
        [Theory]
        [InlineData("float Foo(float x){return @x; if(x)[branch]}")]
        [InlineData("float Foo(float x){return @x; while(x)[loop]}")]
        [InlineData("float Foo(float x){return @x; for(;;)[loop]}")]
        [InlineData("float Foo(float x){return @x; if(x); else [branch]}")]
        [InlineData("float Foo(float x){return @x; [branch]}")]
        [InlineData("float Foo(float x){return @x; if(x)[branch][flatten]}")]
        [InlineData("float Foo(float x){return @x; [branch] if(x)[flatten]}")]
        [InlineData("float Foo(float x){return @x; if(x)}")]
        [InlineData("float Foo(float x){return @x; while(x)}")]
        [InlineData("float Foo(float x){return @x; for(;;)}")]
        [InlineData("float Foo(float x){return @x; if(x); else}")]
        [InlineData("float Foo(float x){return @x; if() ;}")]
        [InlineData("float Foo(float x){return @x; while() ;}")]
        [InlineData("float Foo(float x){return @x; switch(x)}")]
        [InlineData("float Foo(float x){return @x; do; while();}")]
        [InlineData("float Foo(float x){return @x; if(()) ;}")]
        [InlineData("float Foo(float x){float Inner(){return @x;} return x;}")]
        [InlineData("float Foo(float x){@x++; float Inner(){return x;} return x;}")]
        [InlineData("float Foo(float x){float Inner(){return x;} return @x;}")]
        [InlineData("float Foo(float x){@x++; float Inner(); return x;}")]
        [InlineData("float Foo(float x){float Inner(); return @x;}")]
        [InlineData("float Foo(float x){return obj.@x;}")]
        [InlineData("float Foo(float x){// @x\nreturn x;}")]
        [InlineData("float Foo(float x){\"@x\";return x;}")]
        [InlineData("float Foo(float x){return @x;")]
        [InlineData("float Foo(float x){#if A\nreturn @x;\n#endif\n}")]
        [InlineData("#if A\nfloat Foo(float x){return @x;}\n#endif")]
        [InlineData("float Foo(float x){\n#define A 1\nreturn @x;}")]
        [InlineData("float Foo(float x){return @later; float later=1;}")]
        [InlineData("float Foo(float x){for(int i=0;i<2;i++){} return @i;}")]
        [InlineData("float x; float Foo(){return @x;}")]
        [InlineData("WRAPPER(frag, VertexOutput IN){return @IN;}")]
        [InlineData("WRAPPER(frag, VertexOutput IN){float local=1;return @local;}")]
        [InlineData("float Foo(float x){return x;} @x;")]
        public void UnownedOrUncertainUsesAreWithheld(string marked)
        {
            int marker = marked.IndexOf('@'); string text = marked.Remove(marker, 1);
            var host = Host(text);
            Assert.Null(OwnedFunctionDefinition.Query(host, host.Source.Text.IndexOf(text, StringComparison.Ordinal) + marker));
        }
        [Theory]
        [InlineData("float Foo(float x){\n#if A\nfloat y=x;\n#else\nfloat y=0;\n#endif\nreturn @y;}", 2)]
        [InlineData("float Foo(float x){\n#if A\nfloat x=0;\n#endif\nreturn @x;}", 2)]
        [InlineData("float Foo(float x){\n#if A\nfloat y=x; return @y;\n#else\nfloat y=0;\n#endif\n}", 1)]
        [InlineData("struct S{float a;}; float Foo(float x){S s=(S)0;\n#if A\nx++;\n#endif\nreturn @x;}", 1)]
        public void PotentialWrittenConditionalLocalsKeepAlternatives(string marked, int count)
        {
            int marker = marked.IndexOf('@'); string text = marked.Remove(marker, 1);
            var host = Host(text);
            int offset = host.Source.Text.IndexOf(text, StringComparison.Ordinal) + marker;
            Assert.Null(OwnedFunctionDefinition.Query(host, offset));
            var result = OwnedFunctionDefinition.QueryPotential(host, offset);
            Assert.NotNull(result);
            Assert.Equal("PotentialWrittenFunctionLocal", result.Outcome);
            Assert.Equal(count, result.Locations.Count);
        }
        [Theory]
        [InlineData("float Foo(float x){return @x; if(x)}")]
        [InlineData("float Foo(float x){return @x; [branch]}")]
        [InlineData("float Foo(float x){return @x; float Inner(){return x;}}")]
        [InlineData("float Foo(float x){\n#if A\n{\n#else\n}\n#endif\nreturn @x;}")]
        [InlineData("float Foo(float x){\n#define X 1\nreturn @x;}")]
        public void PotentialWrittenLocalsRejectUnprovedStructure(string marked)
        {
            int marker = marked.IndexOf('@'); string text = marked.Remove(marker, 1);
            var host = Host(text);
            Assert.Null(OwnedFunctionDefinition.QueryPotential(host, host.Source.Text.IndexOf(text, StringComparison.Ordinal) + marker));
        }
        [Theory]
        [InlineData("float Foo(float x){T<\n#if A\nfloat\n#else\nint\n#endif\n> y; return @x;}")]
        [InlineData("float Foo(float x){T<\n#if A\nfloat\n#else\nint\n#endif\n> ; return @x;}")]
        [InlineData("float Foo(T<\n#if A\nfloat\n#else\nint\n#endif\n> y, float x){return @x;}")]
        [InlineData("T<\n#if A\nfloat\n#else\nint\n#endif\n> Foo(float x){return @x;}")]
        [InlineData("float Foo(float x){for(T<\n#if A\nfloat\n#else\nint\n#endif\n> y; x; x--){} return @x;}")]
        [InlineData("float Foo(float x){T<\n#unknown\nfloat> y; return @x;}")]
        public void PotentialWrittenLocalsRejectRawDirectiveTokensOutsideBlockDirectives(string marked)
        {
            int marker = marked.IndexOf('@'); string text = marked.Remove(marker, 1);
            var host = Host(text);
            Assert.Null(OwnedFunctionDefinition.QueryPotential(host, host.Source.Text.IndexOf(text, StringComparison.Ordinal) + marker));
        }
        [Fact]
        public void PotentialWrittenBlockDirectivesPreserveFogFactorAlternativesWithControls()
        {
            string text = "float Foo(float x){\n#ifdef ASE_FOG\nfloat fogFactor=x; if(x){fogFactor++;}\n#else\nfloat fogFactor=0; while(x){x--;}\n#endif\nreturn fogFactor;}";
            var host = Host(text);
            int offset = host.Source.Text.IndexOf(text, StringComparison.Ordinal) + text.LastIndexOf("fogFactor", StringComparison.Ordinal);
            var result = OwnedFunctionDefinition.QueryPotential(host, offset);
            Assert.NotNull(result);
            Assert.Equal("PotentialWrittenFunctionLocal", result.Outcome);
            Assert.Equal(2, result.Locations.Count);
        }
        [Fact]
        public void PotentialWrittenLocalsAreAtomicAndAllowOnlyMemberBases()
        {
            string text = "struct S{float field;}; float Foo(S value){\n#if A\nvalue.field=0;\n#endif\nreturn value.field;}";
            var host = Host(text); int start = host.Source.Text.IndexOf(text, StringComparison.Ordinal);
            int offset = start + text.LastIndexOf("value.field", StringComparison.Ordinal);
            Assert.NotNull(OwnedFunctionDefinition.QueryPotential(host, offset));
            Assert.Null(OwnedFunctionDefinition.QueryPotential(host, offset + 6));
            Assert.Null(OwnedFunctionDefinition.QueryCore(host, offset, default, 1, true));
            Assert.Throws<OperationCanceledException>(() => OwnedFunctionDefinition.QueryPotential(host, offset, new CancellationToken(true)));
        }
        [Fact]
        public void PhysicalLocalIsIndependentOfWholeEntryBudgetFailure()
        {
            var documents = new DocumentStore(); const string uri = "file:///owned-budget.hlsl";
            string text = "#if P\n#include \"one.hlsl\"\n#endif\n#include \"two.hlsl\"\nfloat Foo(float input){return input;}";
            documents.Open(uri, "hlsl", text, 1);
            var host = new DocumentAnalysis(documents.Get(uri)!);
            var provider = new WorkspaceFileProvider(documents);
            var route = new RoutedHlslEntry(new TextSpan(0, text.Length), new[] { host.Hlsl!.Lex.Source }, uri, provider,
                new IncludeConfiguration(System.IO.Path.GetTempPath()), new DependencySnapshot(provider, 1), host.Source, default);
            host.RoutedEntries.Add(route);
            Assert.Equal(ShaderLab.Preprocessing.GuardedAnalysisStatus.BudgetExceeded, route.Analysis.Status);
            Assert.NotNull(OwnedFunctionDefinition.Query(host, text.LastIndexOf("input", StringComparison.Ordinal)));
            Assert.Equal(ShaderLab.Preprocessing.GuardedAnalysisStatus.BudgetExceeded, route.Analysis.Status);
        }
        [Fact]
        public void MultipleDeclarationSelfProofIsBoundedAndAtomic()
        {
            var host = Host("float Foo(){float first=0,second=1;return first;}");
            int offset = host.Source.Text.IndexOf("second", StringComparison.Ordinal);
            var result = OwnedFunctionDefinition.Query(host, offset);
            Assert.NotNull(result);
            Assert.Null(OwnedFunctionDefinition.QueryCore(host, offset, default, result.Counters.Work - 1));
            Assert.Throws<OperationCanceledException>(() => OwnedFunctionDefinition.Query(host, offset, new CancellationToken(true)));
            Assert.Single(OwnedFunctionDefinition.Query(host, offset)!.Locations);
        }
        [Fact]
        public void CancellationAndWorkExhaustionNeverReturnPrefix()
        {
            var host = Host("float Foo(float input){return input;}");
            int offset = host.Source.Text.LastIndexOf("input", StringComparison.Ordinal);
            Assert.Null(OwnedFunctionDefinition.QueryCore(host, offset, default, 1));
            Assert.Throws<OperationCanceledException>(() => OwnedFunctionDefinition.Query(host, offset, new CancellationToken(true)));
            Assert.NotNull(OwnedFunctionDefinition.Query(host, offset));
        }
    }
}
