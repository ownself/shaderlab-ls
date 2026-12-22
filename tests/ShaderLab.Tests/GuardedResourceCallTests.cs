using System;
using System.Linq;
using System.Threading;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.LanguageServer.Features;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed partial class GuardedConditionalCallTests
    {
        [Theory]
        [InlineData("Texture2D<float4> x; SamplerState y; float use(){return make(x,y).field;}")]
        [InlineData("Texture2D<float4> first,x; SamplerState y; float use(){return make(x,y).field;}")]
        [InlineData("float use(){Texture2D<float4> first,x; SamplerState y; return make(x,y).field;}")]
        [InlineData("float use(Texture2D<float4> x, SamplerState y){return make(x,y).field;}")]
        [InlineData("float use(in Texture2D<float4> x, in SamplerState y){return make(x,y).field;}")]
        public void ResourceOwnedSourcesPublishOriginalShaderField(string body)
        {
            var f = Capture("struct S {float field;};\nS make(in Texture2D<float4> a, SamplerState b);\n" + body);
            Assert.Equal(GuardedQueryStatus.Resolved, Query(f).Status);
            var location = Assert.Single(HlslFeatureProvider.Definitions(f.Analysis, f.Offset));
            Assert.Equal(f.Analysis.Document.Uri, location.Uri);
            Assert.Equal((3, 16, 3, 21), (location.Range.Start.Line, location.Range.Start.Character, location.Range.End.Line, location.Range.End.Character));
            Assert.Contains("Field float field", HlslFeatureProvider.Hover(f.Analysis, f.Offset)!.Contents.Value);
            Assert.False(f.Route.CompatibilityAttempted);
        }
        [Theory]
        [InlineData("Texture2D<float4>", "Texture2D<float4>", false)]
        [InlineData("SamplerState", "SamplerState", false)]
        [InlineData("Texture2D<float4>", "SamplerState", false)]
        [InlineData("SamplerState", "Texture2D<float4>", false)]
        [InlineData("Texture2D<float4>", "Texture2D", true)]
        [InlineData("Texture2D<float4>", "Texture2D<float>", true)]
        [InlineData("Texture2D<float4>", "Texture2D<float1>", true)]
        [InlineData("Texture2D<float4>", "Texture2D<float2>", true)]
        [InlineData("Texture2D<float4>", "Texture2D<float3>", true)]
        [InlineData("Texture2D<float4>", "Texture2D<int4>", true)]
        [InlineData("Texture2D<float4>", "TextureCube<float4>", true)]
        [InlineData("Texture2D<float4>", "Texture2DArray<float4>", true)]
        [InlineData("Texture2D<float4>", "Texture2D<Alias>", true)]
        [InlineData("Texture2D<float4>", "Texture2D<vector<float,4>>", true)]
        [InlineData("Texture2D<float4>", "SamplerState<float4>", true)]
        [InlineData("Texture2D<float4>", "float4", true)]
        public void ResourceFiniteTruthRequiresBothCertificates(string target, string source, bool unknown)
        {
            var f = Capture("struct S {float field;}; S make(" + target + " a); " + source + " x; float use(){return make(x).field;}");
            if (unknown) { AssertTerminal(f, GuardedQueryStatus.UnknownContext); }
            else if (target == source) { Assert.Equal(GuardedQueryStatus.Resolved, Query(f).Status); }
            else { AssertTerminal(f, GuardedQueryStatus.NoBinding); }
        }
        [Theory]
        [InlineData("out SamplerState a", "Texture2D<float4> x;", "float use()")]
        [InlineData("inout SamplerState a", "Texture2D<float4> x;", "float use()")]
        [InlineData("SamplerState a", "const Texture2D<float4> x;", "float use()")]
        [InlineData("SamplerState a", "uniform Texture2D<float4> x;", "float use()")]
        [InlineData("SamplerState a", "", "float use(out Texture2D<float4> x)")]
        [InlineData("SamplerState a", "", "float use(inout Texture2D<float4> x)")]
        [InlineData("Texture2D<float4> a", "Texture2D<float4> x[2];", "float use()")]
        public void ResourceUnsupportedEvidencePrecedesMismatch(string parameter, string declaration, string header)
        { AssertTerminal(Capture("struct S {float field;}; S make(" + parameter + "); " + declaration + header + "{return make(x).field;}"), GuardedQueryStatus.UnknownContext); }
        [Theory]
        [InlineData("Texture2D<float4> makeResource();", "makeResource()")]
        [InlineData("Texture2D<float4> x[2];", "x[0]")]
        [InlineData("Texture2D<float4> x;", "x.Sample(s,uv)")]
        [InlineData("struct Wrap {Texture2D<float4> tex;}; Wrap x;", "x.tex")]
        public void ResourceComputedSourcesNeverBecomeDirectInputEvidence(string declaration, string argument)
        { AssertTerminal(Capture("struct S {float field;}; S make(Texture2D<float4> a); " + declaration + " float use(){return make(" + argument + ").field;}"), GuardedQueryStatus.UnknownContext); }
        [Fact]
        public void ResourceSameTypeDistinctDeclarationsAgreeWithoutBindingIdentity()
        {
            var f = Capture("struct S {float field;}; S make(Texture2D<float4> a); Texture2D<float4> x; Texture2D<float4> x; float use(){return make(x).field;}");
            var symbols = f.Route.Analysis.Declarations.Where(d => d.Symbol.Name == "x").Select(d => d.Symbol).ToArray();
            Assert.Equal(2, symbols.Length); Assert.NotSame(symbols[0].Type, symbols[1].Type);
            Assert.Equal(GuardedQueryStatus.Resolved, Query(f).Status);
        }
        [Fact]
        public void ResourceConditionalCorrelationExcludesDecoy()
        {
            var f = Capture("struct A {float field;}; struct B {int field;}; struct D {bool field;};\nA make(Texture2D<float4> a,SamplerState b);\nB make(SamplerState a,Texture2D<float4> b);\nD make(Texture2D<float4> a,Texture2D<float4> b);\n#if defined(FEATURE)\nTexture2D<float4> x; SamplerState y;\n#else\nSamplerState x; Texture2D<float4> y;\n#endif\nfloat use(){return make(x,y).field;}");
            Assert.Equal(GuardedQueryStatus.Resolved, Query(f).Status);
            Assert.Equal(2, HlslFeatureProvider.Definitions(f.Analysis, f.Offset).Count);
            Assert.DoesNotContain("bool", HlslFeatureProvider.Hover(f.Analysis, f.Offset)!.Contents.Value);
            Assert.False(f.Route.CompatibilityAttempted);
        }
        [Theory]
        [InlineData("#if defined(FEATURE)\nTexture2D<float4> x;\n#endif")]
        [InlineData("#if defined(FEATURE)\nTexture2D<float4> x;\n#else\nTexture2D x;\n#endif")]
        [InlineData("Texture2D<float4> x; Texture2D x;")]
        public void ResourceGapAndUnknownAlternativesSuppressConsumers(string declaration)
        { AssertTerminal(Capture("struct S {float field;}; S make(Texture2D<float4> a);\n" + declaration + "\nfloat use(){return make(x).field;}"), GuardedQueryStatus.UnknownContext); }
        [Fact]
        public void ResourceNewCompleteSignatureUsesExactArity()
        { AssertTerminal(Capture("struct S {float field;}; S make(Texture2D<float4> a); float use(){return make().field;}"), GuardedQueryStatus.NoBinding); }
        [Fact]
        public void ResourceProductionBudgetsAreAtomicAndCancellable()
        {
            var f = Capture("struct S {float field;}; S make(Texture2D<float4> a); Texture2D<float4> x; float use(){return make(x).field;}");
            GuardedQueryResult Run(GuardedCallBudget budget, CancellationToken token = default)
                => GuardedLookup.QueryCore(f.Route.Analysis, f.Route.Conditions, f.Analysis.Document.Uri, f.Offset, token, budget);
            var baseline = new GuardedCallBudget(CancellationToken.None);
            Assert.Equal(GuardedQueryStatus.Resolved, Run(baseline).Status);
            Assert.Equal(GuardedQueryStatus.Resolved, Run(new GuardedCallBudget(CancellationToken.None, baseline.Work)).Status);
            var exhausted = Run(new GuardedCallBudget(CancellationToken.None, baseline.Work - 1));
            Assert.Equal(GuardedQueryStatus.BudgetExceeded, exhausted.Status); Assert.Empty(exhausted.Candidates);
            var facts = Run(new GuardedCallBudget(CancellationToken.None, factLimit: 1));
            Assert.Equal(GuardedQueryStatus.BudgetExceeded, facts.Status); Assert.Empty(facts.Candidates);
            using var interrupted = new CancellationTokenSource();
            Assert.Throws<OperationCanceledException>(() => Run(new GuardedCallBudget(interrupted.Token,
                checkpoint: work => { if (work == baseline.Work - 1) { interrupted.Cancel(); } }), interrupted.Token));
            using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
            Assert.Throws<OperationCanceledException>(() => Run(new GuardedCallBudget(cancelled.Token), cancelled.Token));
        }
    }
}
