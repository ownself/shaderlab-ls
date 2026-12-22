using System;
using System.Linq;
using System.Threading;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.LanguageServer.Features;
using ShaderLab.Semantics;
using ShaderLab.Text;
using ShaderLab.Workspaces;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class LocalRenameProviderTests
    {
        internal static string Shader(string body) => "Shader \"😀\" {SubShader {Pass {HLSLPROGRAM\n" + body + "\nENDHLSL\n}}}";
        internal static DocumentAnalysis Analyze(string text, string language = "shaderlab") { var store = new DocumentStore(); store.Open("file:///rename.shader", language, text, 17); return new(store.Get("file:///rename.shader")!); }

        [Theory]
        [InlineData("float f(float value){float local=value; {float other=local;} return value;}", "value", 3)]
        [InlineData("float f(float value){float local=value; local=local+1; return local;}", "local", 4)]
        public void CertifiesOriginalTokensAndReanalysisPreservesEveryBinding(string body, string target, int count)
        {
            string text = Shader(body); var analysis = Analyze(text);
            var proof = LocalRenameProvider.Prepare(analysis, text.IndexOf(target, StringComparison.Ordinal), default);
            Assert.NotNull(proof); Assert.Equal(count, proof.Spans.Count);
            Assert.True(LocalRenameProvider.CanRename(proof, "renamed", default));
            Assert.All(proof.Spans, span => Assert.Equal(target, text.Substring(span.Start, span.Length)));
            string updated = text;
            foreach (var span in proof.Spans.Reverse()) { updated = updated.Remove(span.Start, span.Length).Insert(span.Start, "renamed"); }
            var after = Analyze(updated); var entry = after.EmbeddedHlsl.Single().Semantics!;
            var newTarget = entry.Symbols.Single(s => s.Name == "renamed");
            Assert.Equal(proof.Target.Kind, newTarget.Kind);
            Assert.Equal(count - 1, entry.Bindings.Count(b => b.Candidates.Count == 1 && ReferenceEquals(b.Candidates[0], newTarget)));
            var oldBindings = proof.Entry.Bindings.Select(b => (b.Name == target ? "renamed" : b.Name, b.Candidates.Single().Kind)).ToArray();
            var newBindings = entry.Bindings.Select(b => (b.Name, b.Candidates.Single().Kind)).ToArray();
            Assert.Equal(oldBindings, newBindings);
        }

        [Theory]
        [InlineData("float f(float value){float taken=1; {float other=value;} return taken;}")]
        [InlineData("float taken; float f(float value){return taken+value;}")]
        [InlineData("float f(float value){ {float taken=1; value=taken;} return value;}")]
        public void RejectsBothTargetUseCaptureAndExistingNameCapture(string body)
        {
            string text = Shader(body); var proof = LocalRenameProvider.Prepare(Analyze(text), text.IndexOf("value", StringComparison.Ordinal), default);
            Assert.NotNull(proof); Assert.False(LocalRenameProvider.CanRename(proof, "taken", default));
        }

        [Theory]
        [InlineData("float f(float value){float a[value]; return value;}")]
        [InlineData("float f(float value){[unroll(value)] for(int i=0;i<2;i++){} return value;}")]
        [InlineData("float f(float value : TEXCOORD0){return value;}")]
        [InlineData("#define value other\nfloat f(float value){return value;}")]
        [InlineData("#if UNKNOWN\nfloat f(float value){return value;}\n#endif")]
        [InlineData("float f(float value){return unknown(value);}")]
        [InlineData("float f(float value){return value.x;}")]
        [InlineData("float f(float value){return value;")]
        [InlineData("float value; float f(){return value;}")]
        [InlineData("float f(float value);")]
        public void UnsafeSyntaxOrNonlocalIsNotPrepared(string body)
        {
            string text = Shader(body); Assert.Null(LocalRenameProvider.Prepare(Analyze(text), text.IndexOf("value", StringComparison.Ordinal), default));
        }

        [Fact]
        public void ClosedFunctionLocalsWorkAcrossSharedCgAndStandaloneWhileDirectivesStayRejected()
        {
            const string body = "float f(float value){return value;}";
            string shared = Shader(body).Replace("Pass {", "HLSLINCLUDE\nfloat shared;\nENDHLSL\nPass {");
            var sharedProof = LocalRenameProvider.Prepare(Analyze(shared), shared.IndexOf("value", StringComparison.Ordinal), default);
            Assert.NotNull(sharedProof);
            Assert.True(LocalRenameProvider.CanRename(sharedProof!, "renamed", default));
            string cg = Shader(body).Replace("HLSLPROGRAM", "CGPROGRAM").Replace("ENDHLSL", "ENDCG");
            var cgProof = LocalRenameProvider.Prepare(Analyze(cg), cg.IndexOf("value", StringComparison.Ordinal), default);
            Assert.NotNull(cgProof);
            Assert.True(LocalRenameProvider.CanRename(cgProof!, "renamed", default));
            var standaloneProof = LocalRenameProvider.Prepare(Analyze(body, "hlsl"), body.IndexOf("value", StringComparison.Ordinal), default);
            Assert.NotNull(standaloneProof);
            Assert.True(LocalRenameProvider.CanRename(standaloneProof!, "renamed", default));
            // Standalone HLSL with macro/conditional interference or global target still fails closed.
            const string withDefine = "#define value other\nfloat f(float value){return value;}";
            Assert.Null(LocalRenameProvider.Prepare(Analyze(withDefine, "hlsl"), withDefine.LastIndexOf("value", StringComparison.Ordinal), default));
            const string withIf = "#if FLAG\nfloat f(float value){return value;}\n#endif";
            Assert.Null(LocalRenameProvider.Prepare(Analyze(withIf, "hlsl"), withIf.LastIndexOf("value", StringComparison.Ordinal), default));
            const string globalTarget = "float value; float f(){return value;}";
            Assert.Null(LocalRenameProvider.Prepare(Analyze(globalTarget, "hlsl"), globalTarget.IndexOf("value", StringComparison.Ordinal), default));
        }

        [Fact]
        public void LexicalHidingKeepsDistinctSourceIdentity()
        {
            string text = Shader("float f(float value){ {float value=1; value=value+1;} return value;}");
            var proof = LocalRenameProvider.Prepare(Analyze(text), text.IndexOf("value", StringComparison.Ordinal), default);
            Assert.NotNull(proof); Assert.Equal(2, proof.Spans.Count);
            Assert.Equal(text.LastIndexOf("value", StringComparison.Ordinal), proof.Spans[1].Start);
        }

        [Theory]
        [InlineData("x")]
        [InlineData("muchLongerReplacementName")]
        public void HypotheticalRebindPreservesCanonicalDeclarationAndUseSpans(string name)
        {
            string text = Shader("float global; float f(float value){float local=value; {float value=global; local=value;} return local+value;} float g(float other){return other+global;}");
            var proof = LocalRenameProvider.Prepare(Analyze(text), text.IndexOf("value", StringComparison.Ordinal), default);
            Assert.NotNull(proof);
            Assert.True(LocalRenameProvider.CanRename(proof, name, default));
            int delta = name.Length - "value".Length;
            int Map(int offset) => offset + proof.Spans.Count(s => s.Start < offset) * delta;
            string updated = text;
            foreach (var span in proof.Spans.Reverse()) { updated = updated.Remove(span.Start, span.Length).Insert(span.Start, name); }
            var after = Analyze(updated).EmbeddedHlsl.Single().Semantics!;
            foreach (var old in proof.Entry.Symbols)
            {
                var next = after.Symbols.Single(s => s.Declaration.Start == Map(old.Declaration.Start));
                Assert.Equal(old.Kind, next.Kind);
                Assert.Equal(ReferenceEquals(old, proof.Target) ? name : old.Name, next.Name);
            }
            foreach (var old in proof.Entry.Bindings)
            {
                var next = after.Bindings.Single(b => b.Span.Start == Map(old.Span.Start));
                Assert.Equal(old.Candidates.Select(s => Map(s.Declaration.Start)), next.Candidates.Select(s => s.Declaration.Start));
            }
        }

        [Fact]
        public void HypotheticalHostReparseRejectsEmbeddedTerminatorName()
        {
            string text = Shader("float f(float value){return value;}");
            var proof = LocalRenameProvider.Prepare(Analyze(text), text.IndexOf("value", StringComparison.Ordinal), default);
            Assert.NotNull(proof);
            Assert.False(LocalRenameProvider.CanRename(proof, "ENDHLSL", default));
        }

        [Fact]
        public void ExpandedProposalCannotExceedAnalysisBudget()
        {
            string text = Shader("float f(float value){return value;}");
            var proof = LocalRenameProvider.Prepare(Analyze(text), text.IndexOf("value", StringComparison.Ordinal), default);
            Assert.NotNull(proof);
            Assert.False(LocalRenameProvider.CanRename(proof, new string('z', ShaderLab.Syntax.Hlsl.HlslLexer.MaximumSourceLength), default));
        }

        [Fact]
        public void TokenBudgetRejectsWholeProof()
        {
            string text = Shader("float f(float value){" + string.Concat(Enumerable.Repeat("value=value+1;", LocalRenameProvider.MaximumTokens / 6)) + "return value;}");
            Assert.Null(LocalRenameProvider.Prepare(Analyze(text), text.IndexOf("value", StringComparison.Ordinal), default));
        }

        [Theory]
        [InlineData("return")][InlineData("float4")][InlineData("Texture2D")][InlineData("min16float")]
        [InlineData("technique")][InlineData("1name")][InlineData("a b")][InlineData("a😀")][InlineData("__private")][InlineData("")]
        public void InvalidNames(string name) => Assert.False(LocalRenameProvider.ValidName(name));

        // Independently enumerated from the documented Microsoft keyword/state-object
        // tables and DXC built-in object names; shared with the real protocol regression.
        public static System.Collections.Generic.IEnumerable<object[]> ReservedObjectNames()
        {
            const string names = "BlendState DepthStencilState RasterizerState DepthStencilView RenderTargetView " +
                "ComputeShader DomainShader GeometryShader HullShader Hullshader PixelShader VertexShader " +
                "StateBlock Rasterizer DepthStencil Blend ConstantBuffer TextureBuffer " +
                "Buffer ByteAddressBuffer StructuredBuffer AppendStructuredBuffer ConsumeStructuredBuffer " +
                "SamplerState SamplerComparisonState sampler1D sampler2D sampler3D samplerCUBE " +
                "Texture1D Texture1DArray Texture2D Texture2DArray Texture2DMS Texture2DMSArray Texture3D TextureCube TextureCubeArray " +
                "RWTexture2DMS RWBuffer RWByteAddressBuffer RWStructuredBuffer RasterizerOrderedTexture2D " +
                "InputPatch OutputPatch PointStream LineStream TriangleStream FeedbackTexture2D FeedbackTexture2DArray " +
                "RayDesc RaytracingAccelerationStructure BuiltInTriangleIntersectionAttributes BuiltInTrianglePositions " +
                "StateObjectConfig GlobalRootSignature LocalRootSignature SubobjectToExportsAssociation SubobjectToExportsAssocation " +
                "RaytracingShaderConfig RaytracingPipelineConfig RaytracingPipelineConfig1 TriangleHitGroup ProceduralPrimitiveHitGroup " +
                "RayQuery HEAP_Resource HEAP_Sampler EmptyNodeInput DispatchNodeInputRecord RWDispatchNodeInputRecord " +
                "GroupNodeInputRecords RWGroupNodeInputRecords ThreadNodeInputRecord RWThreadNodeInputRecord " +
                "NodeOutput EmptyNodeOutput NodeOutputArray EmptyNodeOutputArray ThreadNodeOutputRecords GroupNodeOutputRecords HitObject " +
                "SubpassInput SubpassInputMS SpirvType SpirvOpaqueType integral_constant Literal ext_type ext_result_id BufferPointer " +
                "SampledTexture1D SampledTexture1DArray SampledTexture2D SampledTexture2DArray SampledTexture2DMS SampledTexture2DMSArray " +
                "SampledTextureCUBE SampledTextureCUBEArray SampledTexture3D " +
                "sbyte byte ushort ulong null wave_t center reordercoherent indices vertices primitives payload Technique static_assert " +
                "int8_t4_packed uint8_t4_packed float16_t int32_t uint64_t byte4 ushort2x2 dword4 min16uint4 " +
                "TEXTURE pIxElShAdEr VERTEXSHADER";
            return names.Split(' ').Select(name => new object[] { name });
        }

        [Theory]
        [MemberData(nameof(ReservedObjectNames))]
        public void ReservedObjectAndStateTypeNamesAreRejectedBeforeStructuralRebind(string name)
        {
            Assert.False(LocalRenameProvider.ValidName(name));
            string text = Shader("float f(float value){return value;}");
            var proof = LocalRenameProvider.Prepare(Analyze(text), text.IndexOf("value", StringComparison.Ordinal), default);
            Assert.NotNull(proof);
            Assert.False(LocalRenameProvider.CanRename(proof, name, default));
        }

        [Fact]
        public void CancellationNeverReturnsPrefix()
        {
            string text = Shader("float f(float value){return value;}"); using var cancel = new CancellationTokenSource(); cancel.Cancel();
            Assert.Throws<OperationCanceledException>(() => LocalRenameProvider.Prepare(Analyze(text), text.IndexOf("value", StringComparison.Ordinal), cancel.Token));
        }
    }
}
