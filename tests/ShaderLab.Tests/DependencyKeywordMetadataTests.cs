using System;
using System.IO;
using System.Linq;
using System.Threading;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.Preprocessing;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Text;
using ShaderLab.Workspaces;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class DependencyKeywordMetadataTests : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "dependency-metadata-" + Guid.NewGuid());
        private readonly DocumentStore store = new();
        public DependencyKeywordMetadataTests() { Directory.CreateDirectory(root); }
        public void Dispose() { Directory.Delete(root, true); }
        private IncludeConfiguration Config => new(root, analysisVariant: EditorAnalysisVariant.Editor);
        private string UriFor(string name) => new Uri(Path.Combine(root, name)).AbsoluteUri;
        private GuardedEntry Run(string text, CancellationToken token = default) => GuardedEntry.Build(HlslSource.FromDocument(new TextSnapshot(text, 1)), UriFor("main.hlsl"), new WorkspaceFileProvider(store), Config, token);
        [Theory]
        [InlineData("#define FETCH 1\n", true)]
        [InlineData("#undef FETCH\n", false)]
        public void HeaderMutationOwnsLaterHostGroupAndExactReferenceSets(string mutation, bool enabled)
        {
            File.WriteAllText(Path.Combine(root, "nested.hlsl"), "#pragma once\n" + mutation);
            File.WriteAllText(Path.Combine(root, "shared.hlsl"), "#ifndef SHARED\n#define SHARED\n#include \"nested.hlsl\"\n#endif\n");
            string text = "#define FETCH 1\n#include \"shared.hlsl\"\n#include \"shared.hlsl\"\n#ifdef FETCH\n#pragma multi_compile FEATURE\n#endif\nfloat helper(){return 1;} float use(){return helper();}\n";
            var entry = Run(text); Assert.Equal(GuardedAnalysisStatus.Accepted, entry.Preprocessing.Status);
            Assert.Equal(enabled, entry.EffectiveInitialMacros!.Any(s => s.Name == "FEATURE" && s.State == InitialMacroState.DefinedOne));
            var ordinary = PreprocessedEntry.Build(new[] { HlslSource.FromDocument(new TextSnapshot(text, 1)) }, UriFor("main.hlsl"), new WorkspaceFileProvider(store), Config);
            Assert.Empty(ordinary.Limitations); Assert.Single(ordinary.Candidates);
            store.Open(UriFor("main.hlsl"), "hlsl", text, 1);
            var provider = new WorkspaceFileProvider(store); var file = provider.Read(Path.Combine(root, "main.hlsl"))!;
            int definition = text.IndexOf("helper", StringComparison.Ordinal), use = text.LastIndexOf("helper", StringComparison.Ordinal);
            foreach (int anchor in new[] { definition, use })
            foreach (bool declaration in new[] { false, true })
            {
                var query = new CurrentDocumentReferences(file, new DocumentAnalysis(store.Get(file.Uri)!, default, true), provider, Config, anchor, declaration, default, onDemand: true);
                Assert.Equal(declaration ? new[] { definition, use } : new[] { use }, query.Result.References.Select(r => r.Span.Start).Order());
                Assert.All(query.Result.References, r => { Assert.Equal(file.Uri, r.Uri); Assert.Equal(6, r.Span.Length); });
            }
            Assert.True(entry.Snapshot.IsCurrent());
            File.WriteAllText(Path.Combine(root, "nested.hlsl"), mutation + " ");
            Assert.False(entry.Snapshot.IsCurrent());
        }
        [Fact]
        public void OverlayMacroStateAndFreshnessAreCaptured()
        {
            File.WriteAllText(Path.Combine(root, "shared.hlsl"), "#undef FETCH\n");
            store.Open(UriFor("shared.hlsl"), "hlsl", "#define FETCH 1\n", 1);
            var entry = Run("#include \"shared.hlsl\"\n#ifdef FETCH\n#pragma multi_compile FEATURE\n#endif\n");
            Assert.Equal(GuardedAnalysisStatus.Accepted, entry.Preprocessing.Status);
            Assert.Contains(entry.EffectiveInitialMacros!, s => s.Name == "FEATURE");
            store.Change(UriFor("shared.hlsl"), 2, new[] { new DocumentChange("#undef FETCH\n") });
            Assert.False(entry.Snapshot.IsCurrent());
        }
        [Fact]
        public void UnconditionalHostKeywordCanSelectEarlierDependencyTraversal()
        {
            File.WriteAllText(Path.Combine(root, "selected.hlsl"), "float helper(){return 1;}\n");
            var entry = Run("#ifdef FEATURE\n#include \"selected.hlsl\"\n#endif\n#pragma multi_compile FEATURE\nfloat use(){return helper();}\n");
            Assert.Equal(GuardedAnalysisStatus.Accepted, entry.Preprocessing.Status);
            Assert.Contains(entry.EffectiveInitialMacros!, s => s.Name == "FEATURE" && s.State == InitialMacroState.DefinedOne);
            Assert.True(entry.Snapshot.IsCurrent());
            File.WriteAllText(Path.Combine(root, "selected.hlsl"), "float helper(){return 2;}\n");
            Assert.False(entry.Snapshot.IsCurrent());
        }
        [Fact]
        public void SelectedSeedCannotChangeEarlierIncludeRouteOrInactiveGroup()
        {
            File.WriteAllText(Path.Combine(root, "a.hlsl"), "#define FETCH 1\n");
            var result = Run("#ifdef FEATURE\n#include \"a.hlsl\"\n#pragma multi_compile HIDDEN OTHER\n#endif\n#pragma multi_compile FEATURE\n").Preprocessing;
            Assert.Equal(GuardedAnalysisStatus.Unsupported, result.Status);
            Assert.Contains(result.Limitations, s => s.Contains("earlier conditional applicability"));
        }
        [Theory]
        [InlineData("#define OPTIONAL 1\n", "#ifdef OPTIONAL")]
        [InlineData("#undef OPTIONAL\n", "#ifdef OPTIONAL")]
        [InlineData("#define ALIAS 1\n#define OPTIONAL ALIAS\n", "#if OPTIONAL")]
        public void ConditionalBlankGroupsUseExactlyTheObservedSeedMap(string prefix, string guard)
        {
            File.WriteAllText(Path.Combine(root, "route.hlsl"), "#ifdef FIRST\n#define ROUTED 1\n#endif\n");
            string text = prefix + "#include \"route.hlsl\"\n#pragma multi_compile FIRST SECOND\n" + guard + "\n#pragma shader_feature _ C1 C2 C3\n#pragma multi_compile _ C4\n#endif\nfloat helper(){return 1;} float use(){return helper();}\n";
            var entry = Run(text);
            Assert.Equal(GuardedAnalysisStatus.Accepted, entry.Preprocessing.Status);
            Assert.Contains(entry.EffectiveInitialMacros!, s => s.Name == "FIRST" && s.State == InitialMacroState.DefinedOne);
            foreach (string name in new[] { "C1", "C2", "C3", "C4" })
            { Assert.Contains(entry.EffectiveInitialMacros!, s => s.Name == name && s.State == InitialMacroState.Undefined); }
            var ordinary = PreprocessedEntry.Build(new[] { HlslSource.FromDocument(new TextSnapshot(text, 1)) }, UriFor("main.hlsl"), new WorkspaceFileProvider(store), Config);
            Assert.Empty(ordinary.Limitations);
            Assert.True(entry.Snapshot.IsCurrent());
            File.WriteAllText(Path.Combine(root, "route.hlsl"), "#define ROUTED 2\n");
            Assert.False(entry.Snapshot.IsCurrent());
        }
        [Theory]
        [InlineData("{\"definedMacros\":{\"C1\":7}}", true)]
        [InlineData("{\"undefinedMacros\":[\"C1\"]}", true)]
        public void ConditionalNoopPreservesExactOverrideValues(string settings, bool accepted)
        {
            using var json = System.Text.Json.JsonDocument.Parse(settings);
            var config = new IncludeConfiguration(root, analysisVariant: EditorAnalysisVariant.Parse(json.RootElement));
            var entry = GuardedEntry.Build(HlslSource.FromDocument(new TextSnapshot("#define OPTIONAL 1\n#pragma multi_compile FIRST SECOND\n#ifdef OPTIONAL\n#pragma multi_compile _ C1 C2\n#endif\n", 1)), UriFor("main.hlsl"), new WorkspaceFileProvider(store), config);
            Assert.Equal(accepted ? GuardedAnalysisStatus.Accepted : GuardedAnalysisStatus.Unsupported, entry.Preprocessing.Status);
            var expected = config.Variant.Overrides.Single();
            Assert.Contains(entry.EffectiveInitialMacros!, s => s.Name == expected.Name && s.State == expected.State && s.Value == expected.Value);
        }
        [Fact]
        public void ConditionalSourceWriteOverridesNormalizedInitialAbsenceWithoutChangingSeedMap()
        {
            string text = "#pragma multi_compile FIRST SECOND\n#ifdef FIRST\n#define C1 7\n#pragma multi_compile _ C1\n#endif\n#if C1 == 7\nfloat sourceOwned;\n#endif\n";
            var entry = Run(text);
            Assert.Equal(GuardedAnalysisStatus.Accepted, entry.Preprocessing.Status);
            Assert.Contains(entry.EffectiveInitialMacros!, s => s.Name == "C1" && s.State == InitialMacroState.Undefined);
            Assert.Contains(entry.Preprocessing.Output.Fragments.SelectMany(f => f.Tokens), t => t.Text == "sourceOwned");
            var ordinary = PreprocessedEntry.Build(new[] { HlslSource.FromDocument(new TextSnapshot(text, 1)) }, UriFor("main.hlsl"), new WorkspaceFileProvider(store), Config);
            Assert.Empty(ordinary.Limitations);
            Assert.Contains(ordinary.Candidates.SelectMany(c => c.Tokens), t => t.Text == "sourceOwned");
        }
        [Fact]
        public void ConditionalNamedOverrideAndOverlappingDisabledAlternativesKeepEntireMapUnchanged()
        {
            using var json = System.Text.Json.JsonDocument.Parse("{\"definedMacros\":{\"C1\":7}}");
            var config = new IncludeConfiguration(root, analysisVariant: EditorAnalysisVariant.Parse(json.RootElement));
            string text = "#pragma multi_compile FIRST SECOND\n#ifdef FIRST\n#pragma multi_compile _ C1 C2\n#pragma multi_compile _ C2 C3\n#endif\n";
            var entry = GuardedEntry.Build(HlslSource.FromDocument(new TextSnapshot(text, 1)), UriFor("main.hlsl"), new WorkspaceFileProvider(store), config);
            Assert.Equal(GuardedAnalysisStatus.Accepted, entry.Preprocessing.Status);
            Assert.Contains(entry.EffectiveInitialMacros!, s => s.Name == "C1" && s.Value == 7);
        }
        [Theory]
        [InlineData("#ifndef C1\n#define C1\nfloat guarded;\n#endif\n")]
        [InlineData("#pragma once\n#ifndef C1\n#define C1\nfloat guarded;\n#endif\n")]
        public void AbsentConditionalAlternativeAndExplicitUndefinedHaveSameIncludeGuardBehavior(string header)
        {
            File.WriteAllText(Path.Combine(root, "guarded.hlsl"), header);
            string text = "#include \"guarded.hlsl\"\n#pragma multi_compile FIRST SECOND\n#ifdef FIRST\n#pragma multi_compile _ C1\n#endif\n";
            var entry = Run(text);
            Assert.Equal(GuardedAnalysisStatus.Accepted, entry.Preprocessing.Status);
            var source = new[] { HlslSource.FromDocument(new TextSnapshot(text, 1)) };
            var a = ProgramMetadataPreprocessor.Run(source, UriFor("main.hlsl"), new WorkspaceFileProvider(store), Config, new DependencySnapshot(new WorkspaceFileProvider(store)), Array.Empty<InitialMacroSeed>(), default);
            var b = ProgramMetadataPreprocessor.Run(source, UriFor("main.hlsl"), new WorkspaceFileProvider(store), Config, new DependencySnapshot(new WorkspaceFileProvider(store)), new[] { new InitialMacroSeed("C1", InitialMacroState.Undefined) }, default);
            Assert.Equal(a.Status, b.Status);
            Assert.Equal(a.Output.Fragments.SelectMany(f => f.Tokens).Select(t => t.Text), b.Output.Fragments.SelectMany(f => f.Tokens).Select(t => t.Text));
            Assert.Contains(a.Output.Fragments.SelectMany(f => f.Tokens), t => t.Text == "guarded");
            var ordinary = PreprocessedEntry.Build(source, UriFor("main.hlsl"), new WorkspaceFileProvider(store), Config);
            Assert.Empty(ordinary.Limitations);
            var ordinaryAbsent = PreprocessedEntry.Build(source, UriFor("main.hlsl"), new WorkspaceFileProvider(store), Config, initialMacros: Array.Empty<InitialMacroSeed>());
            var ordinaryUndefined = PreprocessedEntry.Build(source, UriFor("main.hlsl"), new WorkspaceFileProvider(store), Config, initialMacros: new[] { new InitialMacroSeed("C1", InitialMacroState.Undefined) });
            Assert.Equal(ordinaryAbsent.Candidates.SelectMany(c => c.Tokens).Select(t => t.Text), ordinaryUndefined.Candidates.SelectMany(c => c.Tokens).Select(t => t.Text));
        }
        [Theory]
        [InlineData("#pragma multi_compile FIRST SECOND\n#ifdef FIRST\n#pragma multi_compile _ FIRST\n#endif\n")]
        [InlineData("#ifdef FIRST\n#include \"missing.hlsl\"\n#endif\n#pragma multi_compile FIRST SECOND\n#ifdef FIRST\n#pragma multi_compile _ C1\n#endif\n")]
        [InlineData("#ifndef FIRST\n#error baseline\n#endif\n#pragma multi_compile FIRST SECOND\n#ifdef FIRST\n#pragma multi_compile _ C1\n#endif\n")]
        public void ConditionalNoopCannotEraseOverlapDependencyOrBaselineFailure(string text)
        { Assert.NotEqual(GuardedAnalysisStatus.Accepted, Run(text).Preprocessing.Status); }
        [Fact]
        public void ConditionalOverlappingSelectedOverridesCannotCertifyAChangedMap()
        {
            using var json = System.Text.Json.JsonDocument.Parse("{\"definedMacros\":{\"C1\":7,\"C2\":3}}");
            var config = new IncludeConfiguration(root, analysisVariant: EditorAnalysisVariant.Parse(json.RootElement));
            string text = "#pragma multi_compile FIRST SECOND\n#ifdef FIRST\n#pragma multi_compile _ C1 C3\n#pragma multi_compile _ C2 C1\n#endif\n";
            var entry = GuardedEntry.Build(HlslSource.FromDocument(new TextSnapshot(text, 1)), UriFor("main.hlsl"), new WorkspaceFileProvider(store), config);
            Assert.Equal(GuardedAnalysisStatus.Unsupported, entry.Preprocessing.Status);
        }
        [Fact]
        public void InactiveNonblankGroupPreventsNoopCertificate()
        {
            string text = "#ifdef FIRST\nfloat selected;\n#endif\n#pragma multi_compile FIRST SECOND\n#if 0\n#pragma multi_compile C1 C2\n#endif\n";
            var result = Run(text).Preprocessing;
            Assert.Equal(GuardedAnalysisStatus.Unsupported, result.Status);
            Assert.Contains(result.Limitations, s => s.Contains("earlier conditional applicability"));
        }
        [Fact]
        public void IndependentlySelectedDependenciesStillEnforceFailuresAndMetadataPolicy()
        {
            Assert.NotEqual(GuardedAnalysisStatus.Accepted, Run("#ifdef FEATURE\n#include \"missing.hlsl\"\n#endif\n#pragma multi_compile FEATURE OTHER\n").Preprocessing.Status);
            File.WriteAllText(Path.Combine(root, "selected.hlsl"), "#pragma multi_compile IMPORTED\n");
            Assert.Equal(GuardedAnalysisStatus.Accepted, Run("#ifdef FEATURE\n#include \"selected.hlsl\"\n#endif\n#pragma multi_compile FEATURE OTHER\n").Preprocessing.Status);
            Assert.Equal(GuardedAnalysisStatus.Unsupported, Run("#ifdef FEATURE\n#include_with_pragmas \"selected.hlsl\"\n#endif\n#pragma multi_compile FEATURE OTHER\n").Preprocessing.Status);
            using var json = System.Text.Json.JsonDocument.Parse("{\"definedMacros\":{\"OTHER\":1}}");
            var config = new IncludeConfiguration(root, analysisVariant: EditorAnalysisVariant.Parse(json.RootElement));
            var entry = GuardedEntry.Build(HlslSource.FromDocument(new TextSnapshot("#ifdef FEATURE\n#include \"missing.hlsl\"\n#endif\n#pragma multi_compile FEATURE OTHER\n", 1)), UriFor("main.hlsl"), new WorkspaceFileProvider(store), config);
            Assert.Equal(GuardedAnalysisStatus.Accepted, entry.Preprocessing.Status);
            Assert.Contains(entry.EffectiveInitialMacros!, s => s.Name == "OTHER" && s.State == InitialMacroState.DefinedOne);
        }
        [Theory]
        [InlineData("include_with_pragmas", true)]
        [InlineData("include", false)]
        public void IncludeMetadataPolicyIsExplicitAndTransitive(string directive, bool importsKeywords)
        {
            File.WriteAllText(Path.Combine(root, "shared.hlsl"), "#include \"nested.hlsl\"\n#define FETCH 1\n");
            File.WriteAllText(Path.Combine(root, "nested.hlsl"), "#pragma multi_compile HEADER_FEATURE\n");
            var entry = Run("#" + directive + " \"shared.hlsl\"\n#pragma multi_compile _ HOST\n");
            Assert.Equal(GuardedAnalysisStatus.Accepted, entry.Preprocessing.Status);
            if (importsKeywords) { Assert.Contains(entry.EffectiveInitialMacros!, s => s.Name == "HEADER_FEATURE" && s.State == InitialMacroState.DefinedOne); }
            else { Assert.DoesNotContain(entry.EffectiveInitialMacros!, s => s.Name == "HEADER_FEATURE"); }
        }

        [Theory]
        [InlineData("instancing_options renderinglayer")]
        [InlineData("instancing_options assumeuniformscaling nolightprobe")]
        [InlineData("rendertarget_format_hint float4")]
        [InlineData("never_use_dxc")]
        [InlineData("dynamic_branch_local_fragment _ URP17_BRANCH")]
        public void Urp17MetadataPragmasAreAccepted(string pragma)
        {
            var entry = Run("#pragma " + pragma + "\nfloat value;\n");
            Assert.Equal(GuardedAnalysisStatus.Accepted, entry.Preprocessing.Status);
        }

        [Fact]
        public void WarningDirectiveDoesNotRejectGuardedPreprocessing()
        {
            var entry = Run("#warning Deprecated shader path\nfloat value = 1.0;\n");
            Assert.Equal(GuardedAnalysisStatus.Accepted, entry.Preprocessing.Status);
        }

        [Fact]
        public void ConditionalPasteReExpandsIntroducedMacrosWithinBounds()
        {
            string source =
                "#define JOIN(a, b) a##b\n" +
                "#define SAMPLE_D3D11(t, s, uv) t.Sample(s, uv)\n" +
                "#define CALL_SAMPLE(api, t, s, uv) JOIN(SAMPLE_, api)(t, s, uv)\n" +
                "float4 test(Texture2D tex, SamplerState samp, float2 uv) { return CALL_SAMPLE(D3D11, tex, samp, uv); }\n";
            var entry = Run(source);
            Assert.Equal(GuardedAnalysisStatus.Accepted, entry.Preprocessing.Status);
            var expanded = GuardedExpansion.Expand(entry.Preprocessing.Output.Fragments.Single(), entry.Preprocessing.Macros, entry.Preprocessing.Conditions);
            Assert.Equal(GuardedAnalysisStatus.Accepted, expanded.Status);
            string joined = string.Join("", expanded.Alternatives.Single().Tokens.Select(t => t.Text));
            Assert.Contains("tex.Sample(samp,uv)", joined);

            // Exceeding the 4-round paste bound (using distinct paste macros to avoid hide-set suppression)
            // still fails closed as Unsupported.
            string deep =
                "#define P1(a, b) a##b\n" +
                "#define P2(a, b) a##b\n" +
                "#define P3(a, b) a##b\n" +
                "#define P4(a, b) a##b\n" +
                "#define P5(a, b) a##b\n" +
                "#define A1 P1(A, 2)\n" +
                "#define A2 P2(A, 3)\n" +
                "#define A3 P3(A, 4)\n" +
                "#define A4 P4(A, 5)\n" +
                "#define A5 P5(A, 6)\n" +
                "#define A6 42\n" +
                "int x = A1;\n";
            var deepEntry = Run(deep);
            Assert.Equal(GuardedAnalysisStatus.Accepted, deepEntry.Preprocessing.Status);
            var deepExpanded = GuardedExpansion.Expand(deepEntry.Preprocessing.Output.Fragments.Single(), deepEntry.Preprocessing.Macros, deepEntry.Preprocessing.Conditions);
            Assert.Equal(GuardedAnalysisStatus.Unsupported, deepExpanded.Status);
            Assert.Contains(deepExpanded.Limitations, s => s.Contains("Conditional paste introduces a macro"));
        }
        [Theory]
        [InlineData("fragmentoption ARB_precision_hint_nicest", true)]
        [InlineData("fragmentoption /*ok*/ ARB_precision_hint_nicest", true)]
        [InlineData("fragmentoption \\\nARB_precision_hint_nicest", true)]
        [InlineData("fragmentoption ARB_precision_hint_fastest", false)]
        [InlineData("fragmentoption ARB_precision_hint_nicest extra", false)]
        [InlineData("multi_compile_instancing02", false)]
        public void OnlyExactPrecisionHintIsAdmitted(string pragma, bool accepted)
        {
            Assert.Equal(accepted ? GuardedAnalysisStatus.Accepted : GuardedAnalysisStatus.Unsupported, Run("#pragma " + pragma + "\nfloat value;\n").Preprocessing.Status);
        }
        [Fact]
        public void ObservationWorkExhaustionIsAtomicAndSymbolicPolicyRemainsOpen()
        {
            File.WriteAllText(Path.Combine(root, "shared.hlsl"), string.Concat(Enumerable.Repeat("#define X 1\n", 9000)));
            var result = Run("#include \"shared.hlsl\"\n#pragma multi_compile _ FEATURE\n").Preprocessing;
            Assert.Equal(GuardedAnalysisStatus.BudgetExceeded, result.Status);
            Assert.Contains(result.Limitations, s => s.Contains("metadata budget") && s.Contains("events=") && s.Contains("pass=2"));
            var symbolic = GuardedEntry.Build(HlslSource.FromDocument(new TextSnapshot("#ifdef EXTERNAL\n#pragma multi_compile _ FEATURE\n#endif\n", 1)), UriFor("main.hlsl"),
                new WorkspaceFileProvider(store), new IncludeConfiguration(root, analysisVariant: EditorAnalysisVariant.Symbolic));
            Assert.Equal(GuardedAnalysisStatus.Accepted, symbolic.Preprocessing.Status);
        }
        [Fact]
        public void OrdinaryPragmaCompatibilityRemainsHistorical()
        {
            foreach (string pragma in new[] { "fragmentoption ARB_precision_hint_nicest", "multi_compile_instancing02" })
            {
                var ordinary = PreprocessedEntry.Build(new[] { HlslSource.FromDocument(new TextSnapshot("#pragma " + pragma + "\nfloat value;", 1)) }, UriFor("main.hlsl"),
                    new WorkspaceFileProvider(store), new IncludeConfiguration(root, analysisVariant: EditorAnalysisVariant.Symbolic));
                Assert.Empty(ordinary.Limitations);
            }
        }
        [Fact]
        public void BaselineCompilerErrorIsNotErasedByKeywordChoiceAndCancellationIsObserved()
        {
            Assert.Equal(GuardedAnalysisStatus.ConditionalFailure, Run("#ifndef FEATURE\n#error baseline\n#endif\n#pragma multi_compile FEATURE\n").Preprocessing.Status);
            using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
            Assert.Throws<OperationCanceledException>(() => Run("#pragma multi_compile _ FEATURE\n", cancellation.Token));
        }
    }
}
