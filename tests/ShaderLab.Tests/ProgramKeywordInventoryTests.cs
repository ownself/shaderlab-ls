using System;
using System.Threading;
using ShaderLab.Preprocessing;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Text;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class ProgramKeywordInventoryTests
    {
        private static HlslSource Source(string text) => HlslSource.FromDocument(new TextSnapshot(text, 1));
        [Theory]
        [InlineData("\n")]
        [InlineData("\r\n")]
        public void SplicedCommentedKeywordRetainsPhysicalSpan(string newline)
        {
            string text = "// prefix" + newline + "#pragma multi_compile /* comment */ FEAT\\" + newline + "URE OTHER" + newline;
            var result = ProgramKeywordInventory.Read(new[] { Source(text) }, DefineContinuationPolicy.Strict, default);
            Assert.Equal(ProgramKeywordInventoryStatus.CertifiedUnconditional, result.Status);
            var directive = Assert.Single(result.Directives);
            Assert.Equal(new[] { "multi_compile", "FEATURE", "OTHER" }, directive.Words);
            Assert.Equal(text.IndexOf('#'), directive.Span.Start);
            Assert.Contains("FEAT\\", text.Substring(directive.Span.Start, directive.Span.Length));
        }
        [Theory]
        [InlineData("#i\\\nf FEATURE\n#pragma multi_compile A B\n#endif\n")]
        [InlineData("#if 1\n#if 0\n#pragma multi_compile A B\n#endif\n#endif\n")]
        [InlineData("#endif\n#pragma multi_compile A B\n")]
        [InlineData("#if 1\n#pragma multi_compile A B\n")]
        public void ConditionalMalformedOrHiddenGroupsCannotBeCertified(string text)
        {
            Assert.NotEqual(ProgramKeywordInventoryStatus.CertifiedUnconditional,
                ProgramKeywordInventory.Read(new[] { Source(text) }, DefineContinuationPolicy.Strict, default).Status);
        }
        [Fact]
        public void CrossSegmentConditionalAndCancellationCannotCertify()
        {
            Assert.NotEqual(ProgramKeywordInventoryStatus.CertifiedUnconditional,
                ProgramKeywordInventory.Read(new[] { Source("#if 1\n"), Source("#pragma multi_compile A B\n#endif\n") }, DefineContinuationPolicy.Strict, default).Status);
            using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
            Assert.Throws<OperationCanceledException>(() => ProgramKeywordInventory.Read(new[] { Source("") }, DefineContinuationPolicy.Strict, cancellation.Token));
        }
    }
}
