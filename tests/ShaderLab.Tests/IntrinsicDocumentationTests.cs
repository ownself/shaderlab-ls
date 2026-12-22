using System;
using System.Linq;
using System.Threading;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.LanguageServer.Features;
using ShaderLab.Workspaces;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class IntrinsicDocumentationTests
    {
        private static DocumentAnalysis Parse(string text)
        {
            var documents = new DocumentStore();
            documents.Open("file:///intrinsic.hlsl", "hlsl", text, 1);
            return new DocumentAnalysis(documents.Get("file:///intrinsic.hlsl")!);
        }
        [Fact]
        public void NormalizeIsDocumentationWithExactWrittenRangeNotBinding()
        {
            var analysis = Parse("float3 use(float3 x){return normalize(x);}");
            var hover = IntrinsicDocumentation.Hover(analysis, analysis.Source.Text.IndexOf("normalize", StringComparison.Ordinal), CancellationToken.None);
            Assert.NotNull(hover);
            Assert.Equal("markdown", hover.Contents.Kind);
            Assert.Contains("Possible HLSL intrinsic", hover.Contents.Value);
            Assert.Contains("not a binding", hover.Contents.Value); Assert.Contains("learn.microsoft.com", hover.Contents.Value);
            Assert.Equal(28, hover.Range!.Start.Character); Assert.Equal(37, hover.Range.End.Character);
        }

        [Theory]
        [InlineData("float use(float x){return saturate(x);}", "saturate", "Clamps")]
        [InlineData("float use(float3 a, float3 b){return dot(a, b);}", "dot", "dot product")]
        [InlineData("float3 use(float3 a, float3 b, float t){return lerp(a, b, t);}", "lerp", "interpolation")]
        [InlineData("float4 use(float4x4 m, float4 v){return mul(m, v);}", "mul", "matrix")]
        [InlineData("void use(RWByteAddressBuffer b){uint o; InterlockedAdd(o, 1);}", "InterlockedAdd", "atomic")]
        [InlineData("void use(){GroupMemoryBarrierWithGroupSync();}", "GroupMemoryBarrierWithGroupSync", "Blocks execution")]
        public void CommonHlslIntrinsicsProvideMarkdownDocumentation(string text, string name, string expectedWord)
        {
            var analysis = Parse(text);
            int offset = text.IndexOf(name, StringComparison.Ordinal);
            var hover = IntrinsicDocumentation.Hover(analysis, offset, CancellationToken.None);
            Assert.NotNull(hover);
            Assert.Equal("markdown", hover!.Contents.Kind);
            Assert.Contains("```hlsl", hover.Contents.Value);
            Assert.Contains(expectedWord, hover.Contents.Value, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("not a binding", hover.Contents.Value);
            Assert.Contains("learn.microsoft.com", hover.Contents.Value);
            Assert.Equal(offset, hover.Range!.Start.Character);
            Assert.Equal(offset + name.Length, hover.Range.End.Character);
        }

        [Theory]
        [InlineData("#define saturate(x) (x)\nfloat use(float x){return saturate(x);}", "saturate")]
        [InlineData("float lerp(float a, float b, float t); float use(float a){return lerp(a, a, a);}", "lerp")]
        public void LocalShadowingSuppressesExpandedIntrinsics(string text, string name)
        {
            var analysis = Parse(text);
            Assert.Null(IntrinsicDocumentation.Hover(analysis, text.LastIndexOf(name, StringComparison.Ordinal), CancellationToken.None));
        }
        [Theory]
        [InlineData("float3 normalize(float3 x); float3 use(float3 x){return normalize(x);}")]
        [InlineData("#define normalize(x) x\nfloat3 use(float3 x){return normalize(x);}")]
        [InlineData("float3 use(float3 x){return obj.normalize(x);}")]
        [InlineData("float3 use(float3 x){return obj.\n#if A\nnormalize(x);\n#endif\n}")]
        [InlineData("// normalize(x)")]
        [InlineData("\"normalize(x)\"")]
        [InlineData("float3 normalize(float3 x);")]
        public void KnownShadowsAndNonCallsSuppressDocumentation(string text)
        {
            var analysis = Parse(text);
            Assert.Null(IntrinsicDocumentation.Hover(analysis, text.LastIndexOf("normalize", StringComparison.Ordinal), CancellationToken.None));
        }
        [Fact]
        public void CancellationHasNoDocumentationPrefix()
        {
            var analysis = Parse("float3 use(float3 x){return normalize(x);}");
            using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
            Assert.Throws<OperationCanceledException>(() => IntrinsicDocumentation.Hover(analysis, 28, cancellation.Token));
        }
    }
}
