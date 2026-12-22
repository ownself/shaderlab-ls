using System;
using System.Linq;
using ShaderLab.Preprocessing;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Text;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class ShaderMetadataPragmaTests
    {
        [Theory]
        [InlineData("target 3.0")]
        [InlineData("vertex vert")]
        [InlineData("fragment frag")]
        [InlineData("prefer_hlslcc gles")]
        [InlineData("exclude_renderers d3d11_9x")]
        [InlineData("only_renderers vulkan")]
        [InlineData("shader_feature_local_fragment _ FEATURE")]
        [InlineData("multi_compile _ FEATURE")]
        [InlineData("multi_compile_fog")]
        [InlineData("multi_compile_instancing")]
        [InlineData("multi_compile_shadowcaster")]
        [InlineData("multi_compile_fwdbase")]
        [InlineData("multi_compile_particles")]
        [InlineData("kernel CSMain")]
        [InlineData("surface surf Standard")]
        [InlineData("raytracing")]
        [InlineData("skip_variants FOG_EXP")]
        [InlineData("editor_sync_compilation")]
        [InlineData("enable_cbuffer")]
        [InlineData("use_dxc")]
        [InlineData("warning(disable: 3571)")]
        [InlineData("dynamic_branch_local _ FEATURE")]
        [InlineData("enable_d3d11_debug_symbols")]
        public void MetadataDoesNotSelectVariantOrDefineKeywords(string pragma)
        {
            var source = HlslSource.FromDocument(new TextSnapshot("#pragma " + pragma + "\n#if FEATURE\nfloat yes;\n#else\nfloat no;\n#endif", 1));
            var result = GuardedPreprocessor.Process(source, "file:///metadata.hlsl");
            Assert.Equal(GuardedAnalysisStatus.Accepted, result.Status);
            Assert.Contains(result.Output.Fragments, f => f.Tokens.Any(t => t.Text == "yes"));
            Assert.Contains(result.Output.Fragments, f => f.Tokens.Any(t => t.Text == "no"));
            Assert.Empty(result.Macros.Get("FEATURE"));
        }
        [Theory]
        [InlineData("instancing_options procedural:Setup")]
        [InlineData("require integers")]
        [InlineData("unknown_feature X")]
        public void UnmodeledSemanticPragmasStayUnsupported(string pragma)
        {
            var result = GuardedPreprocessor.Process(HlslSource.FromDocument(new TextSnapshot("#pragma " + pragma, 1)), "file:///metadata.hlsl");
            Assert.Equal(GuardedAnalysisStatus.Unsupported, result.Status);
        }
    }
}
