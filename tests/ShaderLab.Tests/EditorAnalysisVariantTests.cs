using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.Preprocessing;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Text;
using ShaderLab.Workspaces;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class EditorAnalysisVariantTests : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "editor-variant-" + Guid.NewGuid());
        private readonly DocumentStore documents = new();
        public EditorAnalysisVariantTests() { Directory.CreateDirectory(root); }
        public void Dispose() { Directory.Delete(root, true); }
        private static EditorAnalysisVariant Parse(string json) { using var doc = JsonDocument.Parse(json); return EditorAnalysisVariant.Parse(doc.RootElement); }
        private GuardedPreprocessingResult Run(string source, EditorAnalysisVariant variant) => GuardedEntry.Build(HlslSource.FromDocument(new TextSnapshot(source, 1)), new Uri(Path.Combine(root, "test.hlsl")).AbsoluteUri, new WorkspaceFileProvider(documents), new IncludeConfiguration(root, analysisVariant: variant)).Preprocessing;
        [Theory]
        [InlineData("#define FETCH 1\n#ifdef FETCH\n#pragma multi_compile _ FEATURE\n#endif\n")]
        [InlineData("#define FETCH 1\n#if FETCH\n#pragma multi_compile _ FEATURE\n#else\n#pragma multi_compile SHADER_TARGET INVALID\n#endif\n")]
        [InlineData("#define FETCH 1\n#undef FETCH\n#ifdef FETCH\n#pragma multi_compile SHADER_TARGET INVALID\n#elif 1\n#pragma multi_compile _ FEATURE\n#endif\n")]
        public void SequentialConditionalKeywordMetadataIsAccepted(string prefix)
        {
            const string body = "float f(){return 1;} float g(){return f();}";
            var source = HlslSource.FromDocument(new TextSnapshot(prefix + body, 1));
            string uri = new Uri(Path.Combine(root, "conditional.hlsl")).AbsoluteUri;
            var provider = new WorkspaceFileProvider(documents);
            var config = new IncludeConfiguration(root, analysisVariant: EditorAnalysisVariant.Editor);
            Assert.Equal(GuardedAnalysisStatus.Accepted, GuardedEntry.Build(source, uri, provider, config).Preprocessing.Status);
            var ordinary = PreprocessedEntry.Build(new[] { source }, uri, provider, config);
            Assert.Empty(ordinary.Limitations); Assert.Single(ordinary.Candidates);
        }
        [Theory]
        [InlineData("#define ALIAS FEATURE\n#if ALIAS\n#pragma multi_compile OTHER EXTRA\n#endif\n#pragma multi_compile FEATURE\n")]
        [InlineData("#define A B\n#define B FEATURE\n#if A\n#pragma multi_compile OTHER EXTRA\n#endif\n#pragma multi_compile FEATURE\n")]
        public void LaterKeywordCannotChangeTransitiveEarlierObservation(string text)
        {
            var result = Run(text, EditorAnalysisVariant.Editor);
            Assert.Equal(GuardedAnalysisStatus.Unsupported, result.Status);
            Assert.Contains(result.Limitations, l => l.Contains("earlier conditional applicability"));
        }
        [Theory]
        [InlineData("#define FEATURE 1\n#pragma multi_compile _ FEATURE\n#ifdef FEATURE\n#pragma multi_compile _ SECOND\n#else\n#pragma multi_compile SHADER_TARGET BAD\n#endif\n")]
        [InlineData("#undef FEATURE\n#pragma multi_compile FEATURE\n#ifndef FEATURE\n#pragma multi_compile _ SECOND\n#else\n#pragma multi_compile SHADER_TARGET BAD\n#endif\n")]
        [InlineData("#define FETCH 1\n#if FETCH \\\n&& 1\n#pragma multi_compile _ \\\nFEATURE\n#endif\n")]
        [InlineData("#define FETCH 1\n#ifdef FETCH /* comment */\n#pragma multi_compile _ FEATURE\n#endif\n")]
        public void MetadataPreservesSourcePrecedenceAndLogicalDirectiveSplicing(string text)
        {
            Assert.Equal(GuardedAnalysisStatus.Accepted, Run(text + "float value;", EditorAnalysisVariant.Editor).Status);
        }
        [Fact]
        public void MetadataDirectiveBoundIsFinite()
        {
            Assert.Equal(GuardedAnalysisStatus.Unsupported, Run(string.Concat(Enumerable.Repeat("#define A 1\n", 4097)), EditorAnalysisVariant.Editor).Status);
        }
        [Fact]
        public void LaterKeywordSeedCannotInvalidateEarlierConditionalObservation()
        {
            var result = Run("#ifdef FEATURE\n#pragma multi_compile OTHER EXTRA\n#endif\n#pragma multi_compile FEATURE\n", EditorAnalysisVariant.Editor);
            Assert.Equal(GuardedAnalysisStatus.Unsupported, result.Status);
            Assert.Contains(result.Limitations, l => l.Contains("earlier conditional applicability"));
        }
        [Fact]
        public void DependencyMutationDoesNotProveConditionalKeywordApplicability()
        {
            var result = Run("#include \"missing.hlsl\"\n#ifdef FETCH\n#pragma multi_compile _ FEATURE\n#endif\n", EditorAnalysisVariant.Editor);
            Assert.Equal(GuardedAnalysisStatus.DependencyFailure, result.Status);
            Assert.NotEmpty(result.DependencyGaps);
        }
        [Fact]
        public void EditorBaseClosesInitialEnvironmentAndKeepsNonphysicalIdentity()
        {
            const string check = "#if defined(DOTS_INSTANCING_ON) || defined(PROCEDURAL_INSTANCING_ON)\n#error selected\n#endif\n";
            Assert.Equal(GuardedAnalysisStatus.Accepted, Run(check, EditorAnalysisVariant.Editor).Status);
            Assert.Equal(GuardedAnalysisStatus.ConditionalFailure, Run(check, EditorAnalysisVariant.Symbolic).Status);
            Assert.Equal(GuardedAnalysisStatus.Accepted, Run("#ifdef UNKNOWN_CUSTOM_SWITCH\n#error unknown\n#endif\n", EditorAnalysisVariant.Editor).Status);
            var selected = Parse("{\"definedMacros\":{\"DOTS_INSTANCING_ON\":1}}");
            var result = Run(check, selected);
            Assert.Equal(GuardedAnalysisStatus.ConditionalFailure, result.Status);
            Assert.False(Assert.Single(result.Macros.Get("DOTS_INSTANCING_ON")).Definition!.Name.HasPhysicalSource);
            Assert.Equal(GuardedAnalysisStatus.Accepted, Run("#undef DOTS_INSTANCING_ON\n" + check, selected).Status);
            Assert.Equal(GuardedAnalysisStatus.ConditionalFailure, Run("#define DOTS_INSTANCING_ON 1\n" + check, EditorAnalysisVariant.Editor).Status);
        }
        [Fact]
        public void ClosedAbsenceIsSequentialAcrossHeadersAndNumericReplacementGrammar()
        {
            File.WriteAllText(Path.Combine(root, "later.hlsl"), "#ifndef HEADER_GUARD\n#define HEADER_GUARD\n#define LATER 7\n#endif\n");
            const string source = "#if LATER\n#error forward\n#endif\n#include \"later.hlsl\"\n#include \"later.hlsl\"\n#if LATER != 7\n#error late\n#endif\n#undef LATER\n#if LATER || defined(LATER)\n#error undef\n#endif\n";
            Assert.Equal(GuardedAnalysisStatus.Accepted, Run(source, EditorAnalysisVariant.Editor).Status);
            Assert.Equal(GuardedAnalysisStatus.ConditionalFailure, Run(source, EditorAnalysisVariant.Symbolic).Status);
            Assert.Equal(GuardedAnalysisStatus.ConditionalFailure, Run("#define VALUE 0 || 45\n#if 0 && VALUE\n#error precedence\n#endif\n", EditorAnalysisVariant.Editor).Status);
            Assert.Equal(GuardedAnalysisStatus.ConditionalFailure, Run("#if 0 && EXTERNAL\n#error arbitrary replacement\n#endif\n", EditorAnalysisVariant.Symbolic).Status);
            Assert.Equal(GuardedAnalysisStatus.Accepted, Run("#if 0 && EXTERNAL\n#error absent\n#endif\n", EditorAnalysisVariant.Editor).Status);
            Assert.Equal(GuardedAnalysisStatus.ConditionalFailure, Run("#error real\n", EditorAnalysisVariant.Editor).Status);
        }
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void LegacyPolicyPrecedenceAndOrdinarySeedsAgree(bool legacy)
        {
            var source = HlslSource.FromDocument(new TextSnapshot("#if UNKNOWN\n#error absent\n#endif\n#if VALUE != 7\n#error seed\n#endif\nfloat kept;\n", 1));
            var configuration = new IncludeConfiguration(root, undefinedMacrosAreZero: legacy, analysisVariant: Parse("{\"definedMacros\":{\"VALUE\":7}}"));
            var provider = new WorkspaceFileProvider(documents);
            string uri = new Uri(Path.Combine(root, "test.hlsl")).AbsoluteUri;
            Assert.True(configuration.EffectiveUndefinedMacrosAreZero);
            Assert.Equal(GuardedAnalysisStatus.Accepted, GuardedEntry.Build(source, uri, provider, configuration).Preprocessing.Status);
            var ordinary = PreprocessedEntry.Build(new[] { source }, uri, provider, configuration);
            Assert.Empty(ordinary.Limitations);
            Assert.Single(ordinary.Candidates);
            Assert.Contains(ordinary.Tokens, t => t.Text == "kept");
            Assert.Equal(legacy, configuration.WithVariant(EditorAnalysisVariant.Symbolic).EffectiveUndefinedMacrosAreZero);
        }
        [Fact]
        public void OrdinaryClosedAbsenceExecutesHeadersGuardsRedefineAndUndefSequentially()
        {
            File.WriteAllText(Path.Combine(root, "later.hlsl"), "#ifndef HEADER_GUARD\n#define HEADER_GUARD\n#define LATER 7\nfloat once;\n#endif\n");
            const string text = "#if LATER\n#error forward\n#endif\n#include \"later.hlsl\"\n#define LATER 9\n#include \"later.hlsl\"\n#if LATER != 9\n#error redefine\n#endif\n#undef LATER\n#if LATER || defined(LATER)\n#error undef\n#endif\nfloat kept;\n";
            var result = PreprocessedEntry.Build(new[] { HlslSource.FromDocument(new TextSnapshot(text, 1)) }, new Uri(Path.Combine(root, "test.hlsl")).AbsoluteUri,
                new WorkspaceFileProvider(documents), new IncludeConfiguration(root, analysisVariant: EditorAnalysisVariant.Editor));
            Assert.Empty(result.Limitations);
            Assert.Single(result.Candidates);
            Assert.Single(result.Tokens, t => t.Text == "once");
            Assert.Contains(result.Tokens, t => t.Text == "kept");
        }
        [Fact]
        public void RoutedCompatibilityReceivesSourceInferredTarget()
        {
            var host = new TextSnapshot("#pragma target 4.5\n#if SHADER_TARGET != 45\n#error missing inferred target\n#endif\nfloat kept;\n", 1);
            var provider = new WorkspaceFileProvider(documents);
            var entry = new RoutedHlslEntry(new TextSpan(0, host.Length), new[] { HlslSource.FromDocument(host) }, new Uri(Path.Combine(root, "test.hlsl")).AbsoluteUri,
                provider, new IncludeConfiguration(root, analysisVariant: EditorAnalysisVariant.Editor), new DependencySnapshot(provider), host, default);
            Assert.Equal(GuardedAnalysisStatus.Accepted, entry.Preprocessing.Status);
            Assert.Equal("45", Assert.Single(Assert.Single(entry.Preprocessing.Macros.Get("SHADER_TARGET")).Definition!.Replacement).Text);
            Assert.Single(entry.Compatibility(default));
            Assert.True(entry.CompatibilityAttempted);
            Assert.Empty(entry.CompatibilityLimitations);
        }
        [Fact]
        public void BootstrapFailureDoesNotGuessTargetOrPruneModifierDependency()
        {
            File.WriteAllText(Path.Combine(root, "requirements.hlsl"), "#pragma require integers\n");
            var result = Run("#pragma target 3.0\n#if SHADER_TARGET < 30\n#error bootstrap\n#include \"requirements.hlsl\"\n#endif\n", EditorAnalysisVariant.Editor);
            Assert.Equal(GuardedAnalysisStatus.ConditionalFailure, result.Status);
            Assert.Empty(result.Macros.Get("SHADER_TARGET"));
            Assert.Equal(GuardedAnalysisStatus.Accepted, Run("#pragma target 3.0\n#if SHADER_TARGET != 30\n#error bootstrap\n#endif\n", EditorAnalysisVariant.Editor).Status);
        }
        [Theory]
        [InlineData("{\"definedMacros\":{\"A\":1},\"undefinedMacros\":[\"A\"]}")]
        [InlineData("{\"definedMacros\":{\"SHADER_API_D3D11\":1}}")]
        [InlineData("{\"mode\":\"guess\"}")]
        [InlineData("{\"undefinedMacros\":[null]}")]
        [InlineData("{\"undefinedMacros\":[1]}")]
        public void InvalidSettingsRejectAtomically(string json) { Assert.Throws<ArgumentException>(() => Parse(json)); }
        [Theory]
        [InlineData(0)]
        [InlineData(7)]
        public void KeywordNumericOverridePreservesValueAndSourcePrecedence(int value)
        {
            var variant = Parse("{\"definedMacros\":{\"FEATURE\":" + value + "}}");
            const string group = "#pragma multi_compile _ FEATURE\n";
            var result = Run(group + "#if !defined(FEATURE) || FEATURE != " + value + "\n#error wrong\n#endif\n", variant);
            Assert.Equal(GuardedAnalysisStatus.Accepted, result.Status);
            Assert.False(Assert.Single(result.Macros.Get("FEATURE")).Definition!.Name.HasPhysicalSource);
            Assert.Equal(GuardedAnalysisStatus.Accepted, Run(group + "#define FEATURE 3\n#if FEATURE != 3\n#error wrong\n#endif\n", variant).Status);
            Assert.Equal(GuardedAnalysisStatus.Accepted, Run(group + "#undef FEATURE\n#ifdef FEATURE\n#error wrong\n#endif\n", variant).Status);
        }
        [Theory]
        [InlineData("editor")]
        [InlineData("symbolic")]
        public void InactiveSourceDefinitionUsesModeInitialAbsence(string mode)
        {
            const string source = "#if defined(INPUT)\n#define DERIVED 1\n#endif\n#if defined(DERIVED)\n#error external derived remains possible\n#endif\n";
            var variant = Parse("{\"mode\":\"" + mode + "\",\"undefinedMacros\":[\"INPUT\"]}");
            var result = Run(source, variant);
            Assert.Equal(mode == "editor" ? GuardedAnalysisStatus.Accepted : GuardedAnalysisStatus.ConditionalFailure, result.Status);
            Assert.Empty(result.Macros.Get("DERIVED"));
            Assert.Same(result.Conditions.True, result.Macros.UnknownRegion("DERIVED"));
            Assert.Equal(GuardedAnalysisStatus.Accepted, Run(source, Parse("{\"mode\":\"" + mode + "\",\"undefinedMacros\":[\"INPUT\",\"DERIVED\"]}")).Status);
            Assert.Equal(GuardedAnalysisStatus.Accepted, Run("#undef DERIVED\n" + source, variant).Status);
        }
        [Fact]
        public void KeywordSelectionAndConflictRejectRatherThanCertify()
        {
            const string text = "#pragma multi_compile A B\n#if defined(B)\n#error B\n#endif\n";
            Assert.Equal(GuardedAnalysisStatus.Accepted, Run(text, EditorAnalysisVariant.Editor).Status);
            Assert.Equal(GuardedAnalysisStatus.ConditionalFailure, Run(text, Parse("{\"definedMacros\":{\"B\":1}}" )).Status);
            var conflict = Run(text, Parse("{\"definedMacros\":{\"A\":1,\"B\":1}}"));
            Assert.Equal(GuardedAnalysisStatus.Unsupported, conflict.Status);
            Assert.Contains("Conflicting selected editor keywords.", conflict.Limitations);
            Assert.False(conflict.HasDefinitionProjection);
            Assert.Equal(GuardedAnalysisStatus.Accepted, Run("#pragma shader_feature A\n#ifdef A\n#error selected\n#endif\n", EditorAnalysisVariant.Editor).Status);
        }
        [Fact]
        public void StrictFunctionReferencesWithUnityLikeDependencyAreExactAndPassIsolated()
        {
            string header = "#if defined(INSTANCING_ON)\n#define UNITY_INSTANCING_ENABLED\n#endif\n#if defined(UNITY_INSTANCING_ENABLED) && SHADER_TARGET < 30\n#error instancing target\n#endif\n#if defined(DOTS_INSTANCING_ON) && SHADER_TARGET < 45\n#error target\n#endif\n#if defined(PROCEDURAL_INSTANCING_ON) && !defined(UNITY_INSTANCING_PROCEDURAL_FUNC)\n#error function\n#endif\nfloat f(){return 1;}\n";
            File.WriteAllText(Path.Combine(root, "shared.hlsl"), header);
            string pass = "Pass { HLSLPROGRAM\n#pragma target 3.0\nfloat g(){return f();}\nENDHLSL\n}";
            string text = "Shader \"X\" { HLSLINCLUDE\n#include \"shared.hlsl\"\nENDHLSL\nSubShader {" + pass + pass + "}}";
            string uri = new Uri(Path.Combine(root, "main.shader")).AbsoluteUri;
            documents.Open(uri, "shaderlab", text, 1);
            var provider = new WorkspaceFileProvider(documents);
            CurrentDocumentReferences Query(EditorAnalysisVariant variant) => new CurrentDocumentReferences(provider.Read(new Uri(uri).LocalPath)!, new DocumentAnalysis(documents.Get(uri)!), provider, new IncludeConfiguration(root, analysisVariant: variant), text.IndexOf("f();", StringComparison.Ordinal), true, default);
            Assert.Equal(2, Query(EditorAnalysisVariant.Editor).Result.References.Count);
            var query = Query(Parse("{\"definedMacros\":{\"SHADER_TARGET\":30}}"));
            Assert.True(query.Result.References.Count > 0, string.Join(";", query.RejectionDetails.Items.Select(d => d.Reason)));
            var expected = new[] { (new Uri(Path.Combine(root, "shared.hlsl")).AbsoluteUri, header.IndexOf("f()", StringComparison.Ordinal), 1), (uri, text.IndexOf("f();", StringComparison.Ordinal), 1) };
            Assert.Equal(expected.OrderBy(x => x.Item1).ThenBy(x => x.Item2), query.Result.References.Select(r => (r.Uri, r.Span.Start, r.Span.Length)).OrderBy(x => x.Uri).ThenBy(x => x.Start));
            Assert.Equal(ReferenceQueryState.Partial, query.Result.State);
            Assert.Empty(Query(EditorAnalysisVariant.Symbolic).Result.References);
            Assert.Empty(Query(Parse("{\"definedMacros\":{\"PROCEDURAL_INSTANCING_ON\":1}}")).Result.References);
        }
    }
}
