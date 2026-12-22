using System;
using System.Linq;
using System.Threading;
using ShaderLab.Preprocessing;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Text;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class GuardedStructuralWorkTests
    {
        private static GuardedStructure Build(string text, bool closed = true) => GuardedStructure.Build(GuardedPreprocessor.Process(HlslSource.FromDocument(new TextSnapshot(text, 1)), "file:///synthetic.hlsl", undefinedMacrosAreZero: closed));
        [Fact]
        public void DeterministicBodyAvoidsQuadraticCopiesAndKeepsPublishedDeclarations()
        {
            string prefix = string.Concat(Enumerable.Range(0, 200).Select(i => "float a" + i + "[2]={1,2};\n"));
            string text = prefix + "float large(){float x=0;" + string.Concat(Enumerable.Repeat("x=1;", 1000)) + "return x;}\nfloat later(){return 1;}";
            var result = Build(text);
            Assert.Equal(GuardedAnalysisStatus.Accepted, result.Status);
            Assert.Equal(202, result.Declarations.Count);
            Assert.Equal(0, result.StateCopies);
            Assert.Equal(7833, result.WorkCount);
            Assert.Equal(2017235L, result.AvoidedCopyWork);
            Assert.Equal("a0", result.Declarations[0].Tokens[1].Text);
            Assert.Equal("a199", result.Declarations[199].Tokens[1].Text);
            Assert.Equal("large", result.Declarations[200].Tokens[1].Text);
            Assert.Equal("later", result.Declarations[201].Tokens[1].Text);
            Assert.Equal(text.IndexOf("later", StringComparison.Ordinal), result.Declarations[201].Tokens[1].Span.Start);
            Assert.All(result.Declarations.Take(200), d => Assert.Equal(";", d.Tokens.Last().Text));
        }
        [Fact]
        public void ConditionalSuccessorsOwnIndependentPendingLists()
        {
            var result = Build("float a[2]={\n#ifdef PICK\n7,\n#else\n8,\n#endif\n3};\nfloat later;", false);
            Assert.Equal(GuardedAnalysisStatus.Accepted, result.Status);
            Assert.True(result.StateCopies > 0);
            var variants = result.Declarations.Where(d => d.Tokens.Any(t => t.Text == "a")).ToArray();
            Assert.Equal(2, variants.Length);
            Assert.NotSame(variants[0].Tokens, variants[1].Tokens);
            Assert.Contains(variants, d => d.Tokens.Any(t => t.Text == "7") && !d.Tokens.Any(t => t.Text == "8"));
            Assert.Contains(variants, d => d.Tokens.Any(t => t.Text == "8") && !d.Tokens.Any(t => t.Text == "7"));
            Assert.All(variants, d => Assert.DoesNotContain(d.Tokens, t => t.Text == "later"));
        }
        [Fact]
        public void PendingCapIsDistinctFromTotalWorkAndCancellationPropagates()
        {
            var result = Build("float large(){" + string.Concat(Enumerable.Repeat("x=1;", 4100)) + "}");
            Assert.Equal(GuardedAnalysisStatus.BudgetExceeded, result.Status);
            Assert.Contains(result.Limitations, l => l.Contains("pending token cap exceeded", StringComparison.Ordinal));
            Assert.Equal(16384, result.PeakPendingTokens);
            Assert.Empty(result.Declarations);
            using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
            var input = GuardedPreprocessor.Process(HlslSource.FromDocument(new TextSnapshot("float a;", 1)), "file:///synthetic.hlsl");
            Assert.Throws<OperationCanceledException>(() => GuardedStructure.Build(input, cancellation.Token));
        }
        [Fact]
        public void ConditionalCopyWorkStillEnforcesTotalBudget()
        {
            string body = "float large(){\n#ifdef PICK\nfloat a;\n#else\nfloat b;\n#endif\n" + string.Concat(Enumerable.Repeat("x=1;", 1000)) + "}";
            var result = Build(body, false);
            Assert.Equal(GuardedAnalysisStatus.BudgetExceeded, result.Status);
            Assert.Contains(result.Limitations, l => l.Contains("total work budget exceeded", StringComparison.Ordinal));
            Assert.True(result.PeakPendingTokens < 16384);
            Assert.Empty(result.Declarations);
        }
    }
}
