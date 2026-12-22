using System;
using System.IO;
using System.Linq;
using System.Threading;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.LanguageServer.Features;
using ShaderLab.Workspaces;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class MissingFieldDiagnosticsTests
    {
        internal static string Shader(string body) => "Shader \"T\" { SubShader { Pass {\nHLSLPROGRAM\n" + body + "\nENDHLSL\n} } }";
        private static DocumentAnalysis Analyze(string body) => AnalyzeText(Shader(body));
        internal static DocumentAnalysis AnalyzeText(string text)
        {
            string uri = new Uri(Path.Combine(Path.GetTempPath(), "missing-field.shader")).AbsoluteUri;
            var store = new DocumentStore(); store.Open(uri, "shaderlab", text, 1);
            var analysis = new DocumentAnalysis(store.Get(uri)!);
            EntryDependencies.Capture(analysis, new WorkspaceFileProvider(store), new IncludeConfiguration(Path.GetTempPath()), CancellationToken.None);
            return analysis;
        }
        [Fact]
        public void TypoUsesFullOriginalUtf16IdentifierAndFixClears()
        {
            const string body = "struct S {float field;};\nfloat use(S value){ /*😀*/ return value.fielx;}";
            var analysis = Analyze(body);
            var diagnostic = Assert.Single(DiagnosticsProvider.Build(analysis).Diagnostics);
            Assert.Equal("HlslMissingField", diagnostic.Code); Assert.Equal(1, diagnostic.Severity);
            Assert.Equal(3, diagnostic.Range.Start.Line);
            Assert.Equal(body.Split('\n')[1].IndexOf("fielx", StringComparison.Ordinal), diagnostic.Range.Start.Character);
            Assert.Equal(diagnostic.Range.Start.Character + 5, diagnostic.Range.End.Character);
            Assert.Empty(DiagnosticsProvider.Build(Analyze(body.Replace("fielx", "field", StringComparison.Ordinal))).Diagnostics);
        }
        [Theory]
        [InlineData("struct S {float field;};\nfloat use(S value){return value.field;}")]
        [InlineData("float use(Missing value){return value.typo;}")]
        [InlineData("struct S {float field;};\nMissing make(); float use(){return make().typo;}")]
        [InlineData("struct S {float field;};\n#define VALUE value\nfloat use(S value){return VALUE.typo;}")]
        [InlineData("struct S {float field;};\n#define TYPE S\nfloat use(TYPE value){return value.typo;}")]
        [InlineData("struct S {float field;};\nfloat use(S value){return value.typo")]
        [InlineData("struct S {float field;};\nfloat use(S value){return value.;}")]
        [InlineData("#if FEATURE\nstruct S {float other;};\n#endif\nfloat use(S value){return value.typo;}")]
        [InlineData("#if FEATURE\nstruct S {float typo;};\n#else\nstruct S {float other;};\n#endif\nfloat use(S value){return value.typo;}")]
        public void ValidUnknownMacroRecoveryAndCoverageGapsSuppress(string body)
        { Assert.DoesNotContain(DiagnosticsProvider.Build(Analyze(body)).Diagnostics, d => d.Code == "HlslMissingField"); }
        [Theory]
        [InlineData("#if FEATURE\nstruct S {float other;};\n#else\nstruct S {int other;};\n#endif\nfloat use(S value){return value.typo;}")]
        [InlineData("struct S {\n#if FEATURE\nfloat other;\n#else\nint another;\n#endif\n};\nfloat use(){S value; return value.typo;}")]
        public void FullyCoveredConditionalStructuresAndFieldsProveAbsence(string body)
        { Assert.Equal("HlslMissingField", Assert.Single(DiagnosticsProvider.Build(Analyze(body)).Diagnostics).Code); }
        [Fact]
        public void BudgetIsCumulativeAndCancellationEscapes()
        {
            var analysis = Analyze("struct S {float field;};\nfloat use(S value){return value.typo;}");
            Assert.Single(MissingFieldDiagnostics.Find(analysis, CancellationToken.None));
            Assert.Empty(MissingFieldDiagnostics.Find(analysis, CancellationToken.None, 10));
            using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
            Assert.Throws<OperationCanceledException>(() => DiagnosticsProvider.Build(analysis, cancellation.Token));
        }
        [Fact]
        public void SatUnknownNeverProvesCoverageOrAbsence()
        {
            string guard = string.Join(" && ", Enumerable.Range(0, 33).Select(i => "defined(F" + i + ")"));
            var analysis = Analyze("#if " + guard + "\nstruct S {float other;};\n#endif\nfloat use(S value){return value.typo;}");
            Assert.Empty(MissingFieldDiagnostics.Find(analysis, CancellationToken.None));
        }
        [Theory]
        [InlineData("#include \"definitely-missing-stage5d.hlsl\"\nstruct S {float field;};\nfloat use(S value){return value.typo;}")]
        [InlineData("struct S {float field;};\nS value; float use(){return value.typo;}")]
        [InlineData("struct S {float field;};\nfloat use(S value[2]){return value.typo;}")]
        public void DependenciesGlobalReceiversAndArraySlotsAreExcluded(string body)
        { Assert.Empty(MissingFieldDiagnostics.Find(Analyze(body), CancellationToken.None)); }
        [Theory]
        [InlineData("#define NAME field\nstruct S {float NAME;};\nfloat use(S value){return value.typo;}")]
        [InlineData("#define TYPE float\nstruct S {TYPE field;};\nfloat use(S value){return value.typo;}")]
        [InlineData("struct S {float field;};\nfloat use(S<float> value){return value.typo;}")]
        public void MemberOnlyMacrosAndGenericDeclaredTypesSuppress(string body)
        {
            var analysis = Analyze(body);
            Assert.Equal(ShaderLab.Preprocessing.GuardedAnalysisStatus.Accepted, Assert.Single(analysis.RoutedEntries).Analysis.Status);
            Assert.Empty(MissingFieldDiagnostics.Find(analysis, CancellationToken.None));
        }
        [Fact]
        public void MatchingMemberWithUnknownSatVetoesAbsence()
        {
            string guard = string.Join(" && ", Enumerable.Range(0, 33).Select(i => "defined(F" + i + ")"));
            var analysis = Analyze("struct S {\n#if " + guard + "\nfloat typo;\n#endif\nfloat field;};\nfloat use(S value){return value.typo;}");
            var route = Assert.Single(analysis.RoutedEntries);
            var member = Assert.Single(route.Analysis.Members, m => m.Symbol.Name == "typo");
            Assert.Null(route.Conditions.IsSatisfiable(member.Condition, maximumAtoms: 32));
            Assert.Empty(MissingFieldDiagnostics.Find(analysis, CancellationToken.None));
        }
        [Fact]
        public void LateCumulativeExhaustionDiscardsPreviouslyStagedDiagnostic()
        {
            string guard = "defined(A) && (defined(B) || defined(C))";
            string body = "struct S {float field;};\n" + string.Concat(Enumerable.Range(0, 4).Select(i =>
                "#if " + guard + "\nfloat use" + i + "(S value){return value.typo;}\n#endif\n"));
            var analysis = Analyze(body);
            var milestones = new System.Collections.Generic.List<int>();
            Assert.Equal(4, MissingFieldDiagnostics.Find(analysis, CancellationToken.None, staged: (span, work) => milestones.Add(work)).Count);
            Assert.Equal(4, milestones.Count);
            Assert.True(milestones[1] > milestones[0] + 20);
            int stagedBeforeFailure = 0;
            Assert.Empty(MissingFieldDiagnostics.Find(analysis, CancellationToken.None, milestones[1] - 1,
                (span, work) => stagedBeforeFailure++));
            Assert.Equal(1, stagedBeforeFailure);
        }
        [Fact]
        public void SuccessfulForeignIncludeProvenanceSuppresses()
        {
            string path = Path.Combine(Path.GetTempPath(), "stage5d-foreign-" + Guid.NewGuid().ToString("N") + ".hlsl");
            try
            {
                File.WriteAllText(path, "struct S {float field;};\n");
                var analysis = Analyze("#include \"" + Path.GetFileName(path) + "\"\nfloat use(S value){return value.typo;}");
                Assert.Equal(ShaderLab.Preprocessing.GuardedAnalysisStatus.Accepted, Assert.Single(analysis.RoutedEntries).Analysis.Status);
                Assert.Empty(MissingFieldDiagnostics.Find(analysis, CancellationToken.None));
            }
            finally { File.Delete(path); }
        }
        internal static string SharedShader(string second = "float b;") =>
            "Shader \"T\" {\nHLSLINCLUDE\nstruct S {float field;};\nfloat use(S value){return value.typo;}\nENDHLSL\nSubShader { Pass { HLSLPROGRAM\nfloat a;\nENDHLSL\n} Pass { HLSLPROGRAM\n" + second + "\nENDHLSL\n} } }";
        [Fact]
        public void ActualSharedConsumersAllBadPublishOneOriginalRangeAndMatchingFieldSuppresses()
        {
            string text = SharedShader(); var analysis = AnalyzeText(text);
            Assert.Equal(2, analysis.EntryPlans.Count); Assert.Equal(2, analysis.RoutedEntries.Count);
            Assert.All(analysis.EntryPlans, plan => Assert.Equal(2, plan.Segments.Count));
            var diagnostic = Assert.Single(DiagnosticsProvider.Build(analysis).Diagnostics);
            Assert.Equal("HlslMissingField", diagnostic.Code);
            Assert.Equal(3, diagnostic.Range.Start.Line);
            Assert.Equal("float use(S value){return value.".Length, diagnostic.Range.Start.Character);
            Assert.Equal(diagnostic.Range.Start.Character + 4, diagnostic.Range.End.Character);
            Assert.Empty(DiagnosticsProvider.Build(AnalyzeText(text.Replace("typo", "field", StringComparison.Ordinal))).Diagnostics);
        }
        [Theory]
        [InlineData("#if FEATURE\nstruct S {float typo;};\n#else\nstruct S {float field;};\n#endif")]
        [InlineData("#define TYPE S\nstruct S {float field;};")]
        public void SharedConditionalMatchingFieldOrMacroProvenanceVetoes(string declaration)
        {
            string text = SharedShader().Replace("struct S {float field;};", declaration, StringComparison.Ordinal);
            if (declaration.StartsWith("#define", StringComparison.Ordinal)) { text = text.Replace("use(S value)", "use(TYPE value)", StringComparison.Ordinal); }
            Assert.Empty(DiagnosticsProvider.Build(AnalyzeText(text)).Diagnostics);
        }
        [Fact]
        public void SharedEarlierCanonicalStructureCertifiesProgramLocalReceiver()
        {
            string text = SharedShader("float second(S value){return value.typo;}");
            Assert.Equal(2, DiagnosticsProvider.Build(AnalyzeText(text)).Diagnostics.Count);
            string conditional = text.Replace("struct S {float field;};",
                "#if FEATURE" + Environment.NewLine + "struct S {float field;};" + Environment.NewLine +
                "#else" + Environment.NewLine + "struct S {int field;};" + Environment.NewLine + "#endif", StringComparison.Ordinal);
            Assert.Equal(2, DiagnosticsProvider.Build(AnalyzeText(conditional)).Diagnostics.Count);
        }
        [Fact]
        public void ActualUnsupportedConsumerVetoesSharedProofAndRestorationRecovers()
        {
            var broken = AnalyzeText(SharedShader("struct Bad { Missing field; };"));
            Assert.Single(broken.RoutedEntries, r => r.Analysis.Status == ShaderLab.Preprocessing.GuardedAnalysisStatus.Accepted);
            Assert.Single(broken.RoutedEntries, r => r.Analysis.Status == ShaderLab.Preprocessing.GuardedAnalysisStatus.Unsupported);
            Assert.Empty(DiagnosticsProvider.Build(broken).Diagnostics);
            Assert.Single(DiagnosticsProvider.Build(AnalyzeText(SharedShader())).Diagnostics);
        }
        [Fact]
        public void SharedUnknownIdentitySuppressesAndAllBadRestores()
        {
            string text = SharedShader();
            Assert.Empty(DiagnosticsProvider.Build(AnalyzeText(text.Replace("use(S value)", "use(Missing value)", StringComparison.Ordinal))).Diagnostics);
            Assert.Single(DiagnosticsProvider.Build(AnalyzeText(text)).Diagnostics);
        }
        [Fact]
        public void UnrelatedUnsupportedProgramDoesNotVetoOwnedLiteralProgram()
        {
            string text = "Shader \"T\" { SubShader { Pass { HLSLPROGRAM\nstruct S {float field;}; float use(S value){return value.typo;}\nENDHLSL\n} Pass { HLSLPROGRAM\nstruct Bad {Missing field;};\nENDHLSL\n} } }";
            var analysis = AnalyzeText(text);
            Assert.Single(analysis.RoutedEntries, r => r.Analysis.Status == ShaderLab.Preprocessing.GuardedAnalysisStatus.Unsupported);
            Assert.Equal("HlslMissingField", Assert.Single(DiagnosticsProvider.Build(analysis).Diagnostics).Code);
        }
        [Fact]
        public void AggregateBudgetExhaustionDiscardsEarlierConsumerAndCancellationEscapes()
        {
            var analysis = AnalyzeText(SharedShader());
            var milestones = new System.Collections.Generic.List<int>();
            Assert.Single(MissingFieldDiagnostics.Find(analysis, CancellationToken.None, staged: (span, work) => milestones.Add(work)));
            Assert.Equal(2, milestones.Count);
            int staged = 0;
            Assert.Empty(MissingFieldDiagnostics.Find(analysis, CancellationToken.None, milestones[1] - 1, (span, work) => staged++));
            Assert.Equal(1, staged);
            using var cancellation = new CancellationTokenSource();
            Assert.Throws<OperationCanceledException>(() => MissingFieldDiagnostics.Find(analysis, cancellation.Token,
                staged: (span, work) => cancellation.Cancel()));
        }
    }
}
