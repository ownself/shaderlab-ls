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
    public sealed class ComposedEntryTests
    {
        [Theory]
        [InlineData("float value; float f(){return value;}", "value", 1)]
        [InlineData("float value; float f(float value){return value;}", "value", 1)]
        [InlineData("float f(float x); float f(int x){return f(1.0);}", "f(1.0)", 2)]
        [InlineData("#if FEATURE\nfloat choice;\n#else\nint choice;\n#endif\nfloat f(){return choice;}", "choice", 2)]
        public void GuardedDefinitionOriginsMatchLegacyOnBoundedInputs(string text, string use, int expectedCount)
        {
            string uri = "file:///main.hlsl"; var source = new ShaderLab.Text.TextSnapshot(text, 1);
            var store = new DocumentStore(); store.Open(uri, "hlsl", text, 1); var legacy = new DocumentAnalysis(store.Get(uri)!);
            var provider = new WorkspaceFileProvider(store); var snapshot = new DependencySnapshot(provider);
            var preprocessed = PreprocessedEntry.Build(new[] { ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(source) }, uri, provider, new IncludeConfiguration(Path.GetTempPath()), snapshot: snapshot);
            Assert.Empty(preprocessed.Limitations);
            foreach (var candidate in preprocessed.Candidates)
            { legacy.Composed.Add((new ShaderLab.Text.TextSpan(0, text.Length), ComposedHlsl.Create(candidate, snapshot, uri, source, CancellationToken.None))); }
            var guardedInput = ShaderLab.Preprocessing.GuardedPreprocessor.Process(ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(source), uri);
            var guarded = GuardedDeclarations.BuildStructural(guardedInput, snapshot, uri, source);
            Assert.Empty(guarded.Limitations);
            int offset = text.LastIndexOf(use, StringComparison.Ordinal);
            var expected = HlslFeatureProvider.Definitions(legacy, offset).Select(l => (l.Uri, l.Range.Start.Line, l.Range.Start.Character, l.Range.End.Line, l.Range.End.Character)).Distinct().OrderBy(p => p).ToArray();
            var actual = GuardedLookup.Resolve(guarded, guardedInput.Conditions, uri, offset).Select(c => c.Composition.Original(c.Symbol.Declaration)!.Value).Select(o => (o.Uri, o.Source.GetPosition(o.Span.Start).Line, o.Source.GetPosition(o.Span.Start).Character, o.Source.GetPosition(o.Span.End).Line, o.Source.GetPosition(o.Span.End).Character)).Distinct().OrderBy(p => p).ToArray();
            Assert.Equal(expectedCount, expected.Length); Assert.Equal(expectedCount, actual.Length);
            Assert.Equal(expected, actual);
        }
        [Fact]
        public void SharedIncludeQueriesUseConsumersWithoutLeakingFutureProgramDeclarations()
        {
            string text = "Shader \"T\" { HLSLINCLUDE\nfloat shared;\nfloat helper(){return shared + privateA;}\nENDHLSL\nSubShader { Pass { HLSLPROGRAM\nfloat privateA;\nENDHLSL\n} Pass { HLSLPROGRAM\nint privateA;\nENDHLSL\n} } }";
            string uri = new Uri(Path.Combine(Path.GetTempPath(), "shared-query.shader")).AbsoluteUri;
            var store = new DocumentStore(); store.Open(uri, "shaderlab", text, 1); var analysis = new DocumentAnalysis(store.Get(uri)!);
            EntryDependencies.Capture(analysis, new WorkspaceFileProvider(store), new IncludeConfiguration(Path.GetTempPath()), CancellationToken.None);
            Assert.Equal(2, analysis.RoutedEntries.Count);
            var definitions = HlslFeatureProvider.Definitions(analysis, text.IndexOf("shared +", StringComparison.Ordinal));
            Assert.Single(definitions); Assert.Equal(1, definitions[0].Range.Start.Line);
            Assert.Empty(HlslFeatureProvider.Definitions(analysis, text.IndexOf("privateA;", StringComparison.Ordinal)));
            var hover = HlslFeatureProvider.Hover(analysis, text.IndexOf("shared +", StringComparison.Ordinal));
            Assert.NotNull(hover); Assert.Contains("consuming Program", hover.Contents.Value);
            var completions = HlslFeatureProvider.Completion(analysis, text.IndexOf("shared +", StringComparison.Ordinal) + 3);
            Assert.Single(completions, c => c.Label == "shared");
            Assert.DoesNotContain(completions, c => c.Label == "privateA");
            Assert.All(analysis.RoutedEntries, e => Assert.False(e.CompatibilityAttempted));
        }
        [Fact]
        public void SharedQueryDoesNotPublishPartialResultsWhenOneConsumerIsUnsupported()
        {
            string text = "Shader \"T\" { HLSLINCLUDE\nfloat shared; float helper(){return shared;}\nENDHLSL\nSubShader { Pass { HLSLPROGRAM\nfloat a;\nENDHLSL\n} Pass { HLSLPROGRAM\nstruct S { Missing field; };\nENDHLSL\n} } }";
            string uri = new Uri(Path.Combine(Path.GetTempPath(), "shared-reject.shader")).AbsoluteUri;
            var store = new DocumentStore(); store.Open(uri, "shaderlab", text, 1); var analysis = new DocumentAnalysis(store.Get(uri)!);
            EntryDependencies.Capture(analysis, new WorkspaceFileProvider(store), new IncludeConfiguration(Path.GetTempPath()), CancellationToken.None);
            int offset = text.IndexOf("shared;}", StringComparison.Ordinal);
            Assert.Empty(HlslFeatureProvider.Definitions(analysis, offset)); Assert.Null(HlslFeatureProvider.Hover(analysis, offset));
            Assert.Empty(HlslFeatureProvider.Completion(analysis, offset + 3));
        }
        [Fact]
        public void SharedConditionalMemberPrefixCompletionKeepsBothTypesAndSuppressesComments()
        {
            string text = "Shader \"T\" { HLSLINCLUDE\nstruct S {\n#if FEATURE\nfloat field;\n#else\nint field;\n#endif\n};\nfloat helper(S input){ return input.field; }\n// input.field\nENDHLSL\nSubShader { Pass { HLSLPROGRAM\nfloat a;\nENDHLSL\n} Pass { HLSLPROGRAM\nfloat b;\nENDHLSL\n} } }";
            string uri = new Uri(Path.Combine(Path.GetTempPath(), "shared-member.shader")).AbsoluteUri;
            var store = new DocumentStore(); store.Open(uri, "shaderlab", text, 1); var analysis = new DocumentAnalysis(store.Get(uri)!);
            EntryDependencies.Capture(analysis, new WorkspaceFileProvider(store), new IncludeConfiguration(Path.GetTempPath()), CancellationToken.None);
            int offset = text.IndexOf("input.field;", StringComparison.Ordinal) + "input.fi".Length;
            var item = Assert.Single(HlslFeatureProvider.Completion(analysis, offset), c => c.Label == "field");
            Assert.Contains("float", item.Detail); Assert.Contains("int", item.Detail);
            Assert.Empty(HlslFeatureProvider.Completion(analysis, text.IndexOf("// input.field", StringComparison.Ordinal) + "// input.fi".Length));
            Assert.All(analysis.RoutedEntries, e => Assert.False(e.CompatibilityAttempted));
        }
        [Fact]
        public void SharedCompletionConsumerLimitIsAppliedAfterLexicalSuppression()
        {
            foreach (int count in new[] { 32, 33 })
            {
                string text = "Shader \"T\" { HLSLINCLUDE\nfloat shared; float helper(){return shared;}\n// shared\nENDHLSL\nSubShader {" + string.Concat(Enumerable.Repeat(" Pass { HLSLPROGRAM\nfloat a;\nENDHLSL\n}", count)) + " } }";
                string uri = new Uri(Path.Combine(Path.GetTempPath(), "shared-limit.shader")).AbsoluteUri;
                var store = new DocumentStore(); store.Open(uri, "shaderlab", text, 1); var analysis = new DocumentAnalysis(store.Get(uri)!);
                EntryDependencies.Capture(analysis, new WorkspaceFileProvider(store), new IncludeConfiguration(Path.GetTempPath()), CancellationToken.None);
                Assert.Equal(count, analysis.RoutedEntries.Count);
                Assert.Empty(HlslFeatureProvider.Completion(analysis, text.IndexOf("// shared", StringComparison.Ordinal) + 6));
                int offset = text.IndexOf("return shared", StringComparison.Ordinal) + "return sha".Length;
                if (count == 32) { Assert.Single(HlslFeatureProvider.Completion(analysis, offset), item => item.Label == "shared"); }
                else { Assert.Throws<GuardedQueryBudgetException>(() => HlslFeatureProvider.Completion(analysis, offset)); }
                Assert.All(analysis.RoutedEntries, e => Assert.False(e.CompatibilityAttempted));
            }
        }
        [Fact]
        public void SharedConsumerAnalysisBudgetRemainsTypedForAllFeatures()
        {
            string deep = string.Concat(Enumerable.Repeat("#if 1\n", 33)) + string.Concat(Enumerable.Repeat("#endif\n", 33));
            string text = "Shader \"T\" { HLSLINCLUDE\nfloat shared; float helper(){return shared;}\nENDHLSL\nSubShader { Pass { HLSLPROGRAM\n" + deep + "ENDHLSL\n} } }";
            string uri = new Uri(Path.Combine(Path.GetTempPath(), "shared-budget.shader")).AbsoluteUri;
            var store = new DocumentStore(); store.Open(uri, "shaderlab", text, 1); var analysis = new DocumentAnalysis(store.Get(uri)!);
            EntryDependencies.Capture(analysis, new WorkspaceFileProvider(store), new IncludeConfiguration(Path.GetTempPath()), CancellationToken.None);
            Assert.Equal(ShaderLab.Preprocessing.GuardedAnalysisStatus.BudgetExceeded, Assert.Single(analysis.RoutedEntries).Analysis.Status);
            int offset = text.IndexOf("return shared", StringComparison.Ordinal) + "return ".Length;
            Assert.Throws<GuardedQueryBudgetException>(() => HlslFeatureProvider.Definitions(analysis, offset));
            Assert.Throws<GuardedQueryBudgetException>(() => HlslFeatureProvider.Hover(analysis, offset));
            Assert.Throws<GuardedQueryBudgetException>(() => HlslFeatureProvider.Completion(analysis, offset + 3));
            Assert.False(Assert.Single(analysis.RoutedEntries).CompatibilityAttempted);
        }
        [Fact]
        public void SharedQueryExcludesDifferentFamilyAndSiblingSubShaderConsumers()
        {
            string text = "Shader \"T\" { SubShader { HLSLINCLUDE\nfloat shared; float helper(){return shared;}\nENDHLSL\nPass { HLSLPROGRAM\nfloat a;\nENDHLSL\n} Pass { CGPROGRAM\nstruct Bad { Missing field; };\nENDCG\n} } SubShader { Pass { HLSLPROGRAM\nstruct Other { Missing field; };\nENDHLSL\n} } }";
            string uri = new Uri(Path.Combine(Path.GetTempPath(), "shared-family.shader")).AbsoluteUri;
            var store = new DocumentStore(); store.Open(uri, "shaderlab", text, 1); var analysis = new DocumentAnalysis(store.Get(uri)!);
            EntryDependencies.Capture(analysis, new WorkspaceFileProvider(store), new IncludeConfiguration(Path.GetTempPath()), CancellationToken.None);
            Assert.Equal(3, analysis.RoutedEntries.Count);
            int offset = text.IndexOf("return shared", StringComparison.Ordinal) + "return ".Length;
            Assert.Single(HlslFeatureProvider.Definitions(analysis, offset));
            Assert.Single(HlslFeatureProvider.Completion(analysis, offset + 3), item => item.Label == "shared");
        }
        [Fact]
        public void SharedLexicalContextsSuppressCompletionWithoutCompatibility()
        {
            string text = "Shader \"T\" { HLSLINCLUDE\nfloat shared;\n#define LABEL shared\n// shared\n/* shared */\nfloat helper(){ return shared; }\nENDHLSL\nSubShader { Pass { HLSLPROGRAM\nfloat a;\nENDHLSL\n} Pass { HLSLPROGRAM\nfloat b;\nENDHLSL\n} } }";
            string uri = new Uri(Path.Combine(Path.GetTempPath(), "shared-lexical.shader")).AbsoluteUri;
            var store = new DocumentStore(); store.Open(uri, "shaderlab", text, 1); var analysis = new DocumentAnalysis(store.Get(uri)!);
            EntryDependencies.Capture(analysis, new WorkspaceFileProvider(store), new IncludeConfiguration(Path.GetTempPath()), CancellationToken.None);
            foreach (string marker in new[] { "#define LABEL shared", "// shared", "/* shared" })
            { Assert.Empty(HlslFeatureProvider.Completion(analysis, text.IndexOf(marker, StringComparison.Ordinal) + marker.Length - 2)); }
            Assert.All(analysis.RoutedEntries, e => Assert.False(e.CompatibilityAttempted));
        }
        [Fact]
        public void MissingMemberPayloadIsCompletionOnlyAndKeepsOriginalFieldProvenance()
        {
            string text = "struct S { float field; }; float global; float f(S input){return input.;}"; string uri = "file:///recover.hlsl";
            var source = new ShaderLab.Text.TextSnapshot(text, 1); var provider = new WorkspaceFileProvider(new DocumentStore());
            var guarded = GuardedEntry.Build(ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(source), uri, provider, new IncludeConfiguration(Path.GetTempPath()), CancellationToken.None);
            var entry = GuardedDeclarations.BuildStructural(guarded.Preprocessing, guarded.Snapshot, uri, source);
            Assert.Equal(ShaderLab.Preprocessing.GuardedAnalysisStatus.Unsupported, entry.Status); Assert.Empty(entry.Declarations); Assert.Empty(entry.Regions);
            var data = Assert.IsType<MissingMemberCompletionData>(entry.MissingMemberCompletion);
            Assert.Single(data.Composition.Semantics.Parse.Diagnostics);
            var exhausted = GuardedDeclarations.BuildStructuralCore(guarded.Preprocessing, guarded.Snapshot, uri, source, CancellationToken.None, 1000, 1);
            Assert.Equal(ShaderLab.Preprocessing.GuardedAnalysisStatus.BudgetExceeded, exhausted.Status);
            Assert.Empty(exhausted.Declarations); Assert.Empty(exhausted.Regions); Assert.Empty(exhausted.Members); Assert.Null(exhausted.MissingMemberCompletion);
            Assert.Contains(exhausted.Limitations, item => item.Contains("Missing-member classification work budget", StringComparison.Ordinal));
            Assert.Null(entry.IncompleteSignature);
            int signatureTicks = 0;
            var region = Assert.Single(data.Declarations.Regions, r => ReferenceEquals(r.Composition, data.Composition));
            Assert.Null(IncompleteSignatureRecovery.Find(region, data.Declarations.Regions, () => signatureTicks++));
            Assert.Equal(0, signatureTicks);
            int offset = text.IndexOf("input.;", StringComparison.Ordinal) + "input.".Length;
            var result = GuardedLookup.CompleteMissingMember(data, guarded.Preprocessing.Conditions, uri, offset, CancellationToken.None);
            Assert.Equal(GuardedQueryStatus.Resolved, result.Status); var field = Assert.Single(result.Candidates);
            Assert.Equal("field", field.Symbol.Name); Assert.Equal(text.IndexOf("field", StringComparison.Ordinal), field.Composition.Original(field.Symbol.Declaration)!.Value.Span.Start);
            Assert.Equal(GuardedQueryStatus.UnsupportedContext, GuardedLookup.Query(entry, guarded.Preprocessing.Conditions, uri, offset).Status);
            Assert.Equal(GuardedQueryStatus.UnsupportedContext, GuardedLookup.CompleteMissingMember(data, guarded.Preprocessing.Conditions, uri, offset - 1, CancellationToken.None).Status);
        }
        [Theory]
        [InlineData("float global; float f(){return 1;}", "Accepted")]
        [InlineData("float global; float f(){return missing.;}", "BudgetExceeded")]
        [InlineData("float global; float f(){return 1 + ;}", "Unsupported")]
        [InlineData("float global; float f(){return target(1,);}", "Accepted")]
        [InlineData("float global; float f(){return target(,);}", "Unsupported")]
        public void OptionalSignatureClassificationDoesNotReplaceOrdinaryBudgetOutcomes(string text, string status)
        {
            const string uri = "file:///signature-optional-budget.hlsl";
            var source = new ShaderLab.Text.TextSnapshot(text, 1);
            var guarded = GuardedEntry.Build(ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(source), uri,
                new WorkspaceFileProvider(new DocumentStore()), new IncludeConfiguration(Path.GetTempPath()), CancellationToken.None);
            var entry = GuardedDeclarations.BuildStructuralCore(guarded.Preprocessing, guarded.Snapshot, uri, source, CancellationToken.None, 1000, 1);
            Assert.Equal(status, entry.Status.ToString());
            Assert.Null(entry.IncompleteSignature);
            if (status == "BudgetExceeded")
            { Assert.Contains(entry.Limitations, item => item.Contains("Missing-member classification work budget", StringComparison.Ordinal)); }
            else if (status == "Accepted") { Assert.NotEmpty(entry.Regions); }
            else
            {
                Assert.Contains(entry.Limitations, item => item.StartsWith("Expanded structural declaration failed completeness validation:", StringComparison.Ordinal));
                var detail = Assert.Single(entry.RejectionDetails);
                Assert.Equal("structuralCompleteness", detail.Stage);
                Assert.Contains("cause=noSupportedRecovery", detail.Reason);
                Assert.Contains("code=", detail.Reason); Assert.Contains("region=", detail.Reason);
                Assert.DoesNotContain(text, detail.Reason);
            }
        }
        [Theory]
        [InlineData(false, false)]
        [InlineData(true, false)]
        [InlineData(false, true)]
        [InlineData(true, true)]
        public void OptionalSignatureAmbiguityPreservesOrdinaryAndMissingMemberContexts(bool reverse, bool member)
        {
            string first = "float use1(){return target(1,);}";
            string second = member ? "float use2(S input){return input.;}" : "float use2(){return target(2,);}";
            string text = "struct S {float field;}; float target(int a,int b); " + (reverse ? second + first : first + second);
            string baseline = text.Replace("target(1,)", "target(1,2)", StringComparison.Ordinal).Replace("target(2,)", "target(2,2)", StringComparison.Ordinal);
            DocumentAnalysis Capture(string content)
            {
                string uri = new Uri(Path.Combine(Path.GetTempPath(), "optional-signature-isolation.hlsl")).AbsoluteUri;
                var store = new DocumentStore(); store.Open(uri, "hlsl", content, 1);
                var result = new DocumentAnalysis(store.Get(uri)!);
                EntryDependencies.Capture(result, new WorkspaceFileProvider(store), new IncludeConfiguration(Path.GetTempPath()), CancellationToken.None);
                return result;
            }
            var analysis = Capture(text); var route = Assert.Single(analysis.RoutedEntries);
            var expected = Assert.Single(Capture(baseline).RoutedEntries);
            var entry = route.Analysis;
            Assert.Equal(expected.Analysis.Status, entry.Status);
            Assert.Equal(expected.Analysis.Limitations, entry.Limitations);
            Assert.Equal(expected.CompatibilityAttempted, route.CompatibilityAttempted);
            Assert.Equal(expected.CompatibilityLimitations, route.CompatibilityLimitations);
            Assert.Null(entry.IncompleteSignature);
            Assert.Equal(expected.Analysis.Declarations.Select(d => d.Symbol.Name), entry.Declarations.Select(d => d.Symbol.Name));
            Assert.Equal(expected.Analysis.Regions.Count, entry.Regions.Count);
            if (member)
            {
                Assert.Equal(ShaderLab.Preprocessing.GuardedAnalysisStatus.Unsupported, entry.Status);
                Assert.Empty(entry.Declarations); Assert.Empty(entry.Regions);
                var data = Assert.IsType<MissingMemberCompletionData>(entry.MissingMemberCompletion);
                var original = Assert.IsType<MissingMemberCompletionData>(expected.Analysis.MissingMemberCompletion);
                Assert.Equal(original.Declarations.Declarations.Select(d => d.Symbol.Name), data.Declarations.Declarations.Select(d => d.Symbol.Name));
                Assert.Equal(original.Declarations.Regions.Count, data.Declarations.Regions.Count);
                Assert.Single(data.Composition.Semantics.Parse.Diagnostics);
                Assert.False(route.CompatibilityAttempted);
                int offset = text.IndexOf("input.;", StringComparison.Ordinal) + "input.".Length;
                var completion = GuardedLookup.CompleteMissingMember(data, route.Conditions, analysis.Document.Uri, offset, CancellationToken.None);
                var field = Assert.Single(completion.Candidates);
                Assert.Equal("field", field.Symbol.Name);
                Assert.Equal(text.IndexOf("field", StringComparison.Ordinal), field.Composition.Original(field.Symbol.Declaration)!.Value.Span.Start);
                Assert.Single(HlslFeatureProvider.Completion(analysis, offset), item => item.Label == "field");
            }
            else
            {
                Assert.Equal(ShaderLab.Preprocessing.GuardedAnalysisStatus.Accepted, entry.Status);
                Assert.NotEmpty(entry.Declarations); Assert.NotEmpty(entry.Regions);
                Assert.Null(entry.MissingMemberCompletion); Assert.False(route.CompatibilityAttempted);
            }
        }
        [Fact]
        public void ExhaustionAfterStagingDiagnosticEmptySiteStillRejectsOrdinaryContexts()
        {
            const string text = "float use1(){return target(,);} float use2(){return 1;}";
            const string uri = "file:///staged-signature-budget.hlsl";
            var source = new ShaderLab.Text.TextSnapshot(text, 1);
            var guarded = GuardedEntry.Build(ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(source), uri,
                new WorkspaceFileProvider(new DocumentStore()), new IncludeConfiguration(Path.GetTempPath()), CancellationToken.None);
            var full = GuardedDeclarations.BuildStructural(guarded.Preprocessing, guarded.Snapshot, uri, source);
            var staged = Assert.IsType<IncompleteSignatureData>(full.IncompleteSignature);
            int work = 0;
            Assert.NotNull(IncompleteSignatureRecovery.Find(staged.Region, staged.Regions, () => work++));
            var limited = GuardedDeclarations.BuildStructuralCore(guarded.Preprocessing, guarded.Snapshot, uri, source, CancellationToken.None, 1000, work);
            Assert.Equal(ShaderLab.Preprocessing.GuardedAnalysisStatus.Unsupported, limited.Status);
            Assert.Empty(limited.Declarations); Assert.Empty(limited.Regions);
            Assert.Null(limited.IncompleteSignature); Assert.Null(limited.MissingMemberCompletion);
            Assert.Contains("Expanded structural declaration failed completeness validation.", limited.Limitations);
        }
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void DiagnosticEmptySiteCannotCoexistWithMissingMemberRecovery(bool reverse)
        {
            string empty = "float use1(){return target(,);}";
            string member = "float use2(S input){return input.;}";
            string text = "struct S {float field;}; float target(int a,int b); " + (reverse ? member + empty : empty + member);
            const string uri = "file:///diagnostic-signature-isolation.hlsl";
            var source = new ShaderLab.Text.TextSnapshot(text, 1);
            var guarded = GuardedEntry.Build(ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(source), uri,
                new WorkspaceFileProvider(new DocumentStore()), new IncludeConfiguration(Path.GetTempPath()), CancellationToken.None);
            var entry = GuardedDeclarations.BuildStructural(guarded.Preprocessing, guarded.Snapshot, uri, source);
            Assert.Equal(ShaderLab.Preprocessing.GuardedAnalysisStatus.Unsupported, entry.Status);
            Assert.Empty(entry.Declarations); Assert.Empty(entry.Regions);
            Assert.Null(entry.IncompleteSignature); Assert.Null(entry.MissingMemberCompletion);
        }
        [Fact]
        public void MissingMemberRecoveryRejectsMacroDotAndUnknownCoverage()
        {
            string predicate = string.Join(" || ", Enumerable.Range(0, 33).Select(i => "defined(F" + i + ")"));
            foreach (string text in new[]
            {
                "#define ID(x) x\nstruct S {float field;}; float f(S input){return input ID(.);}",
                "struct S {float field;};\n#if " + predicate + "\nS input;\n#endif\nfloat f(){return input.;}",
                "#if " + predicate + "\nstruct S {float field;};\n#endif\nS input; float f(){return input.;}"
            })
            {
                string uri = "file:///rejected-origin.hlsl"; var store = new DocumentStore(); store.Open(uri, "hlsl", text, 1); var analysis = new DocumentAnalysis(store.Get(uri)!);
                EntryDependencies.Capture(analysis, new WorkspaceFileProvider(store), new IncludeConfiguration(Path.GetTempPath()), CancellationToken.None);
                var routed = Assert.Single(analysis.RoutedEntries); var data = Assert.IsType<MissingMemberCompletionData>(routed.Analysis.MissingMemberCompletion);
                if (text.Contains("ID(.)", StringComparison.Ordinal))
                {
                    var mapped = Assert.Single(data.Composition.Map, item => item.Span.Equals(((ShaderLab.Syntax.Hlsl.HlslToken)data.Site.Elements[1]).Span));
                    Assert.Equal(".", mapped.Origin.Text); Assert.Equal(uri, mapped.Origin.Uri);
                    Assert.Equal(text.IndexOf("ID(.)", StringComparison.Ordinal) + 3, mapped.Origin.Span.Start); Assert.Equal(1, mapped.Origin.Span.Length);
                    Assert.Single(mapped.Origin.SourceParts); Assert.NotEmpty(mapped.Origin.Origins);
                }
                else
                {
                    var declaration = Assert.Single(data.Declarations.Declarations, d => d.Symbol.Name == (text.StartsWith("struct", StringComparison.Ordinal) ? "input" : "S"));
                    Assert.Null(routed.Conditions.IsSatisfiable(routed.Conditions.Not(declaration.Condition), CancellationToken.None, 32));
                }
                int offset = text.IndexOf(text.Contains("ID(.)", StringComparison.Ordinal) ? "ID(.)" : "input.;", StringComparison.Ordinal) + (text.Contains("ID(.)", StringComparison.Ordinal) ? 4 : 6);
                var result = GuardedLookup.CompleteMissingMember(data, routed.Conditions, uri, offset, CancellationToken.None);
                Assert.Equal(GuardedQueryStatus.UnsupportedContext, result.Status); Assert.Empty(result.Candidates);
                Assert.Empty(HlslFeatureProvider.Completion(analysis, offset)); Assert.False(routed.CompatibilityAttempted);
            }
        }
        [Fact]
        public void MissingMemberRecoveryRoutesStandaloneProgramAndSharedCompletionWithoutCompatibility()
        {
            string code = "struct S {float field;}; float global; float f(S input){return input.;}";
            foreach (string text in new[] { code, "Shader \"T\" { SubShader { Pass { HLSLPROGRAM\n" + code + "\nENDHLSL\n} } }", "Shader \"T\" { HLSLINCLUDE\n" + code + "\nENDHLSL\nSubShader { Pass { HLSLPROGRAM\nfloat a;\nENDHLSL\n} Pass { HLSLPROGRAM\nfloat b;\nENDHLSL\n} } }" })
            {
                bool shader = text.StartsWith("Shader", StringComparison.Ordinal); string uri = new Uri(Path.Combine(Path.GetTempPath(), shader ? "recover.shader" : "recover.hlsl")).AbsoluteUri;
                var store = new DocumentStore(); store.Open(uri, shader ? "shaderlab" : "hlsl", text, 1); var analysis = new DocumentAnalysis(store.Get(uri)!);
                EntryDependencies.Capture(analysis, new WorkspaceFileProvider(store), new IncludeConfiguration(Path.GetTempPath()), CancellationToken.None);
                int offset = text.IndexOf("input.;", StringComparison.Ordinal) + "input.".Length;
                var items = HlslFeatureProvider.Completion(analysis, offset); var field = Assert.Single(items); Assert.Equal("field", field.Label); Assert.Equal(5, field.Kind);
                Assert.All(analysis.RoutedEntries, route => { Assert.Equal(ShaderLab.Preprocessing.GuardedAnalysisStatus.Unsupported, route.Analysis.Status); Assert.False(route.CompatibilityAttempted); });
                Assert.Empty(HlslFeatureProvider.Definitions(analysis, offset));
                if (shader && text.Contains("HLSLINCLUDE", StringComparison.Ordinal)) { Assert.Empty(HlslFeatureProvider.Completion(analysis, offset - 1)); }
            }
        }
        [Fact]
        public void MissingMemberRoutePreservesExplicitCompatibilityForOtherQueries()
        {
            string text = "struct S {float field;}; float global; float f(S input){ global; return input.;}"; string uri = "file:///recover-other.hlsl";
            var store = new DocumentStore(); store.Open(uri, "hlsl", text, 1); var analysis = new DocumentAnalysis(store.Get(uri)!);
            EntryDependencies.Capture(analysis, new WorkspaceFileProvider(store), new IncludeConfiguration(Path.GetTempPath()), CancellationToken.None);
            var route = Assert.Single(analysis.RoutedEntries); Assert.False(route.CompatibilityAttempted);
            int use = text.IndexOf(" global; return", StringComparison.Ordinal) + 1;
            Assert.Single(HlslFeatureProvider.Definitions(analysis, use)); Assert.True(route.CompatibilityAttempted);
            Assert.Contains(HlslFeatureProvider.Completion(analysis, use + 3), item => item.Label == "global");
            Assert.NotNull(HlslFeatureProvider.Hover(analysis, use));
        }
        [Fact]
        public void MissingMemberRouteDoesNotInterceptUnrelatedExistingMemberStart()
        {
            string text = "struct S {float field;}; float good(S value){return value.field;} float broken(S input){return input.;}";
            string uri = "file:///two-members.hlsl"; var store = new DocumentStore(); store.Open(uri, "hlsl", text, 1); var analysis = new DocumentAnalysis(store.Get(uri)!);
            EntryDependencies.Capture(analysis, new WorkspaceFileProvider(store), new IncludeConfiguration(Path.GetTempPath()), CancellationToken.None);
            var route = Assert.Single(analysis.RoutedEntries); Assert.False(route.CompatibilityAttempted);
            var recovered = HlslFeatureProvider.Completion(analysis, text.IndexOf("input.;", StringComparison.Ordinal) + "input.".Length);
            Assert.Single(recovered, item => item.Label == "field"); Assert.False(route.CompatibilityAttempted);
            var existing = HlslFeatureProvider.Completion(analysis, text.IndexOf("value.field", StringComparison.Ordinal) + "value.".Length);
            Assert.Contains(existing, item => item.Label == "field"); Assert.True(route.CompatibilityAttempted);
        }
        [Fact]
        public void MissingMemberRecoveryDoesNotPublishMixedReceiverAlternativesOrPartialSharedAnswers()
        {
            foreach (bool reverse in new[] { false, true })
            {
                string text = "struct S {float field;};\n#if FEATURE\n#define R " + (reverse ? "make()" : "input") + "\n#else\n#define R " + (reverse ? "input" : "make()") + "\n#endif\nfloat f(S input){return R.;}";
                string uri = "file:///mixed-recovery.hlsl"; var source = new ShaderLab.Text.TextSnapshot(text, 1); var provider = new WorkspaceFileProvider(new DocumentStore());
                var guarded = GuardedEntry.Build(ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(source), uri, provider, new IncludeConfiguration(Path.GetTempPath()), CancellationToken.None);
                var entry = GuardedDeclarations.BuildStructural(guarded.Preprocessing, guarded.Snapshot, uri, source);
                Assert.Equal(ShaderLab.Preprocessing.GuardedAnalysisStatus.Accepted, guarded.Preprocessing.Status);
                Assert.Equal(ShaderLab.Preprocessing.GuardedAnalysisStatus.Unsupported, entry.Status);
                Assert.Null(entry.MissingMemberCompletion); Assert.Empty(entry.Declarations);
            }
            string shared = "Shader \"T\" { HLSLINCLUDE\nstruct S {float field;}; float f(S input){return input.;}\nENDHLSL\nSubShader { Pass { HLSLPROGRAM\nfloat a;\nENDHLSL\n} Pass { HLSLPROGRAM\nstruct Bad {Missing member;};\nENDHLSL\n} } }";
            string sharedUri = new Uri(Path.Combine(Path.GetTempPath(), "partial-recovery.shader")).AbsoluteUri;
            var store = new DocumentStore(); store.Open(sharedUri, "shaderlab", shared, 1); var analysis = new DocumentAnalysis(store.Get(sharedUri)!);
            EntryDependencies.Capture(analysis, new WorkspaceFileProvider(store), new IncludeConfiguration(Path.GetTempPath()), CancellationToken.None);
            Assert.Equal(2, analysis.RoutedEntries.Count); Assert.NotNull(analysis.RoutedEntries[0].Analysis.MissingMemberCompletion); Assert.Null(analysis.RoutedEntries[1].Analysis.MissingMemberCompletion);
            Assert.Empty(HlslFeatureProvider.Completion(analysis, shared.IndexOf("input.;", StringComparison.Ordinal) + "input.".Length));
            Assert.False(analysis.RoutedEntries[0].CompatibilityAttempted);
        }
        [Fact]
        public void RecoveryCompleteRecoveryReanalysisDoesNotRetainAcceptedAttachments()
        {
            string uri = "file:///recovery-versions.hlsl"; string missing = "struct S {float field;}; float f(S input){return input.;}";
            var store = new DocumentStore(); store.Open(uri, "hlsl", missing, 1); var cache = new DocumentAnalysisStore();
            var first = cache.GetOrAnalyze(store.Get(uri)!, CancellationToken.None);
            EntryDependencies.Capture(first, new WorkspaceFileProvider(store), new IncludeConfiguration(Path.GetTempPath()), CancellationToken.None);
            Assert.NotNull(Assert.Single(first.RoutedEntries).Analysis.MissingMemberCompletion); Assert.Null(first.Guarded);
            store.Change(uri, 2, new[] { new DocumentChange(missing.Replace("input.;", "input.field;", StringComparison.Ordinal)) });
            var complete = cache.GetOrAnalyze(store.Get(uri)!, CancellationToken.None);
            EntryDependencies.Capture(complete, new WorkspaceFileProvider(store), new IncludeConfiguration(Path.GetTempPath()), CancellationToken.None);
            Assert.NotSame(first, complete); Assert.NotNull(complete.Guarded); Assert.Null(Assert.Single(complete.RoutedEntries).Analysis.MissingMemberCompletion);
            store.Change(uri, 3, new[] { new DocumentChange(missing) }); var restored = cache.GetOrAnalyze(store.Get(uri)!, CancellationToken.None);
            EntryDependencies.Capture(restored, new WorkspaceFileProvider(store), new IncludeConfiguration(Path.GetTempPath()), CancellationToken.None);
            Assert.NotSame(complete, restored); Assert.Null(restored.Guarded); Assert.NotNull(Assert.Single(restored.RoutedEntries).Analysis.MissingMemberCompletion);
        }
        [Fact]
        public void ImpossibleReceiverAlternativesDoNotRejectConditionalMemberQueries()
        {
            foreach (bool reverse in new[] { false, true })
            {
                foreach (bool missing in new[] { false, true })
                {
                    string condition = reverse ? "!defined(FEATURE)" : "defined(FEATURE)";
                    string text = "struct S {float field;};\n#if " + condition + "\n" + (reverse ? "float input;" : "S input;") + "\n#else\n" + (reverse ? "S input;" : "float input;") + "\n#endif\n#if defined(FEATURE)\nfloat helper(){return input." + (missing ? "" : "field") + ";}\n#endif";
                    string uri = "file:///impossible-receiver.hlsl"; var store = new DocumentStore(); store.Open(uri, "hlsl", text, 1); var analysis = new DocumentAnalysis(store.Get(uri)!);
                    EntryDependencies.Capture(analysis, new WorkspaceFileProvider(store), new IncludeConfiguration(Path.GetTempPath()), CancellationToken.None);
                    int start = text.IndexOf("return input.", StringComparison.Ordinal) + "return input.".Length;
                    var item = Assert.Single(HlslFeatureProvider.Completion(analysis, start + (missing ? 0 : 2)));
                    Assert.Equal("field", item.Label); Assert.False(Assert.Single(analysis.RoutedEntries).CompatibilityAttempted);
                    if (!missing) { Assert.Single(HlslFeatureProvider.Definitions(analysis, start)); }
                }
            }
        }
        [Fact]
        public void MissingMemberPayloadSupportsExpressionStatementsAndConditionalFields()
        {
            foreach (string statement in new[] { "return input.;", "input.;" })
            {
                string text = "struct S {\n#if FEATURE\nfloat field;\n#else\nint field;\n#endif\n}; float f(S input){" + statement + "}";
                string uri = "file:///conditional-recover.hlsl"; var source = new ShaderLab.Text.TextSnapshot(text, 1);
                var files = new WorkspaceFileProvider(new DocumentStore());
                var guarded = GuardedEntry.Build(ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(source), uri, files, new IncludeConfiguration(Path.GetTempPath()), CancellationToken.None);
                var entry = GuardedDeclarations.BuildStructural(guarded.Preprocessing, guarded.Snapshot, uri, source);
                var data = Assert.IsType<MissingMemberCompletionData>(entry.MissingMemberCompletion);
                int offset = text.IndexOf("input.;", StringComparison.Ordinal) + "input.".Length;
                var result = GuardedLookup.CompleteMissingMember(data, guarded.Preprocessing.Conditions, uri, offset, CancellationToken.None);
                Assert.Equal(GuardedQueryStatus.Resolved, result.Status); Assert.Equal(2, result.Candidates.Count);
                Assert.Equal(new[] { "float", "int" }, result.Candidates.Select(c => c.Symbol.Type.Name).OrderBy(n => n));
                Assert.Throws<OperationCanceledException>(() => GuardedLookup.CompleteMissingMember(data, guarded.Preprocessing.Conditions, uri, offset, new CancellationToken(true)));
            }
        }
        [Fact]
        public void MissingMemberPayloadRejectsLaterErrorsMultipleSitesAndIncompleteReceiverCoverage()
        {
            foreach (string text in new[] {
                "struct S {float field;}; float f(S input){return input.;} float broken = ;",
                "struct S {float field;}; float f(S input){input.; input.;}",
                "struct S {float field;}; float f(S input){return input." })
            {
                string uri = "file:///reject-recover.hlsl"; var source = new ShaderLab.Text.TextSnapshot(text, 1);
                var provider = new WorkspaceFileProvider(new DocumentStore());
                var guarded = GuardedEntry.Build(ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(source), uri, provider, new IncludeConfiguration(Path.GetTempPath()), CancellationToken.None);
                var entry = GuardedDeclarations.BuildStructural(guarded.Preprocessing, guarded.Snapshot, uri, source);
                Assert.Null(entry.MissingMemberCompletion); Assert.Empty(entry.Declarations);
            }
            string conditional = "struct S {float field;};\n#if FEATURE\nS input;\n#endif\nfloat f(){return input.;}";
            string targetUri = "file:///coverage-recover.hlsl"; var snapshot = new ShaderLab.Text.TextSnapshot(conditional, 1);
            var files = new WorkspaceFileProvider(new DocumentStore()); var result = GuardedEntry.Build(ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(snapshot), targetUri, files, new IncludeConfiguration(Path.GetTempPath()), CancellationToken.None);
            var declarations = GuardedDeclarations.BuildStructural(result.Preprocessing, result.Snapshot, targetUri, snapshot);
            var payload = Assert.IsType<MissingMemberCompletionData>(declarations.MissingMemberCompletion);
            int offset = conditional.IndexOf("input.;", StringComparison.Ordinal) + "input.".Length;
            var query = GuardedLookup.CompleteMissingMember(payload, result.Preprocessing.Conditions, targetUri, offset, CancellationToken.None);
            Assert.Equal(GuardedQueryStatus.UnsupportedContext, query.Status); Assert.Empty(query.Candidates);
        }
        [Fact]
        public void GuardedDeclarationCumulativeParseBudgetRejectsPartialResults()
        {
            string text = "struct S { float a; float b; }; float target;"; string uri = "file:///budget.hlsl";
            var source = new ShaderLab.Text.TextSnapshot(text, 1); var provider = new WorkspaceFileProvider(new DocumentStore());
            var guarded = GuardedEntry.Build(ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(source), uri, provider, new IncludeConfiguration(Path.GetTempPath()), CancellationToken.None);
            var accepted = GuardedDeclarations.BuildStructuralCore(guarded.Preprocessing, guarded.Snapshot, uri, source, CancellationToken.None, 1000);
            Assert.Equal(ShaderLab.Preprocessing.GuardedAnalysisStatus.Accepted, accepted.Status); Assert.NotEmpty(accepted.Members);
            var rejected = GuardedDeclarations.BuildStructuralCore(guarded.Preprocessing, guarded.Snapshot, uri, source, CancellationToken.None, 10);
            Assert.Equal(ShaderLab.Preprocessing.GuardedAnalysisStatus.BudgetExceeded, rejected.Status);
            Assert.Empty(rejected.Declarations); Assert.Empty(rejected.Members); Assert.Empty(rejected.Regions);
            Assert.Contains(rejected.Limitations, item => item.Contains("parse-token", StringComparison.Ordinal));
            // shell(5) + two contextual fields(8 each) + target(3).
            var exact = GuardedDeclarations.BuildStructuralCore(guarded.Preprocessing, guarded.Snapshot, uri, source, CancellationToken.None, 24);
            Assert.Equal(ShaderLab.Preprocessing.GuardedAnalysisStatus.Accepted, exact.Status);
            var shortByOne = GuardedDeclarations.BuildStructuralCore(guarded.Preprocessing, guarded.Snapshot, uri, source, CancellationToken.None, 23);
            Assert.Equal(ShaderLab.Preprocessing.GuardedAnalysisStatus.BudgetExceeded, shortByOne.Status); Assert.Empty(shortByOne.Declarations);
            using var canceled = new CancellationTokenSource(); canceled.Cancel();
            Assert.Throws<OperationCanceledException>(() => GuardedDeclarations.BuildStructuralCore(guarded.Preprocessing, guarded.Snapshot, uri, source, canceled.Token, 0));
        }
        [Fact]
        public void SharedBlockWithoutConsumersRetainsSourceOnlyRecovery()
        {
            string text = "Shader \"T\" { HLSLINCLUDE\nfloat shared; float helper(){return shared;}\nENDHLSL\nSubShader {} }";
            string uri = new Uri(Path.Combine(Path.GetTempPath(), "shared-unused.shader")).AbsoluteUri;
            var store = new DocumentStore(); store.Open(uri, "shaderlab", text, 1); var analysis = new DocumentAnalysis(store.Get(uri)!);
            EntryDependencies.Capture(analysis, new WorkspaceFileProvider(store), new IncludeConfiguration(Path.GetTempPath()), CancellationToken.None);
            Assert.Empty(analysis.RoutedEntries); Assert.Empty(analysis.GuardedEntries);
            int offset = text.IndexOf("return shared", StringComparison.Ordinal) + "return ".Length;
            var location = Assert.Single(HlslFeatureProvider.Definitions(analysis, offset)); Assert.Equal(uri, location.Uri);
            Assert.Equal(1, location.Range.Start.Line); Assert.Equal(6, location.Range.Start.Character);
            var hover = HlslFeatureProvider.Hover(analysis, offset); Assert.NotNull(hover); Assert.DoesNotContain("consuming Program", hover.Contents.Value);
            Assert.Single(HlslFeatureProvider.Completion(analysis, offset + 3), item => item.Label == "shared");
        }
        [Fact]
        public void GuardedEmptyPrefixRequiresExistingMemberIdentifierStart()
        {
            string text = "struct S {float field;}; float helper(S input){return input.field;}";
            string uri = "file:///member-start.hlsl"; var store = new DocumentStore(); store.Open(uri, "hlsl", text, 1);
            var analysis = new DocumentAnalysis(store.Get(uri)!);
            EntryDependencies.Capture(analysis, new WorkspaceFileProvider(store), new IncludeConfiguration(Path.GetTempPath()), CancellationToken.None);
            var route = Assert.Single(analysis.RoutedEntries); int start = text.IndexOf("input.field", StringComparison.Ordinal) + "input.".Length;
            var query = GuardedLookup.CompleteMembers(route.Analysis, route.Conditions, uri, start, "");
            Assert.Equal(GuardedQueryStatus.Resolved, query.Status); Assert.Single(query.Candidates, item => item.Symbol.Name == "field");
            Assert.Equal(GuardedQueryStatus.UnsupportedContext, GuardedLookup.CompleteMembers(route.Analysis, route.Conditions, uri, start + 1, "").Status);
            Assert.Equal(GuardedQueryStatus.UnsupportedContext, GuardedLookup.CompleteMembers(route.Analysis, route.Conditions, uri, start - 1, "").Status);
            var completion = HlslFeatureProvider.Completion(analysis, start); Assert.Single(completion, item => item.Label == "field"); Assert.False(route.CompatibilityAttempted);
        }
        [Fact]
        public void SharedCursorBeforeExistingFieldCompletesMembersWithoutCompatibility()
        {
            string text = "Shader \"T\" { HLSLINCLUDE\nstruct S {float field;}; float global; float helper(S input){return input.field;}\nENDHLSL\nSubShader { Pass { HLSLPROGRAM\nfloat a;\nENDHLSL\n} Pass { HLSLPROGRAM\nfloat b;\nENDHLSL\n} } }";
            string uri = new Uri(Path.Combine(Path.GetTempPath(), "shared-dot.shader")).AbsoluteUri;
            var store = new DocumentStore(); store.Open(uri, "shaderlab", text, 1); var analysis = new DocumentAnalysis(store.Get(uri)!);
            EntryDependencies.Capture(analysis, new WorkspaceFileProvider(store), new IncludeConfiguration(Path.GetTempPath()), CancellationToken.None);
            Assert.All(analysis.RoutedEntries, e => Assert.Equal(ShaderLab.Preprocessing.GuardedAnalysisStatus.Accepted, e.Analysis.Status));
            var members = HlslFeatureProvider.Completion(analysis, text.IndexOf("input.field;", StringComparison.Ordinal) + "input.".Length);
            Assert.Single(members, item => item.Label == "field"); Assert.DoesNotContain(members, item => item.Label == "global");
            Assert.All(analysis.RoutedEntries, e => Assert.False(e.CompatibilityAttempted));
        }
        [Fact]
        public void ConditionalTypeHoverRetainsAllMappedTypesWithoutCompatibility()
        {
            string text = "#if FEATURE\n#define T float\n#else\n#define T int\n#endif\nT value;";
            string uri = "file:///main.hlsl"; var store = new DocumentStore(); store.Open(uri, "hlsl", text, 1);
            var analysis = new DocumentAnalysis(store.Get(uri)!);
            EntryDependencies.Capture(analysis, new WorkspaceFileProvider(store), new IncludeConfiguration(Path.GetTempPath()), CancellationToken.None);
            var hover = HlslFeatureProvider.Hover(analysis, text.LastIndexOf("T value", StringComparison.Ordinal));
            Assert.NotNull(hover); Assert.Contains("float", hover.Contents.Value); Assert.Contains("int", hover.Contents.Value);
            Assert.Contains("variant not selected", hover.Contents.Value);
            Assert.False(Assert.Single(analysis.RoutedEntries).CompatibilityAttempted);
        }
        [Fact]
        public void BuiltinHoverShortcutRejectsDeclarationMacrosAndMixedUserTypes()
        {
            foreach (string text in new[] { "#define DECL(name) float name;\nDECL(value)", "struct S {};\n#if FEATURE\n#define T float\n#else\n#define T S\n#endif\nT value;" })
            {
                string uri = "file:///main.hlsl"; var store = new DocumentStore(); store.Open(uri, "hlsl", text, 1);
                var analysis = new DocumentAnalysis(store.Get(uri)!);
                EntryDependencies.Capture(analysis, new WorkspaceFileProvider(store), new IncludeConfiguration(Path.GetTempPath()), CancellationToken.None);
                int offset = text.Contains("DECL(value)", StringComparison.Ordinal) ? text.IndexOf("DECL(value)", StringComparison.Ordinal) : text.LastIndexOf("T value", StringComparison.Ordinal);
                HlslFeatureProvider.Hover(analysis, offset);
                Assert.True(Assert.Single(analysis.RoutedEntries).CompatibilityAttempted);
            }
        }
        [Fact]
        public void AcceptedEntryUsesCompatibilityOnlyForUnsupportedWhitespaceCompletion()
        {
            string text = "float value;\n  "; string uri = "file:///main.hlsl";
            var store = new DocumentStore(); store.Open(uri, "hlsl", text, 1); var analysis = new DocumentAnalysis(store.Get(uri)!);
            EntryDependencies.Capture(analysis, new WorkspaceFileProvider(store), new IncludeConfiguration(Path.GetTempPath()), CancellationToken.None);
            var route = Assert.Single(analysis.RoutedEntries); Assert.False(route.CompatibilityAttempted);
            var items = HlslFeatureProvider.Completion(analysis, text.Length);
            Assert.True(route.CompatibilityAttempted); Assert.Contains(items, item => item.Label == "value");
        }
        [Fact]
        public void RoutedEntryKeepsCompatibilityLazyAndCancellationDoesNotPoisonCache()
        {
            string text = "float value;"; string uri = "file:///main.hlsl";
            var source = new ShaderLab.Text.TextSnapshot(text, 1); var provider = new WorkspaceFileProvider(new DocumentStore());
            var snapshot = new DependencySnapshot(provider);
            var routed = new RoutedHlslEntry(new ShaderLab.Text.TextSpan(0, text.Length), new[] { ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(source) }, uri, provider, new IncludeConfiguration(Path.GetTempPath()), snapshot, source, CancellationToken.None);
            Assert.Equal(ShaderLab.Preprocessing.GuardedAnalysisStatus.Accepted, routed.Analysis.Status);
            Assert.False(routed.CompatibilityAttempted);
            Assert.Throws<OperationCanceledException>(() => routed.Compatibility(new CancellationToken(true)));
            Assert.False(routed.CompatibilityAttempted);
            Assert.Single(routed.Compatibility(CancellationToken.None)); Assert.True(routed.CompatibilityAttempted);
            Assert.Single(routed.Compatibility(CancellationToken.None));
        }
        [Fact]
        public void UnsupportedProgramCannotReplaceSiblingGuardedAttachment()
        {
            string root = Path.Combine(Path.GetTempPath(), "shaderlab-guarded-partial-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
            try
            {
                string header = Path.Combine(root, "many.hlsl");
                File.WriteAllText(header, string.Concat(Enumerable.Range(0, 8).Select(i => "#if F" + i + "\nfloat yes" + i + ";\n#else\nfloat no" + i + ";\n#endif\n")) + "float target;");
                string text = "Shader \"T\" { HLSLINCLUDE\n#include \"many.hlsl\"\nENDHLSL\nSubShader { Pass { HLSLPROGRAM\nfloat f(){return target;}\nENDHLSL\n} Pass { HLSLPROGRAM\nstruct S {Missing field;};\nfloat g(){return target;}\nENDHLSL\n} } }";
                string uri = new Uri(Path.Combine(root, "main.shader")).AbsoluteUri;
                var store = new DocumentStore(); store.Open(uri, "shaderlab", text, 1); var analysis = new DocumentAnalysis(store.Get(uri)!);
                var capture = EntryDependencies.Capture(analysis, new WorkspaceFileProvider(store), new IncludeConfiguration(root), CancellationToken.None);
                Assert.Single(analysis.GuardedEntries);
                Assert.Contains(capture.Limitations, l => l.Contains("methods=0, unknownTypes=1", StringComparison.Ordinal));
                var found = Assert.Single(HlslFeatureProvider.Definitions(analysis, text.IndexOf("return target", StringComparison.Ordinal) + 7));
                Assert.Equal(new Uri(header).AbsoluteUri, found.Uri);
                Assert.Empty(HlslFeatureProvider.Definitions(analysis, text.LastIndexOf("return target", StringComparison.Ordinal) + 7));
            }
            finally { Directory.Delete(root, true); }
        }
        [Fact]
        public void ShaderGuardedFallbackUsesSharedSegmentsButKeepsSiblingProgramScopesSeparate()
        {
            string root = Path.Combine(Path.GetTempPath(), "shaderlab-guarded-program-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
            try
            {
                string header = Path.Combine(root, "many.hlsl");
                File.WriteAllText(header, string.Concat(Enumerable.Range(0, 8).Select(i => "#if F" + i + "\nfloat yes" + i + ";\n#else\nfloat no" + i + ";\n#endif\n")) + "float target;");
                string text = "Shader \"T\" { HLSLINCLUDE\n#include \"many.hlsl\"\n#define T float\nENDHLSL\nSubShader { Pass { HLSLPROGRAM\nT privateA; float f(){return target + privateA;}\nENDHLSL\n} Pass { HLSLPROGRAM\nfloat g(){return target + privateA;}\nENDHLSL\n} } }";
                string uri = new Uri(Path.Combine(root, "main.shader")).AbsoluteUri;
                var store = new DocumentStore(); store.Open(uri, "shaderlab", text, 1); var analysis = new DocumentAnalysis(store.Get(uri)!);
                EntryDependencies.Capture(analysis, new WorkspaceFileProvider(store), new IncludeConfiguration(root), CancellationToken.None);
                Assert.Equal(2, analysis.GuardedEntries.Count);
                var definition = Assert.Single(HlslFeatureProvider.Definitions(analysis, text.LastIndexOf("target", StringComparison.Ordinal)));
                Assert.Equal(new Uri(header).AbsoluteUri, definition.Uri);
                Assert.Empty(HlslFeatureProvider.Definitions(analysis, text.LastIndexOf("privateA", StringComparison.Ordinal)));
                Assert.Contains("target", HlslFeatureProvider.Hover(analysis, text.LastIndexOf("target", StringComparison.Ordinal))!.Contents.Value);
                Assert.Contains(HlslFeatureProvider.Completion(analysis, text.LastIndexOf("target", StringComparison.Ordinal) + 3), item => item.Label == "target");
            }
            finally { Directory.Delete(root, true); }
        }
        [Fact]
        public void GuardedCompletionSuppressesCommentsStringsAndMemberContexts()
        {
            string root = Path.Combine(Path.GetTempPath(), "shaderlab-guarded-completion-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
            try
            {
                File.WriteAllText(Path.Combine(root, "many.hlsl"), string.Concat(Enumerable.Range(0, 8).Select(i => "#if F" + i + "\nfloat yes" + i + ";\n#else\nfloat no" + i + ";\n#endif\n")));
                string text = "#include \"many.hlsl\"\nstruct S {float field;}; float f(S input){return input.field;} // float\n";
                string uri = new Uri(Path.Combine(root, "main.hlsl")).AbsoluteUri;
                var store = new DocumentStore(); store.Open(uri, "hlsl", text, 1); var analysis = new DocumentAnalysis(store.Get(uri)!);
                EntryDependencies.Capture(analysis, new WorkspaceFileProvider(store), new IncludeConfiguration(root), CancellationToken.None);
                Assert.NotNull(analysis.Guarded);
                Assert.Empty(HlslFeatureProvider.Completion(analysis, text.LastIndexOf("float", StringComparison.Ordinal) + 3));
                Assert.Empty(HlslFeatureProvider.Completion(analysis, text.IndexOf("many.hlsl", StringComparison.Ordinal) + 3));
                var members = HlslFeatureProvider.Completion(analysis, text.IndexOf("input.field", StringComparison.Ordinal) + 8);
                Assert.Contains(members, item => item.Label == "field");
                Assert.Contains(HlslFeatureProvider.Completion(analysis, text.IndexOf("input.field", StringComparison.Ordinal) + "input.field".Length), item => item.Label == "field");
                Assert.DoesNotContain(members, item => item.Label == "float");
                Assert.Empty(HlslFeatureProvider.Completion(analysis, text.Length));
                var memberDefinition = Assert.Single(HlslFeatureProvider.Definitions(analysis, text.IndexOf("input.field", StringComparison.Ordinal) + 6));
                Assert.Equal(uri, memberDefinition.Uri); Assert.Equal(1, memberDefinition.Range.Start.Line);
                Assert.Contains("field", HlslFeatureProvider.Hover(analysis, text.IndexOf("input.field", StringComparison.Ordinal) + 6)!.Contents.Value);
                string shortened = text.Replace("input.field", "input.fi", StringComparison.Ordinal);
                store.Close(uri); store.Open(uri, "hlsl", shortened, 2); var edited = new DocumentAnalysis(store.Get(uri)!);
                EntryDependencies.Capture(edited, new WorkspaceFileProvider(store), new IncludeConfiguration(root), CancellationToken.None);
                Assert.NotNull(edited.Guarded);
                Assert.Contains(HlslFeatureProvider.Completion(edited, shortened.IndexOf("input.fi", StringComparison.Ordinal) + 8), item => item.Label == "field");
            }
            finally { Directory.Delete(root, true); }
        }
        [Fact]
        public void BudgetFallbackUsesGuardedDefinitionsAndHoverEndToEnd()
        {
            string root = Path.Combine(Path.GetTempPath(), "shaderlab-guarded-fallback-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
            try
            {
                string header = Path.Combine(root, "many.hlsl");
                File.WriteAllText(header, string.Concat(Enumerable.Range(0, 8).Select(i => "#if FEATURE" + i + "\nfloat yes" + i + ";\n#else\nfloat no" + i + ";\n#endif\n")) + "float target;");
                string text = "#include \"many.hlsl\"\nfloat f(){return target;}";
                string uri = new Uri(Path.Combine(root, "main.hlsl")).AbsoluteUri;
                var store = new DocumentStore(); store.Open(uri, "hlsl", text, 1); var analysis = new DocumentAnalysis(store.Get(uri)!);
                var captured = EntryDependencies.Capture(analysis, new WorkspaceFileProvider(store), new IncludeConfiguration(root), CancellationToken.None);
                Assert.NotNull(analysis.Guarded); Assert.Empty(captured.Limitations); Assert.False(Assert.Single(analysis.RoutedEntries).CompatibilityAttempted);
                var definition = Assert.Single(HlslFeatureProvider.Definitions(analysis, text.LastIndexOf("target", StringComparison.Ordinal)));
                Assert.Equal(new Uri(header).AbsoluteUri, definition.Uri);
                Assert.Contains("target", HlslFeatureProvider.Hover(analysis, text.LastIndexOf("target", StringComparison.Ordinal))!.Contents.Value);
                Assert.Contains(HlslFeatureProvider.Completion(analysis, text.LastIndexOf("target", StringComparison.Ordinal) + 3), item => item.Label == "target");
                Assert.Single(HlslFeatureProvider.Definitions(analysis, text.IndexOf("f()", StringComparison.Ordinal)));
                Assert.Contains("f", HlslFeatureProvider.Hover(analysis, text.IndexOf("f()", StringComparison.Ordinal))!.Contents.Value);
                Assert.NotNull(HlslFeatureProvider.Hover(analysis, text.IndexOf("float", StringComparison.Ordinal)));
                Assert.False(Assert.Single(analysis.RoutedEntries).CompatibilityAttempted);
                Assert.Contains(HlslFeatureProvider.Completion(analysis, text.IndexOf("float", StringComparison.Ordinal) + 3), item => item.Label == "float");
                Assert.Throws<OperationCanceledException>(() => HlslFeatureProvider.Definitions(analysis, text.LastIndexOf("target", StringComparison.Ordinal), new CancellationToken(true)));
            }
            finally { Directory.Delete(root, true); }
        }
        [Fact]
        public void GuardedMemberLookupTraversesFlatExpressionChainsIteratively()
        {
            string text = "struct S {float field;}; float f(S receiver){return " + string.Concat(Enumerable.Repeat("1+", 2000)) + "receiver.field;}";
            string uri = "file:///main.hlsl"; var source = new ShaderLab.Text.TextSnapshot(text, 1);
            var input = ShaderLab.Preprocessing.GuardedPreprocessor.Process(ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(source), uri);
            var snapshot = new DependencySnapshot(new WorkspaceFileProvider(new DocumentStore()));
            var declarations = GuardedDeclarations.BuildStructural(input, snapshot, uri, source);
            Assert.Empty(declarations.Limitations);
            Assert.Single(GuardedLookup.Resolve(declarations, input.Conditions, uri, text.LastIndexOf("field", StringComparison.Ordinal)));
        }
        [Fact]
        public void MixedReceiverCoverageCannotMasqueradeAsResolvedQuery()
        {
            string text = "#if FEATURE\n#define RECEIVER input\n#else\n#define RECEIVER make()\n#endif\nstruct S {float field;}; S make(); float f(S input){return RECEIVER.field;}";
            string uri = "file:///main.hlsl"; var source = new ShaderLab.Text.TextSnapshot(text, 1);
            var input = ShaderLab.Preprocessing.GuardedPreprocessor.Process(ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(source), uri);
            var snapshot = new DependencySnapshot(new WorkspaceFileProvider(new DocumentStore()));
            var declarations = GuardedDeclarations.BuildStructural(input, snapshot, uri, source);
            Assert.Empty(declarations.Limitations);
            var query = GuardedLookup.Query(declarations, input.Conditions, uri, text.LastIndexOf("field", StringComparison.Ordinal));
            // A recognized call expansion plus a direct receiver is terminal Unknown,
            // not permission for compatibility to publish a known-only answer.
            Assert.Equal(GuardedQueryStatus.UnknownContext, query.Status); Assert.Empty(query.Candidates);
            var completion = GuardedLookup.CompleteMembers(declarations, input.Conditions, uri, text.LastIndexOf("field", StringComparison.Ordinal) + 2, "fi");
            Assert.Equal(GuardedQueryStatus.UnsupportedContext, completion.Status); Assert.Empty(completion.Candidates);
            var endCompletion = GuardedLookup.CompleteMembers(declarations, input.Conditions, uri, text.LastIndexOf("field", StringComparison.Ordinal) + 5, "field");
            Assert.Equal(GuardedQueryStatus.UnsupportedContext, endCompletion.Status); Assert.Empty(endCompletion.Candidates);
            string reversed = text.Replace("#define RECEIVER input", "#define RECEIVER temporary").Replace("#define RECEIVER make()", "#define RECEIVER input").Replace("#define RECEIVER temporary", "#define RECEIVER make()");
            var reverseSource = new ShaderLab.Text.TextSnapshot(reversed, 1);
            var reverseInput = ShaderLab.Preprocessing.GuardedPreprocessor.Process(ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(reverseSource), uri);
            var reverseDeclarations = GuardedDeclarations.BuildStructural(reverseInput, snapshot, uri, reverseSource);
            Assert.Empty(reverseDeclarations.Limitations);
            var reverseQuery = GuardedLookup.Query(reverseDeclarations, reverseInput.Conditions, uri, reversed.LastIndexOf("field", StringComparison.Ordinal));
            Assert.Equal(GuardedQueryStatus.UnknownContext, reverseQuery.Status); Assert.Empty(reverseQuery.Candidates);
            var reverseCompletion = GuardedLookup.CompleteMembers(reverseDeclarations, reverseInput.Conditions, uri, reversed.LastIndexOf("field", StringComparison.Ordinal) + 2, "fi");
            Assert.Equal(GuardedQueryStatus.UnsupportedContext, reverseCompletion.Status); Assert.Empty(reverseCompletion.Candidates);
        }
        [Fact]
        public void ReceiverExistenceMustCoverTheWholeMemberUse()
        {
            string uri = "file:///main.hlsl";
            foreach (bool complete in new[] { false, true })
            {
                string text = "struct S {float field;};\n#if FEATURE\nS receiver;\n" + (complete ? "#else\nS receiver;\n" : "") + "#endif\nfloat f(){return receiver.field;}";
                var source = new ShaderLab.Text.TextSnapshot(text, 1);
                var input = ShaderLab.Preprocessing.GuardedPreprocessor.Process(ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(source), uri);
                var snapshot = new DependencySnapshot(new WorkspaceFileProvider(new DocumentStore()));
                var declarations = GuardedDeclarations.BuildStructural(input, snapshot, uri, source);
                Assert.Empty(declarations.Limitations);
                var query = GuardedLookup.Query(declarations, input.Conditions, uri, text.LastIndexOf("field", StringComparison.Ordinal));
                Assert.Equal(complete ? GuardedQueryStatus.Resolved : GuardedQueryStatus.UnsupportedContext, query.Status);
                if (complete) { Assert.Equal(2, query.Candidates.Count); } else { Assert.Empty(query.Candidates); }
            }
        }
        [Fact]
        public void SupportedSimpleReceiverWithAbsentFieldReturnsNoBinding()
        {
            string text = "struct S {float other;}; float f(S input){return input.absent;}";
            string uri = "file:///main.hlsl"; var source = new ShaderLab.Text.TextSnapshot(text, 1);
            var input = ShaderLab.Preprocessing.GuardedPreprocessor.Process(ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(source), uri);
            var snapshot = new DependencySnapshot(new WorkspaceFileProvider(new DocumentStore()));
            var declarations = GuardedDeclarations.BuildStructural(input, snapshot, uri, source);
            Assert.Empty(declarations.Limitations);
            var query = GuardedLookup.Query(declarations, input.Conditions, uri, text.LastIndexOf("absent", StringComparison.Ordinal));
            Assert.Equal(GuardedQueryStatus.NoBinding, query.Status); Assert.Empty(query.Candidates);
        }
        [Fact]
        public void GuardedMembersDoNotRetroactivelyResolveReceiverTypes()
        {
            string text = "S receiver; struct S {float field;}; float f(){return receiver.field;}";
            string uri = "file:///main.hlsl"; var source = new ShaderLab.Text.TextSnapshot(text, 1);
            var input = ShaderLab.Preprocessing.GuardedPreprocessor.Process(ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(source), uri);
            var snapshot = new DependencySnapshot(new WorkspaceFileProvider(new DocumentStore()));
            var declarations = GuardedDeclarations.BuildStructural(input, snapshot, uri, source);
            Assert.Empty(declarations.Limitations);
            Assert.Empty(GuardedLookup.Resolve(declarations, input.Conditions, uri, text.LastIndexOf("field", StringComparison.Ordinal)));
        }
        [Fact]
        public void GuardedSimpleMemberLookupUsesReceiverTypeAndContainerIdentity()
        {
            string text = "struct S {float field;}; struct Other {int field;}; float f(S input){return input.field;}";
            string uri = "file:///main.hlsl"; var source = new ShaderLab.Text.TextSnapshot(text, 1);
            var input = ShaderLab.Preprocessing.GuardedPreprocessor.Process(ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(source), uri);
            var snapshot = new DependencySnapshot(new WorkspaceFileProvider(new DocumentStore()));
            var declarations = GuardedDeclarations.BuildStructural(input, snapshot, uri, source);
            Assert.Empty(declarations.Limitations);
            var found = Assert.Single(GuardedLookup.Resolve(declarations, input.Conditions, uri, text.LastIndexOf("field", StringComparison.Ordinal)));
            Assert.Equal(GuardedQueryStatus.Resolved, GuardedLookup.Query(declarations, input.Conditions, uri, text.LastIndexOf("field", StringComparison.Ordinal)).Status);
            var completion = GuardedLookup.CompleteMembers(declarations, input.Conditions, uri, text.LastIndexOf("field", StringComparison.Ordinal) + 2, "fi");
            Assert.Equal(GuardedQueryStatus.Resolved, completion.Status); Assert.Single(completion.Candidates);
            Assert.Equal("float", found.Symbol.Type.Name);
            Assert.Equal(text.IndexOf("field", StringComparison.Ordinal), found.Composition.Original(found.Symbol.Declaration)!.Value.Span.Start);
        }
        [Fact]
        public void GuardedLookupReturnsBothConditionalDefinitionsWithoutCombiningPrograms()
        {
            string text = "#if FEATURE\nfloat choice;\n#else\nint choice;\n#endif\nfloat f(){return choice;}";
            string uri = "file:///main.hlsl"; var source = new ShaderLab.Text.TextSnapshot(text, 1);
            var input = ShaderLab.Preprocessing.GuardedPreprocessor.Process(ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(source), uri);
            var snapshot = new DependencySnapshot(new WorkspaceFileProvider(new DocumentStore()));
            var declarations = GuardedDeclarations.BuildStructural(input, snapshot, uri, source);
            Assert.Empty(declarations.Limitations);
            var found = GuardedLookup.Resolve(declarations, input.Conditions, uri, text.LastIndexOf("choice", StringComparison.Ordinal));
            Assert.Equal(2, found.Count);
            Assert.Equal(new[] { "float", "int" }, found.Select(c => c.Symbol.Type.Name).OrderBy(n => n));
            Assert.False(input.Conditions.IsSatisfiable(input.Conditions.And(found[0].Condition, found[1].Condition)));
        }
        [Fact]
        public void GuardedEmptyStructuresHaveDistinctOrderAndUnsupportedMethodsAreExplicit()
        {
            string uri = "file:///main.hlsl"; var snapshot = new DependencySnapshot(new WorkspaceFileProvider(new DocumentStore()));
            foreach (string text in new[] { "struct S {}; S value;", "struct S {\n#if FEATURE\nfloat field;\n#endif\n}; S value;" })
            {
                var source = new ShaderLab.Text.TextSnapshot(text, 1);
                var input = ShaderLab.Preprocessing.GuardedPreprocessor.Process(ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(source), uri);
                var declarations = GuardedDeclarations.BuildStructural(input, snapshot, uri, source);
                Assert.Empty(declarations.Limitations);
                var found = Assert.Single(GuardedLookup.Resolve(declarations, input.Conditions, uri, text.LastIndexOf("S value", StringComparison.Ordinal)));
                Assert.Equal("S", found.Symbol.Name);
                Assert.True(Assert.Single(declarations.Declarations, d => d.Symbol.Name == "S").Container >= 0);
            }
            string array = "struct S {MissingType field[2];};";
            var arraySource = new ShaderLab.Text.TextSnapshot(array, 1);
            var arrayInput = ShaderLab.Preprocessing.GuardedPreprocessor.Process(ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(arraySource), uri);
            var unknownArray = GuardedDeclarations.BuildStructural(arrayInput, snapshot, uri, arraySource);
            Assert.NotEmpty(unknownArray.Limitations); Assert.Empty(unknownArray.Declarations);
            string method = "float global; struct S {float method(){return global;}};";
            var methodSource = new ShaderLab.Text.TextSnapshot(method, 1);
            var methodInput = ShaderLab.Preprocessing.GuardedPreprocessor.Process(ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(methodSource), uri);
            var withMethod = GuardedDeclarations.BuildStructural(methodInput, snapshot, uri, methodSource);
            Assert.Empty(withMethod.Limitations);
            Assert.Contains(withMethod.Members, m => m.Symbol.Name == "method" && m.Symbol.Kind == ShaderLab.Semantics.HlslSymbolKind.Function);
            Assert.DoesNotContain(withMethod.Declarations, d => d.Symbol.Name == "method");
        }
        [Fact]
        public void GuardedRecursiveLookupKeepsEarlierOverloadsAndStructMembersStayScoped()
        {
            string text = "float f(float x); float f(int x){return f(1.0);}";
            string uri = "file:///main.hlsl"; var source = new ShaderLab.Text.TextSnapshot(text, 1);
            var input = ShaderLab.Preprocessing.GuardedPreprocessor.Process(ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(source), uri);
            var snapshot = new DependencySnapshot(new WorkspaceFileProvider(new DocumentStore()));
            var declarations = GuardedDeclarations.BuildStructural(input, snapshot, uri, source);
            Assert.Empty(declarations.Limitations);
            Assert.Equal(2, GuardedLookup.Resolve(declarations, input.Conditions, uri, text.IndexOf("return f", StringComparison.Ordinal) + 7).Count);
            string structure = "struct S {float member;}; S value;"; var structured = new ShaderLab.Text.TextSnapshot(structure, 1);
            var structInput = ShaderLab.Preprocessing.GuardedPreprocessor.Process(ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(structured), uri);
            var unsupported = GuardedDeclarations.BuildStructural(structInput, snapshot, uri, structured);
            Assert.Empty(unsupported.Limitations);
            Assert.Contains(unsupported.Declarations, d => d.Symbol.Name == "S");
            Assert.DoesNotContain(unsupported.Declarations, d => d.Symbol.Name == "member");
            Assert.Equal("member", Assert.Single(unsupported.Members).Symbol.Name);
            Assert.Single(GuardedLookup.Resolve(unsupported, structInput.Conditions, uri, structure.IndexOf("S value", StringComparison.Ordinal)));
        }
        [Fact]
        public void GuardedRootLookupPreservesLocalShadowsAndRejectsFutureGlobals()
        {
            string text = "float shared; float f(float shared){return shared;} float g(){return shared;} float h(){return future;} float future;";
            var source = new ShaderLab.Text.TextSnapshot(text, 1); string uri = "file:///main.hlsl";
            var preprocessing = ShaderLab.Preprocessing.GuardedPreprocessor.Process(ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(source), uri);
            var snapshot = new DependencySnapshot(new WorkspaceFileProvider(new DocumentStore()));
            var declarations = GuardedDeclarations.BuildStructural(preprocessing, snapshot, uri, source);
            Assert.Empty(declarations.Limitations);
            var local = Assert.Single(GuardedLookup.Resolve(declarations, preprocessing.Conditions, uri, text.IndexOf("return shared", StringComparison.Ordinal) + 7));
            Assert.Equal(ShaderLab.Semantics.HlslSymbolKind.Parameter, local.Symbol.Kind);
            var root = Assert.Single(GuardedLookup.Resolve(declarations, preprocessing.Conditions, uri, text.LastIndexOf("return shared", StringComparison.Ordinal) + 7));
            Assert.Equal(ShaderLab.Semantics.HlslSymbolKind.Variable, root.Symbol.Kind);
            Assert.Empty(GuardedLookup.Resolve(declarations, preprocessing.Conditions, uri, text.IndexOf("return future", StringComparison.Ordinal) + 7));
            Assert.Equal(GuardedQueryStatus.NoBinding, GuardedLookup.Query(declarations, preprocessing.Conditions, uri, text.IndexOf("return future", StringComparison.Ordinal) + 7).Status);
            Assert.Equal(GuardedQueryStatus.UnsupportedContext, GuardedLookup.Query(declarations, preprocessing.Conditions, uri, text.Length).Status);
        }
        [Fact]
        public void GuardedWorkspaceAdapterCapturesDependenciesAndRealOrigins()
        {
            string root = Path.Combine(Path.GetTempPath(), "shaderlab-guarded-workspace-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
            try
            {
                string header = Path.Combine(root, "common.hlsl"); File.WriteAllText(header, "#pragma once\nfloat shared;");
                string text = "#include \"common.hlsl\"\nfloat local;";
                string uri = new Uri(Path.Combine(root, "main.hlsl")).AbsoluteUri;
                var source = new ShaderLab.Text.TextSnapshot(text, 1); var store = new DocumentStore();
                var entry = GuardedEntry.Build(ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(source), uri, new WorkspaceFileProvider(store), new IncludeConfiguration(root));
                Assert.Empty(entry.Preprocessing.Limitations); Assert.True(entry.Snapshot.IsCurrent());
                var declarations = GuardedDeclarations.Build(entry.Preprocessing, entry.Snapshot, uri, source);
                Assert.Empty(declarations.Limitations);
                var shared = Assert.Single(declarations.Declarations, d => d.Symbol.Name == "shared");
                var original = shared.Composition.Original(shared.Symbol.Declaration);
                Assert.NotNull(original); Assert.Equal(new Uri(header).AbsoluteUri, original.Value.Uri);
                File.Delete(header); Assert.False(entry.Snapshot.IsCurrent());
                var missing = GuardedEntry.Build(ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(source), uri, new WorkspaceFileProvider(store), new IncludeConfiguration(root));
                Assert.NotEmpty(missing.Preprocessing.Limitations);
            }
            finally { Directory.Delete(root, true); }
        }
        [Fact]
        public void SplicedGuardAndIncludeNamesRetainPhysicalDefinitionLocations()
        {
            string root = Path.Combine(Path.GetTempPath(), "shaderlab-spliced-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
            try
            {
                string header = Path.Combine(root, "guard.hlsl");
                File.WriteAllText(header, "#ifn\\\ndef GUARD\n#def\\\nine GUARD\n#inc\\\nlude \"guard.hlsl\"\nfloat original;\n#end\\\nif");
                string text = "#inc\\\nlude \"guard.hlsl\"\nfloat f(){return original;}";
                string uri = new Uri(Path.Combine(root, "main.hlsl")).AbsoluteUri;
                var store = new DocumentStore(); store.Open(uri, "hlsl", text, 1); var analysis = new DocumentAnalysis(store.Get(uri)!);
                var capture = EntryDependencies.Capture(analysis, new WorkspaceFileProvider(store), new IncludeConfiguration(root), CancellationToken.None);
                Assert.Empty(capture.Limitations); Assert.NotNull(analysis.Guarded);
                var location = Assert.Single(HlslFeatureProvider.Definitions(analysis, text.LastIndexOf("original", StringComparison.Ordinal)));
                Assert.Equal(new Uri(header).AbsoluteUri, location.Uri); Assert.Equal(6, location.Range.Start.Line); Assert.Equal(6, location.Range.Start.Character);
            }
            finally { Directory.Delete(root, true); }
        }
        [Fact]
        public void NavigationUsesCapturedHeaderEvenAfterDiskChanges()
        {
            string root = Path.Combine(Path.GetTempPath(), "shaderlab-capture-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
            try
            {
                string header = Path.Combine(root, "value.hlsl"); File.WriteAllText(header, "float captured;");
                string text = "#include \"value.hlsl\"\nfloat f(){return captured;}";
                string uri = new Uri(Path.Combine(root, "main.hlsl")).AbsoluteUri;
                var store = new DocumentStore(); store.Open(uri, "hlsl", text, 1); var analysis = new DocumentAnalysis(store.Get(uri)!);
                var capture = EntryDependencies.Capture(analysis, new WorkspaceFileProvider(store), new IncludeConfiguration(root), CancellationToken.None);
                Assert.Empty(capture.Limitations);
                File.WriteAllText(header, "\n\nfloat changed;");
                var location = Assert.Single(HlslFeatureProvider.Definitions(analysis, text.LastIndexOf("captured", StringComparison.Ordinal)));
                Assert.Equal(0, location.Range.Start.Line); Assert.Equal(6, location.Range.Start.Character);
                Assert.False(capture.Snapshot.IsCurrent());
            }
            finally { Directory.Delete(root, true); }
        }
        [Fact]
        public void ConditionalFactsReachIncludesAndMutationInvalidatesThem()
        {
            string root = Path.Combine(Path.GetTempPath(), "shaderlab-facts-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
            try
            {
                File.WriteAllText(Path.Combine(root, "facts.hlsl"), "#if FEATURE\nfloat active;\n#else\nfloat inactive;\n#endif\n#undef FEATURE\n#define FEATURE 0\n");
                string text = "#if FEATURE\nfloat before;\n#else\nfloat other;\n#endif\n#include \"facts.hlsl\"\n#if FEATURE\nfloat wrong;\n#else\nfloat after;\n#endif";
                string uri = new Uri(Path.Combine(root, "main.hlsl")).AbsoluteUri;
                var store = new DocumentStore(); store.Open(uri, "hlsl", text, 1); var analysis = new DocumentAnalysis(store.Get(uri)!);
                var captured = EntryDependencies.Capture(analysis, new WorkspaceFileProvider(store), new IncludeConfiguration(root), CancellationToken.None);
                Assert.Empty(captured.Limitations); Assert.NotNull(analysis.Guarded);
                var declarations = analysis.Guarded!.Declarations;
                Assert.Contains(declarations, d => d.Symbol.Name == "after");
                Assert.DoesNotContain(declarations, d => d.Symbol.Name == "wrong");
                foreach (string name in new[] { "active", "inactive", "before", "other" }) { Assert.Contains(declarations, d => d.Symbol.Name == name); }
                var arena = analysis.GuardedConditions!;
                var before = declarations.Single(d => d.Symbol.Name == "before");
                var inactive = declarations.Single(d => d.Symbol.Name == "inactive");
                Assert.False(arena.IsSatisfiable(arena.And(before.Condition, inactive.Condition)));

            }
            finally { Directory.Delete(root, true); }
        }
        [Fact]
        public void MacroGeneratedDeclarationsNavigateToDocumentedOrigins()
        {
            string root = Path.Combine(Path.GetTempPath(), "shaderlab-generated-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
            try
            {
                string header = Path.Combine(root, "macros.hlsl");
                File.WriteAllText(header, "#define DECL(name) float name;\n#define FIXED float fixedName;\n#define JOIN(a,b) float a ## b;\n");
                string text = "#include \"macros.hlsl\"\nDECL(argumentName)\nFIXED\nJOIN(pasted,Name)\nfloat f(){return argumentName + fixedName + pastedName;}";
                string uri = new Uri(Path.Combine(root, "main.hlsl")).AbsoluteUri;
                var store = new DocumentStore(); store.Open(uri, "hlsl", text, 1); var analysis = new DocumentAnalysis(store.Get(uri)!);
                var captured = EntryDependencies.Capture(analysis, new WorkspaceFileProvider(store), new IncludeConfiguration(root), CancellationToken.None);
                Assert.Empty(captured.Limitations);
                var argument = Assert.Single(HlslFeatureProvider.Definitions(analysis, text.LastIndexOf("argumentName", StringComparison.Ordinal)));
                Assert.Equal(uri, argument.Uri); Assert.Equal(1, argument.Range.Start.Line); Assert.Equal(5, argument.Range.Start.Character); Assert.Equal(1, argument.Range.End.Line); Assert.Equal(17, argument.Range.End.Character);
                var replacement = Assert.Single(HlslFeatureProvider.Definitions(analysis, text.LastIndexOf("fixedName", StringComparison.Ordinal)));
                Assert.Equal(new Uri(header).AbsoluteUri, replacement.Uri); Assert.Equal(1, replacement.Range.Start.Line); Assert.Equal(20, replacement.Range.Start.Character); Assert.Equal(1, replacement.Range.End.Line); Assert.Equal(29, replacement.Range.End.Character);
                var pasted = Assert.Single(HlslFeatureProvider.Definitions(analysis, text.LastIndexOf("pastedName", StringComparison.Ordinal)));
                Assert.Equal(uri, pasted.Uri); Assert.Equal(3, pasted.Range.Start.Line); Assert.Equal(0, pasted.Range.Start.Character);
                // The paste maps to the invocation token, not a fictional editable name range.
                Assert.Equal(4, pasted.Range.End.Character);
            }
            finally { Directory.Delete(root, true); }
        }
        [Fact]
        public void SameHeaderUsesIndependentProgramMacroEnvironments()
        {
            string root = Path.Combine(Path.GetTempPath(), "shaderlab-variants-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
            try
            {
                string header = Path.Combine(root, "variant.hlsl");
                File.WriteAllText(header, "#if MODE\nfloat selected;\n#else\nfloat selected;\n#endif");
                string text = "Shader \"T\" { SubShader { Pass { HLSLPROGRAM\n#define MODE 1\n#include \"variant.hlsl\"\nfloat f(){return selected;}\nENDHLSL\n} Pass { HLSLPROGRAM\n#define MODE 0\n#include \"variant.hlsl\"\nfloat g(){return selected;}\nENDHLSL\n} } }";
                string uri = new Uri(Path.Combine(root, "main.shader")).AbsoluteUri;
                var store = new DocumentStore(); store.Open(uri, "shaderlab", text, 1); var analysis = new DocumentAnalysis(store.Get(uri)!);
                var captured = EntryDependencies.Capture(analysis, new WorkspaceFileProvider(store), new IncludeConfiguration(root), CancellationToken.None);
                Assert.Empty(captured.Limitations); Assert.Equal(2, analysis.GuardedEntries.Count);
                var first = Assert.Single(HlslFeatureProvider.Definitions(analysis, text.IndexOf("return selected", StringComparison.Ordinal) + 7));
                var second = Assert.Single(HlslFeatureProvider.Definitions(analysis, text.LastIndexOf("return selected", StringComparison.Ordinal) + 7));
                Assert.Equal(new Uri(header).AbsoluteUri, first.Uri); Assert.Equal(first.Uri, second.Uri);
                Assert.Equal(1, first.Range.Start.Line); Assert.Equal(3, second.Range.Start.Line);
            }
            finally { Directory.Delete(root, true); }
        }
        [Fact]
        public void ShaderSharedDeclarationsBindOnlyWithinApplicableProgramScopes()
        {
            string root = Path.Combine(Path.GetTempPath(), "shaderlab-pass-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
            try
            {
                string text = "Shader \"T\" { HLSLINCLUDE\nfloat shared;\nENDHLSL\n SubShader { Pass { HLSLPROGRAM\nfloat privateA; float f(){return shared + privateA;}\nENDHLSL\n } Pass { HLSLPROGRAM\nfloat g(){return shared + privateA;}\nENDHLSL\n } } }";
                string uri = new Uri(Path.Combine(root, "main.shader")).AbsoluteUri;
                var store = new DocumentStore(); store.Open(uri, "shaderlab", text, 1); var analysis = new DocumentAnalysis(store.Get(uri)!);
                var captured = EntryDependencies.Capture(analysis, new WorkspaceFileProvider(store), new IncludeConfiguration(root), CancellationToken.None);
                Assert.Empty(captured.Limitations); Assert.Equal(2, analysis.GuardedEntries.Count);
                var shared = Assert.Single(HlslFeatureProvider.Definitions(analysis, text.LastIndexOf("shared", StringComparison.Ordinal)));
                Assert.Equal(uri, shared.Uri); Assert.Equal(1, shared.Range.Start.Line);
                Assert.Empty(HlslFeatureProvider.Definitions(analysis, text.LastIndexOf("privateA", StringComparison.Ordinal)));
                Assert.Contains("shared", HlslFeatureProvider.Hover(analysis, text.LastIndexOf("shared", StringComparison.Ordinal))!.Contents.Value);
                Assert.Contains(HlslFeatureProvider.Completion(analysis, text.LastIndexOf("shared", StringComparison.Ordinal) + 3), item => item.Label == "shared");
            }
            finally { Directory.Delete(root, true); }
        }
        [Fact]
        public void GuardOnceAndConditionalIncludesBindToOriginalFiles()
        {
            string root = Path.Combine(Path.GetTempPath(), "shaderlab-composed-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
            try
            {
                string header = Path.Combine(root, "common.hlsl");
                File.WriteAllText(header, "#ifndef COMMON_GUARD\n#define COMMON_GUARD\n#include \"common.hlsl\"\nfloat shared;\n#endif");
                string once = Path.Combine(root, "once.hlsl"); File.WriteAllText(once, "#pragma once\n#include \"once.hlsl\"\nfloat onceValue;");
                string text = "#include \"common.hlsl\"\n#include \"common.hlsl\"\n#include \"once.hlsl\"\n#include \"once.hlsl\"\nfloat f(){ return shared + onceValue; }";
                string uri = new Uri(Path.Combine(root, "main.hlsl")).AbsoluteUri;
                var store = new DocumentStore(); store.Open(uri, "hlsl", text, 1);
                var analysis = new DocumentAnalysis(store.Get(uri)!);
                var capture = EntryDependencies.Capture(analysis, new WorkspaceFileProvider(store), new IncludeConfiguration(root), CancellationToken.None);
                Assert.Empty(capture.Limitations); Assert.NotNull(analysis.Guarded);
                Assert.Single(analysis.Guarded!.Declarations, d => d.Symbol.Name == "shared");
                var definitions = HlslFeatureProvider.Definitions(analysis, text.LastIndexOf("shared", StringComparison.Ordinal));
                Assert.Equal(new Uri(header).AbsoluteUri, Assert.Single(definitions).Uri);
                Assert.Equal(new Uri(once).AbsoluteUri, Assert.Single(HlslFeatureProvider.Definitions(analysis, text.LastIndexOf("onceValue", StringComparison.Ordinal))).Uri);
            }
            finally { Directory.Delete(root, true); }
        }
        [Fact]
        public void CursorBoundariesAndOrdinaryFeatureConditionalsStayAccurate()
        {
            string root = Path.Combine(Path.GetTempPath(), "shaderlab-boundaries-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
            try
            {
                File.WriteAllText(Path.Combine(root, "conditional.hlsl"), "#ifndef FEATURE\n#define FEATURE\nfloat enabled;\n#else\nfloat disabled;\n#endif");
                string text = "#include \"conditional.hlsl\"\nstruct S {float member;}; float value; float f(){ S s; return value ; s.";
                string uri = new Uri(Path.Combine(root, "main.hlsl")).AbsoluteUri;
                var store = new DocumentStore(); store.Open(uri, "hlsl", text, 1); var analysis = new DocumentAnalysis(store.Get(uri)!);
                var captured = EntryDependencies.Capture(analysis, new WorkspaceFileProvider(store), new IncludeConfiguration(root), CancellationToken.None);
                Assert.Equal(ShaderLab.Preprocessing.GuardedAnalysisStatus.Incomplete, Assert.Single(analysis.RoutedEntries).Analysis.Status);
                Assert.Equal(2, analysis.Composed.Count);
                Assert.Contains(analysis.Composed, c => c.Analysis.Semantics.Symbols.Any(s => s.Name == "enabled"));
                Assert.Contains(analysis.Composed, c => c.Analysis.Semantics.Symbols.Any(s => s.Name == "disabled"));
                Assert.Contains(HlslFeatureProvider.Completion(analysis, text.Length), item => item.Label == "member");
                int space = text.LastIndexOf("value", StringComparison.Ordinal) + "value".Length;
                Assert.Empty(HlslFeatureProvider.Definitions(analysis, space)); Assert.Null(HlslFeatureProvider.Hover(analysis, space));
                int endOfPrefix = text.IndexOf("return value", StringComparison.Ordinal) + "return val".Length;
                Assert.Contains(HlslFeatureProvider.Completion(analysis, endOfPrefix), item => item.Label == "value");
            }
            finally { Directory.Delete(root, true); }
        }
        [Fact]
        public void UnknownIncludeBranchesReturnTwoDefinitionsWithoutMergingScopes()
        {
            string root = Path.Combine(Path.GetTempPath(), "shaderlab-alternatives-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
            try
            {
                File.WriteAllText(Path.Combine(root, "a.hlsl"), "float choice;"); File.WriteAllText(Path.Combine(root, "b.hlsl"), "float choice;");
                string text = "#if VARIANT\n#include \"a.hlsl\"\n#else\n#include \"b.hlsl\"\n#endif\nfloat f(){return choice;}";
                string uri = new Uri(Path.Combine(root, "main.hlsl")).AbsoluteUri;
                var store = new DocumentStore(); store.Open(uri, "hlsl", text, 1); var analysis = new DocumentAnalysis(store.Get(uri)!);
                var capture = EntryDependencies.Capture(analysis, new WorkspaceFileProvider(store), new IncludeConfiguration(root), CancellationToken.None);
                Assert.Empty(capture.Limitations); Assert.NotNull(analysis.Guarded);
                Assert.Equal(2, HlslFeatureProvider.Definitions(analysis, text.LastIndexOf("choice", StringComparison.Ordinal)).Count);
            }
            finally { Directory.Delete(root, true); }
        }
    }
}
