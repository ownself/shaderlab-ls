using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.LanguageServer.Features;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class ArgumentCountDiagnosticsTests
    {
        private static DocumentAnalysis Analyze(string body) => MissingFieldDiagnosticsTests.AnalyzeText(MissingFieldDiagnosticsTests.Shader(body));
        [Theory]
        [InlineData("float f(int a);\nfloat use(){ /*😀*/ return f(1,2);}")]
        [InlineData("float f(int a){return a;}\nfloat use(){ /*😀*/ return f(1,2);}")]
        [InlineData("float f();\nfloat use(){ /*😀*/ return f(1,2);}")]
        public void ErrorUsesActualCalleeUtf16Range(string body)
        {
            var diagnostic = Assert.Single(DiagnosticsProvider.Build(Analyze(body)).Diagnostics);
            Assert.Equal("HlslArgumentCount", diagnostic.Code); Assert.Equal(1, diagnostic.Severity);
            Assert.Equal(3, diagnostic.Range.Start.Line);
            Assert.Equal(body.Split('\n')[1].IndexOf("f(1,2)", StringComparison.Ordinal), diagnostic.Range.Start.Character);
            Assert.Equal(diagnostic.Range.Start.Character + 1, diagnostic.Range.End.Character);
        }
        [Theory]
        [InlineData("float f(int a);\nfloat use(){return f(1);}")]
        [InlineData("float f(int a);\nfloat use(){return f(unknown);}")]
        [InlineData("float f(int a);\nfloat use(){return f(float4(1,2,3,4));}")]
        [InlineData("float use(){return normalize(1,2);}")]
        [InlineData("float use(){return UNITY_UNKNOWN(1,2);}")]
        [InlineData("float use(){return unknown(1,2);}")]
        [InlineData("float use(){return float4(1,2);}")]
        [InlineData("float f(int a);\n#define F f\nfloat use(){return F(1,2);}")]
        [InlineData("float f(int a=0);\nfloat use(){return f(1,2);}")]
        [InlineData("float f(Missing a);\nfloat use(){return f(1,2);}")]
        [InlineData("float f(int a);\nfloat use(){int f; return f(1,2);}")]
        [InlineData("float f(int a);\nfloat use(){return f(1,);}")]
        [InlineData("float f(int a);\nfloat use(){return f(1,2);")]
        [InlineData("#if A\nfloat f(int a);\n#endif\nfloat use(){return f(1,2);}")]
        [InlineData("#if A\nfloat f(int a);\n#else\nfloat f(int a,int b);\n#endif\nfloat use(){return f(1,2);}")]
        [InlineData("#if A\nfloat f(int a);\n#else\nfloat f(Missing a);\n#endif\nfloat use(){return f(1,2);}")]
        public void AnyUncertaintyOrSameAritySuppresses(string body)
        { Assert.DoesNotContain(DiagnosticsProvider.Build(Analyze(body)).Diagnostics, d => d.Code == "HlslArgumentCount"); }
        [Theory]
        [InlineData("Missing f(int a);\nfloat use(){return f(1,2);}")]
        [InlineData("#if A\nMissing f(int a);\n#else\nfloat f(int a);\n#endif\nfloat use(){return f(1,2);}")]
        public void UnknownReturnSlotVetoesEvenSyntacticallyCompleteSignatures(string body)
        {
            var analysis = Analyze(body);
            var unknown = Assert.Single(Assert.Single(analysis.RoutedEntries).Analysis.Regions
                .SelectMany(region => region.Composition.Semantics.RootScope.Symbols),
                symbol => symbol.Name == "f" && symbol.FunctionSignature?.ReturnType.Kind == ShaderLab.Semantics.HlslTypeKind.Unknown);
            Assert.True(unknown.FunctionSignature!.IsComplete);
            Assert.DoesNotContain(DiagnosticsProvider.Build(analysis).Diagnostics, diagnostic => diagnostic.Code == "HlslArgumentCount");
        }
        [Theory]
        [InlineData("void")]
        [InlineData("float")]
        public void KnownAndVoidReturnSlotsStillProveWrongArity(string returnType)
        {
            var analysis = Analyze(returnType + " f(int a);\nvoid use(){f(1,2);}");
            Assert.Equal("HlslArgumentCount", Assert.Single(DiagnosticsProvider.Build(analysis).Diagnostics).Code);
        }
        [Fact]
        public void ConditionalAllWrongAndRecursionUseDeclarationSignatures()
        {
            Assert.Equal("HlslArgumentCount", Assert.Single(DiagnosticsProvider.Build(Analyze("#if A\nfloat f(int a);\n#else\nfloat f();\n#endif\nfloat use(){return f(1,2);}")).Diagnostics).Code);
            Assert.Equal("HlslArgumentCount", Assert.Single(DiagnosticsProvider.Build(Analyze("float f(int a){return f(1,2);}")).Diagnostics).Code);
        }
        [Fact]
        public void MissingArgumentAndUnknownSatAvailabilityRemainConservative()
        {
            Assert.Equal("HlslArgumentCount", Assert.Single(DiagnosticsProvider.Build(Analyze("float f(int a);\nfloat use(){return f();}")).Diagnostics).Code);
            string guard = string.Join(" && ", Enumerable.Range(0, 33).Select(i => "defined(F" + i + ")"));
            Assert.DoesNotContain(DiagnosticsProvider.Build(Analyze("#if " + guard + "\nfloat f(int a,int b);\n#else\nfloat f(int a);\n#endif\nfloat use(){return f(1,2);}")).Diagnostics, d => d.Code == "HlslArgumentCount");
        }
        internal static string SharedShader(string second = "float b;") => MissingFieldDiagnosticsTests.SharedShader(second)
            .Replace("struct S {float field;};", "float f(int a);", StringComparison.Ordinal)
            .Replace("float use(S value){return value.typo;}", "float use(){ /*😀*/ return f(1,2);}", StringComparison.Ordinal);
        [Fact]
        public void ActualSharedConsumersAllWrongPublishOneOriginalCallee()
        {
            var analysis = MissingFieldDiagnosticsTests.AnalyzeText(SharedShader());
            Assert.Equal(2, analysis.EntryPlans.Count); Assert.Equal(2, analysis.RoutedEntries.Count);
            Assert.All(analysis.EntryPlans, plan => Assert.Equal(2, plan.Segments.Count));
            var diagnostic = Assert.Single(DiagnosticsProvider.Build(analysis).Diagnostics);
            Assert.Equal("HlslArgumentCount", diagnostic.Code); Assert.Equal(1, diagnostic.Severity);
            Assert.Equal(3, diagnostic.Range.Start.Line);
            Assert.Equal("float use(){ /*😀*/ return ".Length, diagnostic.Range.Start.Character);
            Assert.Equal(diagnostic.Range.Start.Character + 1, diagnostic.Range.End.Character);
            Assert.Empty(DiagnosticsProvider.Build(MissingFieldDiagnosticsTests.AnalyzeText(SharedShader().Replace("f(1,2)", "f(1)", StringComparison.Ordinal))).Diagnostics);
        }
        [Theory]
        [InlineData("#if A\nfloat f(int a);\n#else\nfloat f(int a,int b);\n#endif")]
        [InlineData("Missing f(int a);")]
        [InlineData("#if A\nMissing f(int a);\n#else\nfloat f(int a);\n#endif")]
        [InlineData("float f(int a=0);")]
        [InlineData("#if A\nfloat f(int a);\n#endif")]
        [InlineData("#define TYPE float\nTYPE f(int a);")]
        public void SharedSameArityUnknownReturnIncompleteCoverageAndMacroVeto(string declaration)
        {
            var analysis = MissingFieldDiagnosticsTests.AnalyzeText(SharedShader().Replace("float f(int a);", declaration, StringComparison.Ordinal));
            Assert.Equal(2, analysis.EntryPlans.Count);
            Assert.Empty(DiagnosticsProvider.Build(analysis).Diagnostics);
        }
        [Fact]
        public void SharedUnsupportedActualConsumerVetoesAndRestores()
        {
            var analysis = MissingFieldDiagnosticsTests.AnalyzeText(SharedShader("struct Bad { Missing field; };"));
            Assert.Single(analysis.RoutedEntries, r => r.Analysis.Status == ShaderLab.Preprocessing.GuardedAnalysisStatus.Unsupported);
            Assert.Single(analysis.RoutedEntries, r => r.Analysis.Status == ShaderLab.Preprocessing.GuardedAnalysisStatus.Accepted);
            Assert.Empty(DiagnosticsProvider.Build(analysis).Diagnostics);
            Assert.Single(DiagnosticsProvider.Build(MissingFieldDiagnosticsTests.AnalyzeText(SharedShader())).Diagnostics);
        }
        [Fact]
        public void MissingActualConsumerRouteCannotDisappearFromCoverage()
        {
            var analysis = MissingFieldDiagnosticsTests.AnalyzeText(SharedShader());
            Assert.Equal(2, analysis.EntryPlans.Count);
            analysis.RoutedEntries.RemoveAt(1);
            Assert.Empty(DiagnosticsProvider.Build(analysis).Diagnostics);
        }
        [Fact]
        public void OwnedCallIgnoresUnrelatedUnsupportedProgram()
        {
            string text = "Shader \"T\" { SubShader { Pass { HLSLPROGRAM\nfloat f(int a); float use(){return f(1,2); }\nENDHLSL\n} Pass { HLSLPROGRAM\nstruct Bad {Missing field;};\nENDHLSL\n} } }";
            var analysis = MissingFieldDiagnosticsTests.AnalyzeText(text);
            Assert.Single(analysis.RoutedEntries, r => r.Analysis.Status == ShaderLab.Preprocessing.GuardedAnalysisStatus.Unsupported);
            Assert.Equal("HlslArgumentCount", Assert.Single(DiagnosticsProvider.Build(analysis).Diagnostics).Code);
        }
        [Fact]
        public void SharedLateConsumerBudgetDropsBothRulesAndCancellationEscapes()
        {
            string text = SharedShader().Replace("float f(int a);", "struct S {float field;};\nfloat f(int a);", StringComparison.Ordinal)
                .Replace("return f(1,2);", "S value; value.typo; return f(1,2);", StringComparison.Ordinal);
            var analysis = MissingFieldDiagnosticsTests.AnalyzeText(text);
            var milestones = new List<int>();
            var success = ConservativeSemanticDiagnostics.Find(analysis, CancellationToken.None, stagedArguments: (span, work) => milestones.Add(work));
            Assert.Single(success.MissingFields); Assert.Single(success.ArgumentCounts); Assert.Equal(2, milestones.Count);
            int staged = 0;
            var exhausted = ConservativeSemanticDiagnostics.Find(analysis, CancellationToken.None, milestones[1] - 1, (span, work) => staged++);
            Assert.Equal(1, staged); Assert.Empty(exhausted.MissingFields); Assert.Empty(exhausted.ArgumentCounts);
            using var cancellation = new CancellationTokenSource();
            Assert.Throws<OperationCanceledException>(() => ConservativeSemanticDiagnostics.Find(analysis, cancellation.Token,
                stagedArguments: (span, work) => cancellation.Cancel()));
        }
        [Fact]
        public void CandidateCapAccumulatesAcrossActualConsumers()
        {
            string declarations = string.Concat(Enumerable.Range(0, 65).Select(i => "float f(int a);\n"));
            var analysis = MissingFieldDiagnosticsTests.AnalyzeText(SharedShader().Replace("float f(int a);", declarations, StringComparison.Ordinal));
            int staged = 0;
            var result = ConservativeSemanticDiagnostics.Find(analysis, CancellationToken.None, stagedArguments: (span, work) => staged++);
            Assert.Equal(1, staged); Assert.Empty(result.ArgumentCounts);
        }
        [Fact]
        public void AggregateBudgetDiscardsFieldsAndStagedArgumentPrefixAndCancellationEscapes()
        {
            var analysis = Analyze("struct S {float field;};\nfloat f(int a);\nfloat use(S value){value.typo; f(1,2); return f(1,2);}");
            var milestones = new List<int>();
            var success = ConservativeSemanticDiagnostics.Find(analysis, CancellationToken.None, stagedArguments: (span, work) => milestones.Add(work));
            Assert.Single(success.MissingFields); Assert.Equal(2, success.ArgumentCounts.Count); Assert.Equal(2, milestones.Count);
            int staged = 0;
            var exhausted = ConservativeSemanticDiagnostics.Find(analysis, CancellationToken.None, milestones[1] - 1, (span, work) => staged++);
            Assert.Equal(1, staged); Assert.Empty(exhausted.MissingFields); Assert.Empty(exhausted.ArgumentCounts);
            using var cancellation = new CancellationTokenSource();
            Assert.Throws<OperationCanceledException>(() => ConservativeSemanticDiagnostics.Find(analysis, cancellation.Token,
                stagedArguments: (span, work) => cancellation.Cancel()));
            Assert.Throws<OperationCanceledException>(() => DiagnosticsProvider.Build(analysis, cancellation.Token));
        }
        [Fact]
        public void CandidateCapDiscardsWholeTransaction()
        {
            string declarations = string.Concat(Enumerable.Range(0, 129).Select(i => "float f(int a);\n"));
            Assert.Empty(ConservativeSemanticDiagnostics.Find(Analyze(declarations + "float use(){return f(1,2);}"), CancellationToken.None).ArgumentCounts);
        }
    }
}
