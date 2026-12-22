using System;
using System.Linq;
using System.Threading;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.LanguageServer.Features;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Preprocessing;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed partial class GuardedConditionalCallTests
    {
        [Theory]
        [InlineData("#define F make", "F(normalize(v))")]
        [InlineData("#define F(x) make(x)", "F(normalize(v))")]
        [InlineData("#define F(x) make(normalize(x))", "F(v)")]
        [InlineData("#define CAT(a,b) a##b", "CAT(ma,ke)(normalize(v))")]
        public void NormalizeContainingMacroCallSuppressesDefinitionsAndHover(string macro, string expression)
        {
            var fixture = Capture("struct S {float field;};\nS make(float3 x);\n" + macro
                + "\nfloat3 v; float use(){return " + expression + ".field;}");
            AssertTerminal(fixture, GuardedQueryStatus.UnknownContext);
            Assert.Empty(HlslFeatureProvider.Definitions(fixture.Analysis, fixture.Offset));
            Assert.Null(HlslFeatureProvider.Hover(fixture.Analysis, fixture.Offset));
            Assert.False(fixture.Route.CompatibilityAttempted);
        }
        [Theory]
        [InlineData("float2")]
        [InlineData("float3")]
        [InlineData("float4")]
        public void NormalizeNestedResultRetainsActualFieldProvenance(string type)
        {
            var fixture = Capture("struct S {float field;};\nS make(" + type + " x);\n" + type + " v; float use(){return make(normalize(v)).field;}");
            Assert.Equal(GuardedQueryStatus.Resolved, Query(fixture).Status);
            var location = Assert.Single(HlslFeatureProvider.Definitions(fixture.Analysis, fixture.Offset));
            Assert.Equal(fixture.Analysis.Document.Uri, location.Uri);
            Assert.Equal((3, 16, 3, 21), (location.Range.Start.Line, location.Range.Start.Character, location.Range.End.Line, location.Range.End.Character));
            Assert.Contains("Field float field", HlslFeatureProvider.Hover(fixture.Analysis, fixture.Offset)!.Contents.Value);
            Assert.False(fixture.Route.CompatibilityAttempted);
        }
        [Theory]
        [InlineData("float<int> x; float use(){return make(x+1).field;}")]
        [InlineData("float use(float<int> x){return make(x+1).field;}")]
        [InlineData("float<int> first,x; float use(){return make(x+1).field;}")]
        [InlineData("float use(){float<int> first,x; return make(x+1).field;}")]
        [InlineData("float2<int> v; float use(){return make(v.x+1).field;}")]
        [InlineData("float use(float2<int> v){return make(v.x+1).field;}")]
        [InlineData("float2<int> first,v; float use(){return make(v.x+1).field;}")]
        [InlineData("float use(){float2<int> first,v; return make(v.x+1).field;}")]
        public void ArithmeticGenericOperandSyntaxSuppressesPublicMembers(string body)
        {
            AssertTerminal(Capture("struct S {float field;}; S make(float a); " + body), GuardedQueryStatus.UnknownContext);
        }
        [Theory]
        [InlineData("float", "x")]
        [InlineData("float2", "x.r")]
        public void ArithmeticConditionalGenericOperandVetoesAllMembers(string type, string argument)
        {
            string text = "struct S {float field;}; S make(float a);\n#if defined(FEATURE)\n" + type + " x;\n#else\n" + type + "<int> first,x;\n#endif\nfloat use(){return make(" + argument + "+1).field;}";
            var fixture = Capture(text);
            Assert.Contains(Analyze(fixture).Facts, f => f.Kind == CallFactKind.KnownField);
            AssertTerminal(fixture, GuardedQueryStatus.UnknownContext);
        }
        [Theory]
        [InlineData("float use(in const float x){return make(x+1).field;}")]
        [InlineData("static const float first,x; float use(){return make(x+1).field;}")]
        [InlineData("float use(in const float2 v){return make(v.r+1).field;}")]
        [InlineData("static const float2 first,v; float use(){return make(v.r+1).field;}")]
        public void ArithmeticPlainModifiedSlotsStillPublishMembers(string body)
        {
            var fixture = Capture("struct S {float field;}; S make(float a); " + body);
            Assert.Equal(GuardedQueryStatus.Resolved, Query(fixture).Status);
            Assert.Single(HlslFeatureProvider.Definitions(fixture.Analysis, fixture.Offset));
            Assert.False(fixture.Route.CompatibilityAttempted);
        }
        [Fact]
        public void ArithmeticPublishesOriginalFieldProvenanceAndSuppressesOverlapAndStructureBorrowing()
        {
            var f = Capture("struct S {float field;};\nS make(float x);\nint2 v; float use(){return make(v.x+1).field;}");
            Assert.Equal(GuardedQueryStatus.Resolved, Query(f).Status);
            var location = Assert.Single(HlslFeatureProvider.Definitions(f.Analysis, f.Offset));
            Assert.Equal(f.Analysis.Document.Uri, location.Uri);
            Assert.Equal((3, 16, 3, 21), (location.Range.Start.Line, location.Range.Start.Character, location.Range.End.Line, location.Range.End.Character));
            Assert.Contains("Field float field", HlslFeatureProvider.Hover(f.Analysis, f.Offset)!.Contents.Value);
            Assert.False(f.Route.CompatibilityAttempted);
            AssertTerminal(Capture("struct S {float field;}; S make(int x); S make(float x); float use(){return make(1+2).field;}"), GuardedQueryStatus.UnknownContext);
            AssertTerminal(Capture("struct S {float field;}; S make(S x); S a; S b; float use(){return make(a+b).field;}"), GuardedQueryStatus.UnknownContext);
        }
        [Fact]
        public void ArithmeticProductionFailureDiscardsAllCandidates()
        {
            var f = Capture("struct S {float field;}; S make(float x); int x; float y; float use(){return make(x+y).field;}");
            GuardedQueryResult Run(GuardedCallBudget budget, CancellationToken token = default) => GuardedLookup.QueryCore(f.Route.Analysis, f.Route.Conditions, f.Analysis.Document.Uri, f.Offset, token, budget);
            var baseline = new GuardedCallBudget(CancellationToken.None);
            Assert.Equal(GuardedQueryStatus.Resolved, Run(baseline).Status);
            Assert.Equal(GuardedQueryStatus.Resolved, Run(new GuardedCallBudget(CancellationToken.None, baseline.Work)).Status);
            foreach (var budget in new[] { new GuardedCallBudget(CancellationToken.None, baseline.Work - 1), new GuardedCallBudget(CancellationToken.None, factLimit: 6) })
            { var failure = Run(budget); Assert.Equal(GuardedQueryStatus.BudgetExceeded, failure.Status); Assert.Empty(failure.Candidates); }
        }
        [Theory]
        [InlineData("", "S v;", "v")]
        [InlineData("in", "S v;", "v")]
        [InlineData("in const", "const S v;", "v")]
        [InlineData("", "S g();", "g()")]
        public void StructureArgumentsPublishOwnedFieldWithoutCompatibility(string direction, string declarations, string argument)
        {
            var f = Capture("struct S {float field;};\nS make(" + direction + " S x);\n" + declarations + " float use(){return make(" + argument + ").field;}");
            Assert.Equal(GuardedQueryStatus.Resolved, Query(f).Status);
            var location = Assert.Single(HlslFeatureProvider.Definitions(f.Analysis, f.Offset));
            Assert.Equal(f.Analysis.Document.Uri, location.Uri);
            Assert.Equal((3, 16, 3, 21), (location.Range.Start.Line, location.Range.Start.Character, location.Range.End.Line, location.Range.End.Character));
            Assert.Contains("Field float field", HlslFeatureProvider.Hover(f.Analysis, f.Offset)!.Contents.Value);
            Assert.False(f.Route.CompatibilityAttempted);
        }
        [Theory]
        [InlineData("S make(S x); S<float> v;", "v")]
        [InlineData("S make(S<float> x); S v;", "v")]
        [InlineData("S make(S x); S<float> g();", "g()")]
        public void GenericStructureSyntaxRemainsTerminalUnknown(string declarations, string argument)
        { AssertTerminal(Capture("struct S {float field;}; " + declarations + " float use(){return make(" + argument + ").field;}"), GuardedQueryStatus.UnknownContext); }
        [Theory]
        [InlineData("out S x", "S v;")]
        [InlineData("inout S x", "S v;")]
        [InlineData("Missing x", "S v;")]
        [InlineData("S x", "Missing v;")]
        public void UnresolvedStructureArgumentsAreTerminal(string parameter, string declarations)
        { AssertTerminal(Capture("struct S {float field;}; S make(" + parameter + "); " + declarations + " float use(){return make(v).field;}"), GuardedQueryStatus.UnknownContext); }
        [Fact]
        public void StructureIdentityResolutionSharesAtomicBudgetAndCancellation()
        {
            var f = Capture("struct S {float field;}; S make(S x); S v; float use(){return make(v).field;}");
            GuardedQueryResult Run(GuardedCallBudget budget, CancellationToken token = default) => GuardedLookup.QueryCore(f.Route.Analysis, f.Route.Conditions, f.Analysis.Document.Uri, f.Offset, token, budget);
            var baseline = new GuardedCallBudget(CancellationToken.None);
            Assert.Equal(GuardedQueryStatus.Resolved, Run(baseline).Status);
            Assert.Equal(GuardedQueryStatus.Resolved, Run(new GuardedCallBudget(CancellationToken.None, baseline.Work)).Status);
            foreach (var budget in new[] { new GuardedCallBudget(CancellationToken.None, baseline.Work - 1), new GuardedCallBudget(CancellationToken.None, factLimit: 8), new GuardedCallBudget(CancellationToken.None, candidateLimit: 0) })
            { var failure = Run(budget); Assert.Equal(GuardedQueryStatus.BudgetExceeded, failure.Status); Assert.Empty(failure.Candidates); }
            using var cancellation = new CancellationTokenSource();
            Assert.Throws<OperationCanceledException>(() => Run(new GuardedCallBudget(cancellation.Token, checkpoint: work => { if (work == baseline.Work / 2) { cancellation.Cancel(); } }), cancellation.Token));
        }
        [Fact]
        public void ScalarConversionSharesCumulativeWorkFactsCandidatesAndCancellation()
        {
            var f = Capture("struct S {float field;};\nS make(float x);\nint g(int x);\nfloat use(){return make(g(1)).field;}");
            GuardedQueryResult Run(GuardedCallBudget budget, CancellationToken token = default) => GuardedLookup.QueryCore(f.Route.Analysis, f.Route.Conditions, f.Analysis.Document.Uri, f.Offset, token, budget);
            var baseline = new GuardedCallBudget(CancellationToken.None);
            Assert.Equal(GuardedQueryStatus.Resolved, Run(baseline).Status);
            Assert.Equal(GuardedQueryStatus.Resolved, Run(new GuardedCallBudget(CancellationToken.None, baseline.Work)).Status);
            foreach (int work in new[] { 1, baseline.Work / 2, baseline.Work - 1 })
            { var failure = Run(new GuardedCallBudget(CancellationToken.None, work)); Assert.Equal(GuardedQueryStatus.BudgetExceeded, failure.Status); Assert.Empty(failure.Candidates); }
            foreach (var budget in new[] { new GuardedCallBudget(CancellationToken.None, factLimit: 3), new GuardedCallBudget(CancellationToken.None, candidateLimit: 0) })
            { var failure = Run(budget); Assert.Equal(GuardedQueryStatus.BudgetExceeded, failure.Status); Assert.Empty(failure.Candidates); }
            using var cancellation = new CancellationTokenSource();
            Assert.Throws<OperationCanceledException>(() => Run(new GuardedCallBudget(cancellation.Token, checkpoint: work => { if (work == baseline.Work / 2) { cancellation.Cancel(); } }), cancellation.Token));
        }
        [Theory]
        [InlineData("int v;", "v")]
        [InlineData("int2 v;", "v.x")]
        [InlineData("int g(int x);", "g(1)")]
        public void ScalarInputConversionPublishesCertifiedField(string declarations, string argument)
        {
            var f = Capture("struct S {float field;};\nS make(in float x);\n" + declarations + " float use(){return make(" + argument + ").field;}");
            Assert.Equal(GuardedQueryStatus.Resolved, Query(f).Status);
            var location = Assert.Single(HlslFeatureProvider.Definitions(f.Analysis, f.Offset));
            Assert.Equal(f.Analysis.Document.Uri, location.Uri);
            Assert.Equal((3, 16, 3, 21), (location.Range.Start.Line, location.Range.Start.Character, location.Range.End.Line, location.Range.End.Character));
            Assert.Contains("Field float field", HlslFeatureProvider.Hover(f.Analysis, f.Offset)!.Contents.Value);
            Assert.False(f.Route.CompatibilityAttempted);
        }
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ScalarConvertedOverlapNeverSelectsBestCandidate(bool reverse)
        {
            string declarations = reverse ? "S make(int x); S make(float x);" : "S make(float x); S make(int x);";
            AssertTerminal(Capture("struct S {float field;}; " + declarations + " float use(){return make(1).field;}"), GuardedQueryStatus.UnknownContext);
            string nested = reverse ? "int g(int x); float g(float x);" : "float g(float x); int g(int x);";
            AssertTerminal(Capture("struct S {float field;}; S make(float x); " + nested + " float use(){return make(g(1)).field;}"), GuardedQueryStatus.UnknownContext);
        }
        [Fact]
        public void ScalarConvertedDecoyAndMappedLiteralAlternativesSuppressAggregate()
        {
            AssertTerminal(Capture("struct A {float field;}; struct B {int field;}; struct Decoy {bool field;};\nA make(float x,int y); B make(int x,float y); Decoy make(float x,float y);\n#if defined(FEATURE)\nfloat x; int y;\n#else\nint x; float y;\n#endif\nfloat use(){return make(x,y).field;}"), GuardedQueryStatus.UnknownContext);
            AssertTerminal(Capture("#if defined(FEATURE)\n#define ARG 1.0\n#else\n#define ARG 1\n#endif\nstruct A {float field;}; struct B {int field;}; A make(float x); B make(int x); float use(){return make(ARG).field;}"), GuardedQueryStatus.UnknownContext);
            AssertTerminal(Capture("struct A {float field;}; struct B {int field;}; A make(float x); B make(int x);\n#if defined(FEATURE)\nfloat g();\n#else\nint g();\n#endif\nfloat use(){return make(g()).field;}"), GuardedQueryStatus.UnknownContext);
        }
        [Fact]
        public void ScalarConversionUnknownDirectionAndConditionalGapsVetoKnownFields()
        {
            foreach (string direction in new[] { "out", "inout" })
            foreach (string argument in new[] { "1", "v.x" })
            { AssertTerminal(Capture("struct S {float field;}; S make(" + direction + " float x); int2 v; float use(){return make(" + argument + ").field;}"), GuardedQueryStatus.UnknownContext); }
            foreach (string alternative in new[] { "bool v;", "" })
            {
                var f = Capture("struct S {float field;}; S make(float x);\n#if defined(FEATURE)\nint v;\n#else\n" + alternative + "\n#endif\nfloat use(){return make(v).field;}");
                Assert.Contains(Analyze(f).Facts, x => x.Kind == CallFactKind.KnownField);
                AssertTerminal(f, GuardedQueryStatus.UnknownContext);
            }
        }
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ArgumentCallsSelectExactScalarAndKeepFieldProvenance(bool reverse)
        {
            var f = Capture("struct A {float field;};\nstruct B {int field;};\n" +
                (reverse ? "B make(int x);\nA make(float x);" : "A make(float x);\nB make(int x);") +
                "\nfloat use(){struct A {int other;}; return make(1.0).field;}");
            Assert.Equal(GuardedQueryStatus.Resolved, Query(f).Status);
            var fact = Assert.Single(Analyze(f).Facts, x => x.Kind == CallFactKind.KnownField);
            Assert.Equal("float", fact.Function!.Symbol.FunctionSignature!.Parameters[0].Type.Name);
            Assert.Equal("A", fact.Container!.Symbol.Name);
            Assert.NotSame(fact.Function.Composition, fact.Field!.Composition);
            var location = Assert.Single(HlslFeatureProvider.Definitions(f.Analysis, f.Offset));
            Assert.Equal(f.Analysis.Document.Uri, location.Uri);
            Assert.Equal((3, 16, 3, 21), (location.Range.Start.Line, location.Range.Start.Character, location.Range.End.Line, location.Range.End.Character));
            Assert.Contains("Field float field", HlslFeatureProvider.Hover(f.Analysis, f.Offset)!.Contents.Value);
            Assert.False(f.Route.CompatibilityAttempted);
        }
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void VectorArgumentCallsKeepExactFieldProvenance(bool reverse)
        {
            var f = Capture("struct A {float field;};\nstruct B {int field;};\n" +
                (reverse ? "B make(int3 x);\nA make(in float2 x);" : "A make(in float2 x);\nB make(int3 x);") +
                "\nfloat2 v; float use(){return make(v).field;}");
            Assert.Equal(GuardedQueryStatus.Resolved, Query(f).Status);
            var fact = Assert.Single(Analyze(f).Facts, x => x.Kind == CallFactKind.KnownField);
            Assert.Equal("float2", fact.Function!.Symbol.FunctionSignature!.Parameters[0].Type.Name);
            Assert.Equal("A", fact.Container!.Symbol.Name);
            var location = Assert.Single(HlslFeatureProvider.Definitions(f.Analysis, f.Offset));
            Assert.Equal(f.Analysis.Document.Uri, location.Uri);
            Assert.Equal((3, 16, 3, 21), (location.Range.Start.Line, location.Range.Start.Character, location.Range.End.Line, location.Range.End.Character));
            Assert.Contains("Field float field", HlslFeatureProvider.Hover(f.Analysis, f.Offset)!.Contents.Value);
            Assert.False(f.Route.CompatibilityAttempted);
        }
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void MatrixArgumentCallsKeepExactFieldProvenance(bool reverse)
        {
            var f = Capture("struct A {float field;};\nstruct B {int field;};\n" +
                (reverse ? "B make(float3x2 x);\nA make(in float2x3 x);" : "A make(in float2x3 x);\nB make(float3x2 x);") +
                "\nfloat2x3 v; float use(){return make(v).field;}");
            Assert.Equal(GuardedQueryStatus.Resolved, Query(f).Status);
            var fact = Assert.Single(Analyze(f).Facts, x => x.Kind == CallFactKind.KnownField);
            Assert.Equal("float2x3", fact.Function!.Symbol.FunctionSignature!.Parameters[0].Type.Name);
            Assert.Equal("A", fact.Container!.Symbol.Name);
            var location = Assert.Single(HlslFeatureProvider.Definitions(f.Analysis, f.Offset));
            Assert.Equal(f.Analysis.Document.Uri, location.Uri);
            Assert.Equal((3, 16, 3, 21), (location.Range.Start.Line, location.Range.Start.Character, location.Range.End.Line, location.Range.End.Character));
            Assert.Contains("Field float field", HlslFeatureProvider.Hover(f.Analysis, f.Offset)!.Contents.Value);
            Assert.False(f.Route.CompatibilityAttempted);
        }
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void SwizzleArgumentCallsKeepExactFieldProvenance(bool reverse)
        {
            var f = Capture("struct A {float field;};\nstruct B {int field;};\n" +
                (reverse ? "B make(int3 x);\nA make(in float2 x);" : "A make(in float2 x);\nB make(int3 x);") +
                "\nfloat3 v; float use(){return make(v.yx).field;}");
            Assert.Equal(GuardedQueryStatus.Resolved, Query(f).Status);
            var fact = Assert.Single(Analyze(f).Facts, x => x.Kind == CallFactKind.KnownField);
            Assert.Equal("float2", fact.Function!.Symbol.FunctionSignature!.Parameters[0].Type.Name);
            Assert.Equal("A", fact.Container!.Symbol.Name);
            var location = Assert.Single(HlslFeatureProvider.Definitions(f.Analysis, f.Offset));
            Assert.Equal(f.Analysis.Document.Uri, location.Uri);
            Assert.Equal((3, 16, 3, 21), (location.Range.Start.Line, location.Range.Start.Character, location.Range.End.Line, location.Range.End.Character));
            Assert.Contains("Field float field", HlslFeatureProvider.Hover(f.Analysis, f.Offset)!.Contents.Value);
            Assert.False(f.Route.CompatibilityAttempted);
        }
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void VectorConditionalUnknownMissingAndOrdinaryOverlapRemainTerminal(bool reverse)
        {
            var unknown = Capture("struct S {float field;};\n#if defined(FEATURE)\n" + (reverse ? "Missing" : "S") + " make(float2 x);\n#else\n" + (reverse ? "S" : "Missing") + " make(float2 x);\n#endif\nfloat2 x; float use(){return make(x).field;}");
            Assert.Contains(Analyze(unknown).Facts, x => x.Kind == CallFactKind.KnownField);
            AssertTerminal(unknown, GuardedQueryStatus.UnknownContext);
            var missing = Capture("#if defined(FEATURE)\nstruct S {float " + (reverse ? "other" : "field") + ";};\n#else\nstruct S {int " + (reverse ? "field" : "other") + ";};\n#endif\nS make(float2 x); float2 x; float use(){return make(x).field;}");
            Assert.Equal(CallCoverage.Complete, Analyze(missing).Coverage);
            Assert.Equal(GuardedQueryStatus.Resolved, Query(missing).Status);
            Assert.Single(HlslFeatureProvider.Definitions(missing.Analysis, missing.Offset));
            string ordinary = "S make(float2 x);\n", conditional = "#if defined(FEATURE)\nS make(float2 x);\n#else\nS make(int3 x);\n#endif\n";
            AssertTerminal(Capture("struct S {float field;};\n" + (reverse ? ordinary + conditional : conditional + ordinary) + "float2 x; float use(){return make(x).field;}"), GuardedQueryStatus.UnknownContext);
        }
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void MatrixConditionalUnknownMissingAndOrdinaryOverlapRemainTerminal(bool reverse)
        {
            var unknown = Capture("struct S {float field;};\n#if defined(FEATURE)\n" + (reverse ? "Missing" : "S") + " make(float2x3 x);\n#else\n" + (reverse ? "S" : "Missing") + " make(float2x3 x);\n#endif\nfloat2x3 x; float use(){return make(x).field;}");
            Assert.Contains(Analyze(unknown).Facts, x => x.Kind == CallFactKind.KnownField);
            AssertTerminal(unknown, GuardedQueryStatus.UnknownContext);
            var missing = Capture("#if defined(FEATURE)\nstruct S {float " + (reverse ? "other" : "field") + ";};\n#else\nstruct S {int " + (reverse ? "field" : "other") + ";};\n#endif\nS make(float2x3 x); float2x3 x; float use(){return make(x).field;}");
            Assert.Equal(CallCoverage.Complete, Analyze(missing).Coverage);
            Assert.Equal(GuardedQueryStatus.Resolved, Query(missing).Status);
            Assert.Single(HlslFeatureProvider.Definitions(missing.Analysis, missing.Offset));
            string ordinary = "S make(float2x3 x);\n", conditional = "#if defined(FEATURE)\nS make(float2x3 x);\n#else\nS make(float3x2 x);\n#endif\n";
            AssertTerminal(Capture("struct S {float field;};\n" + (reverse ? ordinary + conditional : conditional + ordinary) + "float2x3 x; float use(){return make(x).field;}"), GuardedQueryStatus.UnknownContext);
        }
        [Theory]
        [InlineData("S make(out float2 x); float2 x;", "x")]
        [InlineData("S make(inout float2 x); int3 x;", "x")]
        [InlineData("S make(float2 x); float2 x;", "float2(1,2)")]
        [InlineData("S make(float2 x); float2 g(); float2 g();", "g()")]
        [InlineData("S make(float2 x); float2 g(float2 x); float2 h();", "g(h())")]
        public void VectorUnsupportedInputsNeverPublishKnownPrefix(string declarations, string argument)
        { AssertTerminal(Capture("struct S {float field;};\n" + declarations + "\nfloat use(){return make(" + argument + ").field;}"), GuardedQueryStatus.UnknownContext); }
        [Theory]
        [InlineData("S make(out float2x3 x); float2x3 x;", "x")]
        [InlineData("S make(inout float2x3 x); float3x2 x;", "x")]
        [InlineData("S make(float2x3 x); float2x3 x;", "float2x3(1,2)")]
        [InlineData("S make(float2x3 x); float2x3 g(); float2x3 g();", "g()")]
        [InlineData("S make(float2x3 x); float2x3 g(float2x3 x); float2x3 h();", "g(h())")]
        public void MatrixUnsupportedInputsNeverPublishKnownPrefix(string declarations, string argument)
        { AssertTerminal(Capture("struct S {float field;};\n" + declarations + "\nfloat use(){return make(" + argument + ").field;}"), GuardedQueryStatus.UnknownContext); }
        [Fact]
        public void VectorNestedDeclaredReturnAndCumulativeBoundaries()
        {
            var f = Capture("struct S {float field;};\nS make(float2 x);\nfloat2 g(float2 x); int3 g(int3 x);\nfloat2 v; float use(){return make(g(v)).field;}");
            GuardedQueryResult Run(GuardedCallBudget budget, CancellationToken token = default) => GuardedLookup.QueryCore(f.Route.Analysis, f.Route.Conditions, f.Analysis.Document.Uri, f.Offset, token, budget);
            var measured = new GuardedCallBudget(CancellationToken.None);
            Assert.Equal(GuardedQueryStatus.Resolved, Run(measured).Status);
            Assert.Equal(GuardedQueryStatus.Resolved, Run(new GuardedCallBudget(CancellationToken.None, measured.Work)).Status);
            foreach (var budget in new[] { new GuardedCallBudget(CancellationToken.None, measured.Work - 1), new GuardedCallBudget(CancellationToken.None, factLimit: 3), new GuardedCallBudget(CancellationToken.None, candidateLimit: 0) })
            {
                var failure = Run(budget); Assert.Equal(GuardedQueryStatus.BudgetExceeded, failure.Status); Assert.Empty(failure.Candidates);
            }
            using var cancellation = new CancellationTokenSource();
            Assert.Throws<OperationCanceledException>(() => Run(new GuardedCallBudget(cancellation.Token, checkpoint: work => { if (work == measured.Work - 1) { cancellation.Cancel(); } }), cancellation.Token));
            Assert.False(f.Route.CompatibilityAttempted);
        }
        [Fact]
        public void MatrixNestedDeclaredReturnAndCumulativeBoundaries()
        {
            var f = Capture("struct S {float field;};\nS make(float2x3 x);\nfloat2x3 g(float2x3 x); float3x2 g(float3x2 x);\nfloat2x3 v; float use(){return make(g(v)).field;}");
            GuardedQueryResult Run(GuardedCallBudget budget, CancellationToken token = default) => GuardedLookup.QueryCore(f.Route.Analysis, f.Route.Conditions, f.Analysis.Document.Uri, f.Offset, token, budget);
            var measured = new GuardedCallBudget(CancellationToken.None);
            Assert.Equal(GuardedQueryStatus.Resolved, Run(measured).Status);
            Assert.Equal(GuardedQueryStatus.Resolved, Run(new GuardedCallBudget(CancellationToken.None, measured.Work)).Status);
            foreach (var budget in new[] { new GuardedCallBudget(CancellationToken.None, measured.Work - 1), new GuardedCallBudget(CancellationToken.None, factLimit: 3), new GuardedCallBudget(CancellationToken.None, candidateLimit: 0) })
            {
                var failure = Run(budget); Assert.Equal(GuardedQueryStatus.BudgetExceeded, failure.Status); Assert.Empty(failure.Candidates);
            }
            using var cancellation = new CancellationTokenSource();
            Assert.Throws<OperationCanceledException>(() => Run(new GuardedCallBudget(cancellation.Token, checkpoint: work => { if (work == measured.Work - 1) { cancellation.Cancel(); } }), cancellation.Token));
            Assert.False(f.Route.CompatibilityAttempted);
        }
        [Fact]
        public void SwizzleNestedDeclaredReturnAndCumulativeBoundaries()
        {
            var f = Capture("struct S {float field;};\nS make(float2 x);\nfloat2 g(float2 x); int3 g(int3 x);\nfloat3 v; float use(){return make(g(v.yx)).field;}");
            GuardedQueryResult Run(GuardedCallBudget budget, CancellationToken token = default) => GuardedLookup.QueryCore(f.Route.Analysis, f.Route.Conditions, f.Analysis.Document.Uri, f.Offset, token, budget);
            var measured = new GuardedCallBudget(CancellationToken.None);
            Assert.Equal(GuardedQueryStatus.Resolved, Run(measured).Status);
            Assert.Equal(GuardedQueryStatus.Resolved, Run(new GuardedCallBudget(CancellationToken.None, measured.Work)).Status);
            foreach (var budget in new[] { new GuardedCallBudget(CancellationToken.None, measured.Work - 1), new GuardedCallBudget(CancellationToken.None, factLimit: 3), new GuardedCallBudget(CancellationToken.None, candidateLimit: 0) })
            {
                var failure = Run(budget); Assert.Equal(GuardedQueryStatus.BudgetExceeded, failure.Status); Assert.Empty(failure.Candidates);
            }
            int minimumFacts = Enumerable.Range(1, 512).First(limit => Run(new GuardedCallBudget(CancellationToken.None, factLimit: limit)).Status == GuardedQueryStatus.Resolved);
            Assert.Equal(GuardedQueryStatus.Resolved, Run(new GuardedCallBudget(CancellationToken.None, factLimit: minimumFacts)).Status);
            var factFailure = Run(new GuardedCallBudget(CancellationToken.None, factLimit: minimumFacts - 1));
            Assert.Equal(GuardedQueryStatus.BudgetExceeded, factFailure.Status); Assert.Empty(factFailure.Candidates);
            int minimumCandidates = Enumerable.Range(1, 128).First(limit => Run(new GuardedCallBudget(CancellationToken.None, candidateLimit: limit)).Status == GuardedQueryStatus.Resolved);
            Assert.Equal(GuardedQueryStatus.Resolved, Run(new GuardedCallBudget(CancellationToken.None, candidateLimit: minimumCandidates)).Status);
            var candidateFailure = Run(new GuardedCallBudget(CancellationToken.None, candidateLimit: minimumCandidates - 1));
            Assert.Equal(GuardedQueryStatus.BudgetExceeded, candidateFailure.Status); Assert.Empty(candidateFailure.Candidates);
            using var cancellation = new CancellationTokenSource();
            Assert.Throws<OperationCanceledException>(() => Run(new GuardedCallBudget(cancellation.Token, checkpoint: work => { if (work == measured.Work - 1) { cancellation.Cancel(); } }), cancellation.Token));
            Assert.False(f.Route.CompatibilityAttempted);
        }
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void VectorProductionPrunesImpossibleNoncallableTargets(bool reverse)
        {
            string left = reverse ? "int make;" : "S make(float2 x);";
            string right = reverse ? "S make(float2 x);" : "int make;";
            string use = reverse ? "!defined(FEATURE)" : "defined(FEATURE)";
            var f = Capture("struct S {float field;}; float2 v;\n#if defined(FEATURE)\n" + left + "\n#else\n" + right + "\n#endif\n#if " + use + "\nfloat use(){return make(v).field;}\n#endif");
            Assert.Equal(GuardedQueryStatus.Resolved, Query(f).Status);
            Assert.Single(HlslFeatureProvider.Definitions(f.Analysis, f.Offset));
            Assert.False(f.Route.CompatibilityAttempted);
        }
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void MatrixProductionPrunesImpossibleNoncallableTargets(bool reverse)
        {
            string left = reverse ? "int make;" : "S make(float2x3 x);";
            string right = reverse ? "S make(float2x3 x);" : "int make;";
            string use = reverse ? "!defined(FEATURE)" : "defined(FEATURE)";
            var f = Capture("struct S {float field;}; float2x3 v;\n#if defined(FEATURE)\n" + left + "\n#else\n" + right + "\n#endif\n#if " + use + "\nfloat use(){return make(v).field;}\n#endif");
            Assert.Equal(GuardedQueryStatus.Resolved, Query(f).Status);
            Assert.Single(HlslFeatureProvider.Definitions(f.Analysis, f.Offset));
            Assert.False(f.Route.CompatibilityAttempted);
        }
        [Fact]
        public void VectorProductionUnknownAndAbsentArgumentCoverageVetoKnownFields()
        {
            foreach (string alternative in new[] { "bool2 v;", "" })
            {
                var f = Capture("struct S {float field;}; S make(float2 x);\n#if defined(FEATURE)\nfloat2 v;\n#else\n" + alternative + "\n#endif\nfloat use(){return make(v).field;}");
                Assert.Contains(Analyze(f).Facts, x => x.Kind == CallFactKind.KnownField);
                AssertTerminal(f, GuardedQueryStatus.UnknownContext);
            }
        }
        [Fact]
        public void MatrixProductionUnknownAndAbsentArgumentCoverageVetoKnownFields()
        {
            foreach (string alternative in new[] { "bool2 v;", "" })
            {
                var f = Capture("struct S {float field;}; S make(float2x3 x);\n#if defined(FEATURE)\nfloat2x3 v;\n#else\n" + alternative + "\n#endif\nfloat use(){return make(v).field;}");
                Assert.Contains(Analyze(f).Facts, x => x.Kind == CallFactKind.KnownField);
                AssertTerminal(f, GuardedQueryStatus.UnknownContext);
            }
        }
        [Fact]
        public void SwizzleProductionUnknownAndAbsentReceiverCoverageVetoKnownFields()
        {
            foreach (string alternative in new[] { "bool2 v;", "", "float2 v;" })
            {
                var f = Capture("struct S {float field;}; S make(float x);\n#if defined(FEATURE)\nfloat4 v;\n#else\n" + alternative + "\n#endif\nfloat use(){return make(v.w).field;}");
                Assert.Contains(Analyze(f).Facts, x => x.Kind == CallFactKind.KnownField);
                AssertTerminal(f, GuardedQueryStatus.UnknownContext);
            }
            AssertTerminal(Capture("struct S {float field;}; S make(out float x); float2 v; float use(){return make(v.x).field;}"), GuardedQueryStatus.UnknownContext);
            AssertTerminal(Capture("struct S {float field;}; S make(int x); float2 v; float use(){return make(v.x).field;}"), GuardedQueryStatus.NoBinding);
        }
        [Fact]
        public void VectorProductionCorrelationNeverInventsDecoyTuple()
        {
            var f = Capture("struct A {float field;}; struct B {int field;}; struct Decoy {bool field;};\nA make(float2 x,int3 y); B make(int3 x,float2 y); Decoy make(float2 x,float2 y);\n#if defined(FEATURE)\nfloat2 x; int3 y;\n#else\nint3 x; float2 y;\n#endif\nfloat use(){return make(x,y).field;}");
            var query = Query(f);
            Assert.Equal(GuardedQueryStatus.Resolved, query.Status); Assert.Equal(2, query.Candidates.Count);
            Assert.False(f.Route.Conditions.IsSatisfiable(f.Route.Conditions.And(query.Candidates[0].Condition, query.Candidates[1].Condition), maximumAtoms: 32));
            Assert.False(f.Route.Conditions.IsSatisfiable(f.Route.Conditions.Not(f.Route.Conditions.Or(query.Candidates[0].Condition, query.Candidates[1].Condition)), maximumAtoms: 32));
            Assert.DoesNotContain("bool", HlslFeatureProvider.Hover(f.Analysis, f.Offset)!.Contents.Value);
            Assert.False(f.Route.CompatibilityAttempted);
        }
        [Fact]
        public void MatrixProductionCorrelationNeverInventsDecoyTuple()
        {
            var f = Capture("struct A {float field;}; struct B {int field;}; struct Decoy {bool field;};\nA make(float2x3 x,float3x2 y); B make(float3x2 x,float2x3 y); Decoy make(float2x3 x,float2x3 y);\n#if defined(FEATURE)\nfloat2x3 x; float3x2 y;\n#else\nfloat3x2 x; float2x3 y;\n#endif\nfloat use(){return make(x,y).field;}");
            var query = Query(f);
            Assert.Equal(GuardedQueryStatus.Resolved, query.Status); Assert.Equal(2, query.Candidates.Count);
            Assert.False(f.Route.Conditions.IsSatisfiable(f.Route.Conditions.And(query.Candidates[0].Condition, query.Candidates[1].Condition), maximumAtoms: 32));
            Assert.False(f.Route.Conditions.IsSatisfiable(f.Route.Conditions.Not(f.Route.Conditions.Or(query.Candidates[0].Condition, query.Candidates[1].Condition)), maximumAtoms: 32));
            Assert.DoesNotContain("bool", HlslFeatureProvider.Hover(f.Analysis, f.Offset)!.Contents.Value);
            Assert.False(f.Route.CompatibilityAttempted);
        }
        [Theory]
        [InlineData("float use(){float make;return make(v).field;}")]
        [InlineData("float use(){return make(x).field;float2 x;}")]
        [InlineData("float use(){return future(v).field;} S future(float2 x);")]
        public void VectorProductionHidingAndDeclarationOrderRemainTerminal(string body)
        { AssertTerminal(Capture("struct S {float field;}; S make(float2 x); float2 v; " + body), GuardedQueryStatus.UnknownContext); }
        [Theory]
        [InlineData("float use(){float make;return make(v).field;}")]
        [InlineData("float use(){return make(x).field;float2x3 x;}")]
        [InlineData("float use(){return future(v).field;} S future(float2x3 x);")]
        public void MatrixProductionHidingAndDeclarationOrderRemainTerminal(string body)
        { AssertTerminal(Capture("struct S {float field;}; S make(float2x3 x); float2x3 v; " + body), GuardedQueryStatus.UnknownContext); }
        [Fact]
        public void VectorRecursiveTargetIsTerminalEvenWithDeclaredReturn()
        { AssertTerminal(Capture("struct S {float field;}; S make(float2 x){return make(x).field;}"), GuardedQueryStatus.UnknownContext); }
        [Fact]
        public void MatrixRecursiveTargetIsTerminalEvenWithDeclaredReturn()
        { AssertTerminal(Capture("struct S {float field;}; S make(float2x3 x){return make(x).field;}"), GuardedQueryStatus.UnknownContext); }
        [Fact]
        public void VectorMemberSharedConsumersSuppressAggregateWithUnsupportedConsumer()
        {
            string text = "Shader \"T\" {\nHLSLINCLUDE\nstruct S {float field;}; S make(float2 x); float2 v; float use(){return make(v).field;}\nENDHLSL\nSubShader { Pass { HLSLPROGRAM\nfloat a;\nENDHLSL\n} Pass { HLSLPROGRAM\nfloat b;\nENDHLSL\n} } }";
            string uri = new System.Uri(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "shared-vector.shader")).AbsoluteUri;
            DocumentAnalysis Build(string source)
            {
                var store = new ShaderLab.Workspaces.DocumentStore(); store.Open(uri, "shaderlab", source, 1);
                var analysis = new DocumentAnalysis(store.Get(uri)!);
                EntryDependencies.Capture(analysis, new ShaderLab.Workspaces.WorkspaceFileProvider(store), new ShaderLab.Workspaces.IncludeConfiguration(System.IO.Path.GetTempPath()), CancellationToken.None);
                return analysis;
            }
            int offset = text.IndexOf(".field", StringComparison.Ordinal) + 2;
            var known = Build(text);
            Assert.Equal(2, known.RoutedEntries.Count);
            Assert.All(known.RoutedEntries, route => {
                Assert.Equal(GuardedAnalysisStatus.Accepted, route.Analysis.Status);
                Assert.Equal(GuardedQueryStatus.Resolved, GuardedLookup.Query(route.Analysis, route.Conditions, uri, offset).Status);
            });
            Assert.NotEmpty(HlslFeatureProvider.Definitions(known, offset));
            var broken = Build(text.Replace("float b;", "float b = ;", StringComparison.Ordinal));
            Assert.Equal(2, broken.RoutedEntries.Count);
            var accepted = Assert.Single(broken.RoutedEntries, route => route.Analysis.Status == GuardedAnalysisStatus.Accepted);
            var unsupported = Assert.Single(broken.RoutedEntries, route => route.Analysis.Status == GuardedAnalysisStatus.Unsupported);
            // The inherited call precedes Program-private declarations. This malformed Program
            // makes its route Unsupported, not a semantically Unknown shared-call alternative.
            var compatibilityBefore = broken.RoutedEntries.Select(route => route.CompatibilityAttempted).ToArray();
            Assert.False(accepted.CompatibilityAttempted);
            Assert.True(unsupported.CompatibilityAttempted); // Existing eager capture behavior.
            var acceptedQuery = GuardedLookup.Query(accepted.Analysis, accepted.Conditions, uri, offset);
            Assert.Equal(GuardedQueryStatus.Resolved, acceptedQuery.Status);
            Assert.NotEmpty(acceptedQuery.Candidates);
            Assert.Empty(HlslFeatureProvider.Definitions(broken, offset)); Assert.Null(HlslFeatureProvider.Hover(broken, offset));
            Assert.Equal(compatibilityBefore, broken.RoutedEntries.Select(route => route.CompatibilityAttempted).ToArray());
        }
        [Fact]
        public void MatrixMemberSharedConsumersSuppressAggregateWithUnsupportedConsumer()
        {
            string text = "Shader \"T\" {\nHLSLINCLUDE\nstruct S {float field;}; S make(float2x3 x); float2x3 v; float use(){return make(v).field;}\nENDHLSL\nSubShader { Pass { HLSLPROGRAM\nfloat a;\nENDHLSL\n} Pass { HLSLPROGRAM\nfloat b;\nENDHLSL\n} } }";
            string uri = new System.Uri(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "shared-matrix.shader")).AbsoluteUri;
            DocumentAnalysis Build(string source)
            {
                var store = new ShaderLab.Workspaces.DocumentStore(); store.Open(uri, "shaderlab", source, 1);
                var analysis = new DocumentAnalysis(store.Get(uri)!);
                EntryDependencies.Capture(analysis, new ShaderLab.Workspaces.WorkspaceFileProvider(store), new ShaderLab.Workspaces.IncludeConfiguration(System.IO.Path.GetTempPath()), CancellationToken.None);
                return analysis;
            }
            int offset = text.IndexOf(".field", StringComparison.Ordinal) + 2;
            var known = Build(text);
            Assert.Equal(2, known.RoutedEntries.Count);
            Assert.All(known.RoutedEntries, route => {
                Assert.Equal(GuardedAnalysisStatus.Accepted, route.Analysis.Status);
                Assert.Equal(GuardedQueryStatus.Resolved, GuardedLookup.Query(route.Analysis, route.Conditions, uri, offset).Status);
            });
            Assert.NotEmpty(HlslFeatureProvider.Definitions(known, offset));
            var broken = Build(text.Replace("float b;", "float b = ;", StringComparison.Ordinal));
            Assert.Equal(2, broken.RoutedEntries.Count);
            var accepted = Assert.Single(broken.RoutedEntries, route => route.Analysis.Status == GuardedAnalysisStatus.Accepted);
            var unsupported = Assert.Single(broken.RoutedEntries, route => route.Analysis.Status == GuardedAnalysisStatus.Unsupported);
            // The inherited call precedes Program-private declarations. This malformed Program
            // makes its route Unsupported, not a semantically Unknown shared-call alternative.
            var compatibilityBefore = broken.RoutedEntries.Select(route => route.CompatibilityAttempted).ToArray();
            Assert.False(accepted.CompatibilityAttempted);
            Assert.True(unsupported.CompatibilityAttempted); // Existing eager capture behavior.
            var acceptedQuery = GuardedLookup.Query(accepted.Analysis, accepted.Conditions, uri, offset);
            Assert.Equal(GuardedQueryStatus.Resolved, acceptedQuery.Status);
            Assert.NotEmpty(acceptedQuery.Candidates);
            Assert.Empty(HlslFeatureProvider.Definitions(broken, offset)); Assert.Null(HlslFeatureProvider.Hover(broken, offset));
            Assert.Equal(compatibilityBefore, broken.RoutedEntries.Select(route => route.CompatibilityAttempted).ToArray());
        }
        [Fact]
        public void ResourceMemberSharedConsumersSuppressAggregateWithUnsupportedConsumer()
        {
            string text = "Shader \"T\" {\nHLSLINCLUDE\nstruct S {float field;}; S make(Texture2D<float4> x); Texture2D<float4> v; float use(){return make(v).field;}\nENDHLSL\nSubShader { Pass { HLSLPROGRAM\nfloat a;\nENDHLSL\n} Pass { HLSLPROGRAM\nfloat b;\nENDHLSL\n} } }";
            string uri = new System.Uri(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "shared-resource.shader")).AbsoluteUri;
            DocumentAnalysis Build(string source)
            {
                var store = new ShaderLab.Workspaces.DocumentStore(); store.Open(uri, "shaderlab", source, 1);
                var analysis = new DocumentAnalysis(store.Get(uri)!);
                EntryDependencies.Capture(analysis, new ShaderLab.Workspaces.WorkspaceFileProvider(store), new ShaderLab.Workspaces.IncludeConfiguration(System.IO.Path.GetTempPath()), CancellationToken.None);
                return analysis;
            }
            int offset = text.IndexOf(".field", StringComparison.Ordinal) + 2;
            var known = Build(text);
            Assert.Equal(2, known.RoutedEntries.Count);
            Assert.All(known.RoutedEntries, route => {
                Assert.Equal(GuardedAnalysisStatus.Accepted, route.Analysis.Status);
                Assert.Equal(GuardedQueryStatus.Resolved, GuardedLookup.Query(route.Analysis, route.Conditions, uri, offset).Status);
            });
            Assert.NotEmpty(HlslFeatureProvider.Definitions(known, offset));
            var broken = Build(text.Replace("float b;", "float b = ;", StringComparison.Ordinal));
            Assert.Equal(2, broken.RoutedEntries.Count);
            var accepted = Assert.Single(broken.RoutedEntries, route => route.Analysis.Status == GuardedAnalysisStatus.Accepted);
            var unsupported = Assert.Single(broken.RoutedEntries, route => route.Analysis.Status == GuardedAnalysisStatus.Unsupported);
            // The inherited call precedes Program-private declarations. This malformed Program
            // makes its route Unsupported, not a semantically Unknown shared-call alternative.
            var compatibilityBefore = broken.RoutedEntries.Select(route => route.CompatibilityAttempted).ToArray();
            Assert.False(accepted.CompatibilityAttempted);
            Assert.True(unsupported.CompatibilityAttempted); // Existing eager capture behavior.
            var acceptedQuery = GuardedLookup.Query(accepted.Analysis, accepted.Conditions, uri, offset);
            Assert.Equal(GuardedQueryStatus.Resolved, acceptedQuery.Status);
            Assert.NotEmpty(acceptedQuery.Candidates);
            Assert.Empty(HlslFeatureProvider.Definitions(broken, offset)); Assert.Null(HlslFeatureProvider.Hover(broken, offset));
            Assert.Equal(compatibilityBefore, broken.RoutedEntries.Select(route => route.CompatibilityAttempted).ToArray());
        }
        [Fact]
        public void ProductionArgumentCorrelationDoesNotInventFloat2Float2Decoy()
        {
            var f = Capture("struct Left {float field;};\nstruct Right {int field;};\nstruct Decoy {bool field;};\nLeft make(float2 x,int2 y);\nRight make(int2 x,float2 y);\nDecoy make(float2 x,float2 y);\n#if defined(FEATURE)\nfloat2 x; int2 y;\n#else\nint2 x; float2 y;\n#endif\nfloat use(){return make(x,y).field;}");
            var query = Query(f); Assert.Equal(GuardedQueryStatus.Resolved, query.Status);
            Assert.Equal(2, query.Candidates.Count);
            Assert.False(f.Route.Conditions.IsSatisfiable(f.Route.Conditions.And(query.Candidates[0].Condition, query.Candidates[1].Condition), maximumAtoms: 32));
            Assert.False(f.Route.Conditions.IsSatisfiable(f.Route.Conditions.Not(f.Route.Conditions.Or(query.Candidates[0].Condition, query.Candidates[1].Condition)), maximumAtoms: 32));
            var locations = HlslFeatureProvider.Definitions(f.Analysis, f.Offset).OrderBy(x => x.Range.Start.Line).ToArray();
            Assert.Equal(new[] { 3, 4 }, locations.Select(x => x.Range.Start.Line));
            Assert.DoesNotContain("bool", HlslFeatureProvider.Hover(f.Analysis, f.Offset)!.Contents.Value);
            var analyzer = new GuardedCallMembers(f.Route.Analysis, f.Route.Conditions, new GuardedCallBudget(CancellationToken.None), CancellationToken.None);
            foreach (var region in f.Route.Analysis.Regions)
            foreach (int offset in region.Composition.Offsets(f.Analysis.Document.Uri, f.Offset))
            {
                var member = analyzer.FindMember(region, offset);
                if (!analyzer.Recognizes(member)) { continue; }
                var relation = ConditionalArgumentInputs.Evaluate(f.Route.Analysis, f.Route.Conditions, region, (HlslNode)member!.Elements[0]);
                Assert.Equal(ArgumentRelationCoverage.Complete, relation.Coverage);
                var known = relation.Facts.Where(x => x.Kind == ArgumentApplicabilityKind.KnownApplicable).ToArray();
                Assert.Equal(2, known.Length);
                Assert.All(known, x => Assert.Same(x.Overload.Owner, x.Overload.Declaration!.Composition.Semantics));
                Assert.DoesNotContain(known, x => x.Overload.Symbol.FunctionSignature!.ReturnType.Name == "Decoy");
            }
            Assert.False(f.Route.CompatibilityAttempted);
        }
        [Theory]
        [InlineData("S make(int x);", "1.0", false)]
        [InlineData("S make(float x);", "1.0,2.0", false)]
        [InlineData("S make(float x);", "1u", true)]
        [InlineData("S make(float x);", "1.0%2.0", true)]
        [InlineData("S make(float2 x);", "1.0", false)]
        [InlineData("S make(float x[2]);", "1.0,2.0", false)]
        [InlineData("S make(float2 x[2]);", "1.0,2.0", true)]
        public void ArgumentCallNonmatchIsDistinctFromUnsupportedKnowledge(string declaration, string arguments, bool unknown)
        {
            AssertTerminal(Capture("struct S {float field;};\n" + declaration + "\nfloat use(){return make(" + arguments + ").field;}"),
                unknown ? GuardedQueryStatus.UnknownContext : GuardedQueryStatus.NoBinding);
        }
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ArgumentCallKnownPlusUnknownNeverPublishesPrefix(bool reverse)
        {
            var f = Capture("struct S {float field;};\n#if defined(FEATURE)\n" + (reverse ? "Missing" : "S") + " make(float x);\n#else\n" + (reverse ? "S" : "Missing") + " make(float x);\n#endif\nfloat use(){return make(1.0).field;}");
            Assert.Contains(Analyze(f).Facts, x => x.Kind == CallFactKind.KnownField);
            AssertTerminal(f, GuardedQueryStatus.UnknownContext);
            var gap = Capture("struct S {float field;};\nS make(float x);\n#if defined(FEATURE)\nfloat x;\n#endif\nfloat use(){return make(x).field;}");
            Assert.Contains(Analyze(gap).Facts, x => x.Kind == CallFactKind.KnownField);
            AssertTerminal(gap, GuardedQueryStatus.UnknownContext);
        }
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ArgumentCallOrdinaryOverlapRemainsTerminalInEitherOrder(bool reverse)
        {
            string ordinary = "S make(float x);\n", conditional = "#if defined(FEATURE)\nS make(float x);\n#else\nS make(int x);\n#endif\n";
            var f = Capture("struct S {float field;};\n" + (reverse ? conditional + ordinary : ordinary + conditional) + "float use(){return make(1.0).field;}");
            Assert.Contains(Analyze(f).Facts, x => x.Kind == CallFactKind.Unknown && x.Reason == CallReason.Overlap);
            AssertTerminal(f, GuardedQueryStatus.UnknownContext);
            AssertTerminal(Capture("struct S {float field;};\nS make(float x);\nS make(float y);\nfloat use(){return make(1.0).field;}"), GuardedQueryStatus.UnknownContext);
        }
        [Fact]
        public void NestedArgumentCallUsesApplicableDeclaredReturnAndPreservesConditionalCorrelation()
        {
            var f = Capture("struct A {float field;};\nstruct B {int field;};\nA make(float x);\nB make(int x);\nfloat g(float x);\nint g(int x);\nfloat use(){return make(g(1.0)).field;}");
            Assert.Equal(GuardedQueryStatus.Resolved, Query(f).Status);
            Assert.Equal(3, Assert.Single(HlslFeatureProvider.Definitions(f.Analysis, f.Offset)).Range.Start.Line);
            var conditional = Capture("struct A {float field;};\nstruct B {int field;};\nA make(float2 x);\nB make(int2 x);\n#if defined(FEATURE)\nfloat2 g();\n#else\nint2 g();\n#endif\nfloat use(){return make(g()).field;}");
            Assert.Equal(2, HlslFeatureProvider.Definitions(conditional.Analysis, conditional.Offset).Count);
            Assert.False(conditional.Route.CompatibilityAttempted);
        }
        [Theory]
        [InlineData("float g();\nfloat g();", "g()")]
        [InlineData("float g(float x);\nfloat h();", "g(h())")]
        [InlineData("#if defined(FEATURE)\nfloat g();\n#endif", "g()")]
        [InlineData("", "use()")]
        public void NestedArgumentUncertaintyIsTerminal(string declarations, string argument)
        { AssertTerminal(Capture("struct S {float field;};\nS make(float x);\n" + declarations + "\nfloat use(){return make(" + argument + ").field;}"), GuardedQueryStatus.UnknownContext); }
        [Theory]
        [InlineData("float use(){float make; return make(1.0).field;}")]
        [InlineData("float use(){return make(x).field; float x;}")]
        [InlineData("float use(){return missing(1.0).field;}\nS missing(float x);")]
        public void ArgumentCallLexicalHidingAndFutureBindingsRemainTerminal(string use)
        { AssertTerminal(Capture("struct S {float field;};\nS make(float x);\n" + use), GuardedQueryStatus.UnknownContext); }
        [Fact]
        public void ArgumentCallAggregateUnknownWithEmptyFactsIsTerminal()
        { AssertTerminal(Capture("struct S {float field;};\nS make(float x){return make(x).field;}"), GuardedQueryStatus.UnknownContext); }
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ArgumentCallsPruneImpossibleNoncallableAlternativesBeforeApplicability(bool reverse)
        {
            string declarations = reverse ? "S make(float x);" : "int make;";
            string other = reverse ? "int make;" : "S make(float x);";
            var f = Capture("struct S {float field;};\n#if defined(FEATURE)\n" + declarations + "\n#else\n" + other + "\n#endif\n#if " + (reverse ? "defined(FEATURE)" : "!defined(FEATURE)") + "\nfloat use(){return make(1.0).field;}\n#endif");
            Assert.Equal(GuardedQueryStatus.Resolved, Query(f).Status);
            Assert.Single(HlslFeatureProvider.Definitions(f.Analysis, f.Offset));
            Assert.False(f.Route.CompatibilityAttempted);
        }
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ArgumentCallsTreatKnownAbsentFieldsAsCompleteNonmatches(bool allMissing)
        {
            var f = Capture("#if defined(FEATURE)\nstruct S {float " + (allMissing ? "other" : "field") + ";};\n#else\nstruct S {int other;};\n#endif\nS make(float x);\nfloat use(){return make(1.0).field;}");
            Assert.Equal(CallCoverage.Complete, Analyze(f).Coverage);
            if (allMissing) { AssertTerminal(f, GuardedQueryStatus.NoBinding); }
            else { Assert.Equal(GuardedQueryStatus.Resolved, Query(f).Status); Assert.Single(HlslFeatureProvider.Definitions(f.Analysis, f.Offset)); }
        }
        [Fact]
        public void MappedArgumentCallAlternativesConsumeOneQueryBudget()
        {
            var f = Capture("#if defined(FEATURE)\n#define ARG left\n#else\n#define ARG right\n#endif\nstruct A {float field;};\nstruct B {int field;};\nA make(float2 x);\nB make(int2 x);\nfloat2 left; int2 right;\nfloat use(){return make(ARG).field;}");
            var index = f.Route.Analysis.CallSites!;
            Assert.Equal(2, index.Discover(f.Analysis.Document.Uri, f.Offset, new GuardedCallBudget(CancellationToken.None)).Count());
            var budget = new GuardedCallBudget(CancellationToken.None);
            Assert.Equal(2, GuardedLookup.QueryCore(f.Route.Analysis, f.Route.Conditions, f.Analysis.Document.Uri, f.Offset, CancellationToken.None, budget).Candidates.Count);
            var failure = GuardedLookup.QueryCore(f.Route.Analysis, f.Route.Conditions, f.Analysis.Document.Uri, f.Offset, CancellationToken.None, new GuardedCallBudget(CancellationToken.None, budget.Work - 1));
            Assert.Equal(GuardedQueryStatus.BudgetExceeded, failure.Status); Assert.Empty(failure.Candidates);
        }
        [Fact]
        public void ArgumentCallsShareCumulativeWorkFactsCandidatesAndCancellation()
        {
            var f = Capture("struct S {float field;};\nS make(float x);\nfloat g(float x);\nfloat use(){return make(g(1.0)).field;}");
            GuardedQueryResult Run(GuardedCallBudget budget, CancellationToken token = default) => GuardedLookup.QueryCore(f.Route.Analysis, f.Route.Conditions, f.Analysis.Document.Uri, f.Offset, token, budget);
            var baseline = new GuardedCallBudget(CancellationToken.None);
            Assert.Equal(GuardedQueryStatus.Resolved, Run(baseline).Status);
            Assert.Equal(GuardedQueryStatus.Resolved, Run(new GuardedCallBudget(CancellationToken.None, baseline.Work)).Status);
            foreach (int work in new[] { 1, baseline.Work / 2, baseline.Work - 1 })
            { var failure = Run(new GuardedCallBudget(CancellationToken.None, work)); Assert.Equal(GuardedQueryStatus.BudgetExceeded, failure.Status); Assert.Empty(failure.Candidates); }
            foreach (var budget in new[] { new GuardedCallBudget(CancellationToken.None, factLimit: 3), new GuardedCallBudget(CancellationToken.None, candidateLimit: 0) })
            { var failure = Run(budget); Assert.Equal(GuardedQueryStatus.BudgetExceeded, failure.Status); Assert.Empty(failure.Candidates); }
            using var cancellation = new CancellationTokenSource();
            Assert.Throws<OperationCanceledException>(() => Run(new GuardedCallBudget(cancellation.Token, checkpoint: work => { if (work == baseline.Work / 2) { cancellation.Cancel(); } }), cancellation.Token));
            var noMatch = Capture("struct S {float field;};\nS make(int a,int b,int c,int d);\nfloat use(){return make(1.0,2.0,3.0,4.0).field;}");
            var exhausted = GuardedLookup.QueryCore(noMatch.Route.Analysis, noMatch.Route.Conditions, noMatch.Analysis.Document.Uri, noMatch.Offset, CancellationToken.None, new GuardedCallBudget(CancellationToken.None, factLimit: 4));
            Assert.Equal(GuardedQueryStatus.BudgetExceeded, exhausted.Status); Assert.Empty(exhausted.Candidates);
        }
    }
}
