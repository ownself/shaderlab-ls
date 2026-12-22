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
        [InlineData("float x[2]; float use(){return make(x).field;}")]
        [InlineData("float first[3],x[2]; float use(){return make(x).field;}")]
        [InlineData("float use(){float first[3],x[2]; return make(x).field;}")]
        [InlineData("float use(float x[2]){return make(x).field;}")]
        [InlineData("float use(in float x[2]){return make(x).field;}")]
        public void FixedArrayOwnedSourcesPublishOriginalShaderField(string body)
        {
            var f = Capture("struct S {float field;};\nS make(in float x[2]);\n" + body);
            Assert.Equal(GuardedQueryStatus.Resolved, Query(f).Status);
            var location = Assert.Single(HlslFeatureProvider.Definitions(f.Analysis, f.Offset));
            Assert.Equal(f.Analysis.Document.Uri, location.Uri);
            Assert.Equal((3, 16, 3, 21), (location.Range.Start.Line, location.Range.Start.Character, location.Range.End.Line, location.Range.End.Character));
            Assert.Contains("Field float field", HlslFeatureProvider.Hover(f.Analysis, f.Offset)!.Contents.Value);
            Assert.False(f.Route.CompatibilityAttempted);
        }
        [Theory]
        [InlineData("float", "[2]", "float", "[2]", false)]
        [InlineData("int", "[2]", "int", "[2]", false)]
        [InlineData("float", "[2]", "float", "[3]", false)]
        [InlineData("float", "[2]", "int", "[2]", false)]
        [InlineData("int", "[2]", "float", "[2]", false)]
        [InlineData("float", "[2]", "float", "[]", true)]
        [InlineData("float", "[2]", "float", "[N+1]", true)]
        [InlineData("float", "[2]", "float", "[0]", true)]
        [InlineData("float", "[2]", "float", "[2][3]", true)]
        [InlineData("float", "[2]", "float<int>", "[2]", true)]
        [InlineData("float", "[2]", "Missing", "[2]", true)]
        [InlineData("float", "[2]", "float2", "[2]", true)]
        [InlineData("float", "[2]", "float", "", true)]
        [InlineData("float", "", "float", "[2]", true)]
        public void FixedArrayFiniteTruthDoesNotLiftScalarConversion(string target, string targetSuffix, string source, string sourceSuffix, bool unknown)
        {
            var f = Capture("struct S {float field;}; S make(" + target + " a" + targetSuffix + "); " + source + " x" + sourceSuffix + "; float use(){return make(x).field;}");
            bool equal = target == source && targetSuffix == sourceSuffix;
            if (unknown) { AssertTerminal(f, GuardedQueryStatus.UnknownContext); }
            else if (equal) { Assert.Equal(GuardedQueryStatus.Resolved, Query(f).Status); }
            else { AssertTerminal(f, GuardedQueryStatus.NoBinding); }
        }
        [Theory]
        [InlineData("out float a[2]", "float x[3];", "float use()")]
        [InlineData("inout int a[2]", "float x[2];", "float use()")]
        [InlineData("const float a[2]", "float x[2];", "float use()")]
        [InlineData("uniform float a[2]", "float x[2];", "float use()")]
        [InlineData("float a[2]", "const float x[2];", "float use()")]
        [InlineData("float a[2]", "", "float use(out float x[3])")]
        [InlineData("int a[2]", "", "float use(inout float x[2])")]
        [InlineData("float a[2]", "float<int> first,x[2];", "float use()")]
        public void FixedArrayUnsupportedModifiersAndGenericSecondarySourceStayUnknown(string parameter, string declaration, string header)
        { AssertTerminal(Capture("struct S {float field;}; S make(" + parameter + "); " + declaration + header + "{return make(x).field;}"), GuardedQueryStatus.UnknownContext); }
        [Theory]
        [InlineData("float", "[2]", "float", "[3]")]
        [InlineData("float", "[2]", "int", "[2]")]
        public void FixedArrayConditionalLengthAndBaseCorrelationExcludesDecoy(string left, string leftSuffix, string right, string rightSuffix)
        {
            var f = Capture("struct A {float field;}; struct B {int field;}; struct D {bool field;};\nA make(" + left + " a" + leftSuffix + "," + right + " b" + rightSuffix + ");\nB make(" + right + " a" + rightSuffix + "," + left + " b" + leftSuffix + ");\nD make(" + left + " a" + leftSuffix + "," + left + " b" + leftSuffix + ");\n#if defined(FEATURE)\n" + left + " x" + leftSuffix + ";" + right + " y" + rightSuffix + ";\n#else\n" + right + " x" + rightSuffix + ";" + left + " y" + leftSuffix + ";\n#endif\nfloat use(){return make(x,y).field;}");
            Assert.Equal(GuardedQueryStatus.Resolved, Query(f).Status);
            Assert.Equal(2, HlslFeatureProvider.Definitions(f.Analysis, f.Offset).Count);
            Assert.DoesNotContain("bool", HlslFeatureProvider.Hover(f.Analysis, f.Offset)!.Contents.Value);
            Assert.False(f.Route.CompatibilityAttempted);
        }
        [Theory]
        [InlineData("#if defined(FEATURE)\nfloat x[2];\n#endif")]
        [InlineData("#if defined(FEATURE)\nfloat x[2];\n#else\nfloat x[];\n#endif")]
        [InlineData("float x[2]; float x[3];")]
        public void FixedArrayGapsUnknownAndConflictingTypeAlternativesSuppressAllConsumers(string declaration)
        { AssertTerminal(Capture("struct S {float field;}; S make(float a[2]);\n" + declaration + "\nfloat use(){return make(x).field;}"), GuardedQueryStatus.UnknownContext); }
        [Fact]
        public void FixedArrayDistinctArgumentDeclarationsWithIdenticalTypesRetainConsistentTypeEvidence()
        {
            var f = Capture("struct S {float field;}; S make(float a[2]); float x[2]; float x[2]; float use(){return make(x).field;}");
            var symbols = f.Route.Analysis.Declarations.Where(d => d.Symbol.Name == "x").Select(d => d.Symbol).ToArray();
            Assert.Equal(2, symbols.Length);
            Assert.NotSame(symbols[0], symbols[1]);
            Assert.NotSame(symbols[0].Type, symbols[1].Type);
            Assert.All(symbols, symbol => {
                Assert.Equal("float", symbol.Type.ElementType!.Name);
                Assert.Equal(2, symbol.Type.ArrayDimension!.ConstantExtent);
            });
            // Argument type alternatives agree; this is not competing applicable callee evidence
            // and does not certify whether duplicate variable declarations are valid HLSL.
            Assert.Equal(GuardedQueryStatus.Resolved, Query(f).Status);
            Assert.Single(HlslFeatureProvider.Definitions(f.Analysis, f.Offset));
            Assert.Contains("Field float field", HlslFeatureProvider.Hover(f.Analysis, f.Offset)!.Contents.Value);
            Assert.False(f.Route.CompatibilityAttempted);
        }
        [Fact]
        public void FixedArrayProductionBudgetsAreAtomicAndCancellable()
        {
            var f = Capture("struct S {float field;}; S make(float a[2]); float x[2]; float use(){return make(x).field;}");
            GuardedQueryResult Run(GuardedCallBudget budget, CancellationToken token = default)
                => GuardedLookup.QueryCore(f.Route.Analysis, f.Route.Conditions, f.Analysis.Document.Uri, f.Offset, token, budget);
            var baseline = new GuardedCallBudget(CancellationToken.None);
            Assert.Equal(GuardedQueryStatus.Resolved, Run(baseline).Status);
            Assert.Equal(GuardedQueryStatus.Resolved, Run(new GuardedCallBudget(CancellationToken.None, baseline.Work)).Status);
            var exhausted = Run(new GuardedCallBudget(CancellationToken.None, baseline.Work - 1));
            Assert.Equal(GuardedQueryStatus.BudgetExceeded, exhausted.Status); Assert.Empty(exhausted.Candidates);
            var facts = Run(new GuardedCallBudget(CancellationToken.None, factLimit: 1));
            Assert.Equal(GuardedQueryStatus.BudgetExceeded, facts.Status); Assert.Empty(facts.Candidates);
            using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
            Assert.Throws<OperationCanceledException>(() => Run(new GuardedCallBudget(cancelled.Token), cancelled.Token));
        }
    }
}
