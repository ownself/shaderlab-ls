using System;
using System.Linq;
using System.Threading;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.Semantics;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Text;
using ShaderLab.Workspaces;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class HlslBinderTests
    {
        private static HlslSemanticResult Bind(string source)
        { return HlslBinder.Bind(HlslParser.Parse(new TextSnapshot(source, 1))); }

        [Fact]
        public void LexicalScopesRespectParametersOrderAndShadowing()
        {
            string source = "float x; float f(float p) { x; p; { float x; x; } x; later; float later; later; } float g(float p) { p; }";
            HlslSemanticResult result = Bind(source);
            HlslBinding[] xs = result.Bindings.Where(b => b.Name == "x").ToArray();
            Assert.Equal(3, xs.Length);
            Assert.Equal(xs[0].Candidates.Single().Id, xs[2].Candidates.Single().Id);
            Assert.NotEqual(xs[0].Candidates.Single().Id, xs[1].Candidates.Single().Id);
            HlslBinding[] ps = result.Bindings.Where(b => b.Name == "p").ToArray();
            Assert.NotEqual(ps[0].Candidates.Single().Id, ps[1].Candidates.Single().Id);
            HlslBinding[] later = result.Bindings.Where(b => b.Name == "later").ToArray();
            Assert.Empty(later[0].Candidates);
            Assert.Single(later[1].Candidates);
            Assert.Equal(result.Symbols.Count, result.Symbols.Select(s => s.Id).Distinct().Count());
        }

        [Fact]
        public void FieldsResolveOnlyFromKnownOwnerAndArrayElements()
        {
            HlslSemanticResult result = Bind("struct Inner { float value; }; struct Input { Inner nested; float2 uv; }; float f(Input input, Input items[2], Missing other) { input.uv; input.nested.value; items[0].uv; other.uv; input.absent; }");
            HlslBinding[] uv = result.Bindings.Where(b => b.Name == "uv").ToArray();
            Assert.Equal(3, uv.Length);
            Assert.Single(uv[0].Candidates);
            Assert.Single(uv[1].Candidates);
            Assert.Empty(uv[2].Candidates);
            Assert.Single(result.Bindings.Single(b => b.Name == "value").Candidates);
            Assert.Empty(result.Bindings.Single(b => b.Name == "absent").Candidates);
        }

        [Fact]
        public void FunctionOverloadsAndBranchAlternativesRetainCandidates()
        {
            HlslSemanticResult result = Bind("float f(float a); float f(int a);\n#if A\nfloat v;\n#else\nint v;\n#endif\nfloat g() { f(1); v; }\n#if B\nfloat h() { v; }\n#endif");
            Assert.Equal(2, result.Bindings.Single(b => b.Name == "f").Candidates.Count);
            Assert.All(result.Bindings.Where(b => b.Name == "v"), b => Assert.Equal(2, b.Candidates.Count));
        }

        [Fact]
        public void SiblingBranchesDoNotLeakAndUncertainShadowKeepsOuterCandidate()
        {
            HlslSemanticResult result = Bind("float v; float f() {\n#if A\nfloat v; v;\n#else\nv;\n#endif\nv; }");
            HlslBinding[] references = result.Bindings.Where(b => b.Name == "v").ToArray();
            Assert.Single(references[0].Candidates);
            Assert.Single(references[1].Candidates);
            Assert.NotEqual(references[0].Candidates[0].Id, references[1].Candidates[0].Id);
            Assert.Equal(2, references[2].Candidates.Count);
        }

        [Fact]
        public void ForInitializerHasLoopScopeAndCbufferMembersAreEntryVisible()
        {
            HlslSemanticResult result = Bind("cbuffer Settings { float tint; }; float f() { for(int i=0;i<2;i++) { tint; i; } i; }");
            Assert.Single(result.Bindings.Single(b => b.Name == "tint").Candidates);
            Assert.Empty(result.Bindings.Last(b => b.Name == "i").Candidates);
            Assert.All(result.Bindings.Where(b => b.Name == "i").SkipLast(1), b => Assert.Single(b.Candidates));
        }

        [Fact]
        public void ClassifiesTypesWithoutInventingUnknownFields()
        {
            HlslSemanticResult result = Bind("float scalar; float3 vector; half4x4 matrix; Texture2D<float4> tex; float values[2]; Missing unknown; float f() { unknown.nope; }");
            Assert.Equal(HlslTypeKind.Scalar, result.Symbols.Single(s => s.Name == "scalar").Type.Kind);
            Assert.Equal(HlslTypeKind.Vector, result.Symbols.Single(s => s.Name == "vector").Type.Kind);
            Assert.Equal(HlslTypeKind.Matrix, result.Symbols.Single(s => s.Name == "matrix").Type.Kind);
            Assert.Equal(HlslTypeKind.Resource, result.Symbols.Single(s => s.Name == "tex").Type.Kind);
            Assert.Equal(HlslTypeKind.Array, result.Symbols.Single(s => s.Name == "values").Type.Kind);
            Assert.Equal(HlslTypeKind.Unknown, result.Symbols.Single(s => s.Name == "unknown").Type.Kind);
            Assert.Empty(result.Bindings.Single(b => b.Name == "nope").Candidates);
        }

        [Fact]
        public void MemberTypeIdentitySurvivesLocalTypeNameShadowing()
        {
            HlslSemanticResult result = Bind("struct S { float outer; }; S value; float f() { struct S { float inner; }; value.outer; value.inner; }");
            Assert.Single(result.Bindings.Single(b => b.Name == "outer").Candidates);
            Assert.Empty(result.Bindings.Single(b => b.Name == "inner").Candidates);
            Assert.Equal(HlslTypeKind.Structure, result.Symbols.Single(s => s.Name == "value").Type.Kind);
        }

        [Fact]
        public void TypeReferencesBindParametersReturnsAndResourceArguments()
        {
            HlslSemanticResult result = Bind("struct S { float x; }; StructuredBuffer<S> data; S f(S input) { return input; }");
            HlslBinding[] types = result.Bindings.Where(b => b.Name == "S").ToArray();
            Assert.Equal(3, types.Length);
            Assert.All(types, b => Assert.Equal(HlslSymbolKind.Structure, b.Candidates.Single().Kind));
            Assert.Single(types.Select(b => b.Candidates[0].Id).Distinct());
        }

        [Fact]
        public void UserTypeNamesAreNotMisclassifiedAsResources()
        {
            HlslSemanticResult result = Bind("struct TextureCustom { float x; }; struct MyBuffer { float y; }; TextureCustom a; MyBuffer b; float f() { a.x; b.y; }");
            Assert.All(result.Symbols.Where(s => s.Name == "a" || s.Name == "b"), s => Assert.Equal(HlslTypeKind.Structure, s.Type.Kind));
            Assert.Single(result.Bindings.Single(b => b.Name == "x").Candidates);
            Assert.Single(result.Bindings.Single(b => b.Name == "y").Candidates);
        }

        [Fact]
        public void TypeReferencesPreserveConditionalAlternativesAndUnknowns()
        {
            HlslSemanticResult result = Bind("#if A\nstruct S { float a; };\n#else\nstruct S { float b; };\n#endif\nS value; Missing unknown;");
            Assert.Equal(2, result.Bindings.Single(b => b.Name == "S").Candidates.Count);
            Assert.Empty(result.Bindings.Single(b => b.Name == "Missing").Candidates);
        }

        [Fact]
        public void DocumentEntriesDoNotShareProgramOrIncludeDeclarations()
        {
            DocumentStore store = new DocumentStore();
            store.Open("file:///test.shader", "shaderlab", "Shader \"T\" { HLSLINCLUDE\nfloat shared;\nENDHLSL SubShader { Pass { HLSLPROGRAM\nfloat local; float f() { local; shared; }\nENDHLSL } Pass { HLSLPROGRAM\nfloat f() { local; shared; }\nENDHLSL } } }", 1);
            DocumentAnalysis analysis = new DocumentAnalysis(store.Get("file:///test.shader")!);
            HlslSemanticResult first = analysis.EmbeddedHlsl[1].Semantics!;
            HlslSemanticResult second = analysis.EmbeddedHlsl[2].Semantics!;
            Assert.Single(first.Bindings.Single(b => b.Name == "local").Candidates);
            Assert.Empty(first.Bindings.Single(b => b.Name == "shared").Candidates);
            Assert.All(second.Bindings, b => Assert.Empty(b.Candidates));
        }

        [Fact]
        public void MalformedAndLongExpressionsRemainBoundedAndCancellable()
        {
            string source = "struct V { float x; }; float f(V a) { return a.x + unknown; }";
            for (int i = 0; i <= source.Length; i++) { Bind(source.Substring(0, i)); }
            Bind("float f(float a) { return " + string.Join("+", Enumerable.Repeat("a", 5000)) + "; }");
            using CancellationTokenSource cancelled = new CancellationTokenSource(); cancelled.Cancel();
            Assert.Throws<OperationCanceledException>(() => HlslBinder.Bind(HlslParser.Parse(new TextSnapshot(source, 1)), cancelled.Token));
        }
    }
}
