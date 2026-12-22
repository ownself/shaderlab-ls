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
        [InlineData(false, 0)]
        [InlineData(false, 2)]
        [InlineData(false, 5)]
        [InlineData(true, 0)]
        [InlineData(true, 2)]
        [InlineData(true, 5)]
        public void CompleteCallIdentifierOffersPrefixSiblingsAtBothEndpoints(bool shader, int length)
        {
            var f = Capture("struct S {float field; int fields; float other;};\nS make();\nfloat use(){return make().field;}", shader);
            int start = f.Offset - 1, cursor = start + length;
            var result = GuardedLookup.CompleteMembers(f.Route.Analysis, f.Route.Conditions, f.Analysis.Document.Uri, cursor, "field".Substring(0, length));
            Assert.Equal(GuardedQueryStatus.Resolved, result.Status);
            Assert.Equal(length == 0 ? new[] { "field", "fields", "other" } : new[] { "field", "fields" }, result.Candidates.Select(c => c.Symbol.Name).OrderBy(n => n).ToArray());
            Assert.Equal(result.Candidates.Count, HlslFeatureProvider.Completion(f.Analysis, cursor).Count);
            Assert.False(f.Route.CompatibilityAttempted);
        }
        [Theory]
        [InlineData("struct S {float field; int fields;};\nS make();\nfloat use(){return make().fizzle;}", "f", GuardedQueryStatus.Resolved)]
        [InlineData("struct S {float field;};\nS make();\nfloat use(){return make().typo;}", "t", GuardedQueryStatus.NoBinding)]
        [InlineData("struct S {};\nS make();\nfloat use(){return make().field;}", "", GuardedQueryStatus.NoBinding)]
        [InlineData("struct S {float field;};\nS make(float x);\nfloat use(){return make().field;}", "f", GuardedQueryStatus.NoBinding)]
        [InlineData("struct S {float field;};\nS make(); S make();\nfloat use(){return make().field;}", "f", GuardedQueryStatus.UnknownContext)]
        [InlineData("float make();\nfloat use(){return make().field;}", "f", GuardedQueryStatus.UnknownContext)]
        [InlineData("float use(){return missing().field;}", "f", GuardedQueryStatus.UnknownContext)]
        [InlineData("struct S {float field;};\n#define MAKE make\nS make();\nfloat use(){return MAKE().field;}", "f", GuardedQueryStatus.UnknownContext)]
        public void CompleteCallUsesReturnCoverageNotTheExistingFullSpelling(string body, string prefix, GuardedQueryStatus status)
        {
            var f = Capture(body);
            int sourceStart = f.Analysis.Document.Snapshot.Text.LastIndexOf(".", StringComparison.Ordinal) + 1;
            var result = GuardedLookup.CompleteMembers(f.Route.Analysis, f.Route.Conditions, f.Analysis.Document.Uri, sourceStart + prefix.Length, prefix);
            Assert.Equal(status, result.Status);
            if (status != GuardedQueryStatus.Resolved) { Assert.Empty(result.Candidates); }
            Assert.False(f.Route.CompatibilityAttempted);
        }
        [Theory]
        [InlineData("struct S {float field;};\nfloat use(){struct S {int wrong;}; S make(); return make().field;}")]
        [InlineData("struct S {float field;};\n#if FEATURE\nS make();\n#else\nMissing make();\n#endif\nfloat use(){return make().field;}")]
        public void CompleteCallDoesNotSubstituteRootNamesForUnmappedOrUnknownReturnIdentity(string body)
        {
            var f = Capture(body);
            var result = GuardedLookup.CompleteMembers(f.Route.Analysis, f.Route.Conditions, f.Analysis.Document.Uri, f.Offset, "f");
            Assert.Equal(GuardedQueryStatus.UnknownContext, result.Status);
            Assert.Empty(result.Candidates);
            Assert.Empty(HlslFeatureProvider.Completion(f.Analysis, f.Offset));
            Assert.False(f.Route.CompatibilityAttempted);
        }
        [Fact]
        public void CompleteConditionalFieldsPreserveTypesAndUseDeclarationContext()
        {
            var f = Capture("struct S {\n#if FEATURE\nfloat field;\n#else\nint field;\n#endif\nint fields;};\nS make(float x);\nfloat use(){struct S {float wrong;}; return make(1).field;}");
            var items = HlslFeatureProvider.Completion(f.Analysis, f.Offset);
            Assert.Equal("float | int", Assert.Single(items, i => i.Label == "field").Detail);
            Assert.Contains(items, i => i.Label == "fields");
            Assert.DoesNotContain(items, i => i.Label == "wrong");
            Assert.False(f.Route.CompatibilityAttempted);
        }
        [Theory]
        [InlineData("float2", "float2 v;", "v")]
        [InlineData("float2x3", "float2x3 v;", "v")]
        [InlineData("float", "float v;", "v + 1")]
        [InlineData("float2", "float2 v;", "normalize(v)")]
        [InlineData("S", "S v;", "v")]
        [InlineData("Texture2D<float4>", "Texture2D<float4> v;", "v")]
        public void CompleteCallReusesNormalArgumentApplicability(string parameter, string declaration, string argument)
        {
            var f = Capture("struct S {float value;};\nstruct R {float field; int fields;};\nR make(" + parameter + " v);\n" + declaration + " float use(){return make(" + argument + ").field;}");
            var result = GuardedLookup.CompleteMembers(f.Route.Analysis, f.Route.Conditions, f.Analysis.Document.Uri, f.Offset, "f");
            Assert.Equal(GuardedQueryStatus.Resolved, result.Status);
            Assert.Equal(new[] { "field", "fields" }, result.Candidates.Select(c => c.Symbol.Name).OrderBy(n => n).ToArray());
        }
        [Fact]
        public void CompleteCallReusesFixedArrayArgumentApplicability()
        {
            var f = Capture("struct S {float field; int fields;};\nS make(float v[2]);\nfloat v[2]; float use(){return make(v).field;}");
            Assert.Equal(new[] { "field", "fields" }, HlslFeatureProvider.Completion(f.Analysis, f.Offset).Select(i => i.Label).OrderBy(n => n).ToArray());
        }
        [Theory]
        [InlineData("#define ARG 1\n", "make(ARG).field")]
        [InlineData("#define MEMBER field\n", "make(1).MEMBER")]
        [InlineData("#define DOT .\n", "make(1) DOT field")]
        [InlineData("#define CAT(a,b) a##b\n", "make(1).CAT(fi,eld)")]
        public void CompleteCallRejectsMacroMemberProvenance(string macro, string expression)
        {
            var f = Capture("struct S {float field;};\nS make(float x);\n" + macro + "float use(){return " + expression + ";}");
            string text = f.Analysis.Document.Snapshot.Text;
            int cursor = expression.Contains("MEMBER", StringComparison.Ordinal) ? text.LastIndexOf("MEMBER", StringComparison.Ordinal)
                : expression.Contains("CAT", StringComparison.Ordinal) ? text.LastIndexOf("CAT", StringComparison.Ordinal)
                : text.LastIndexOf("field", StringComparison.Ordinal);
            var result = GuardedLookup.CompleteMembers(f.Route.Analysis, f.Route.Conditions, f.Analysis.Document.Uri, cursor, "");
            Assert.Equal(GuardedQueryStatus.UnknownContext, result.Status);
            Assert.Empty(result.Candidates);
        }
        [Theory]
        [InlineData("MEMBER", 0)]
        [InlineData("MEMBER", 3)]
        [InlineData("MEMBER", 6)]
        [InlineData("M", 0)]
        [InlineData("M", 1)]
        public void CompleteCallRecognizesUncertifiedMacroInvocationAcrossOriginalTokenWidth(string macroName, int prefixLength)
        {
            var f = Capture("// 😀 UTF-16\nstruct S {float field; int fields;};\nS make(float x);\n#define " + macroName + " field\nfloat use(){return make(1)." + macroName + ";}");
            string text = f.Analysis.Document.Snapshot.Text;
            int start = text.LastIndexOf(macroName, StringComparison.Ordinal);
            int cursor = start + prefixLength;
            var result = GuardedLookup.CompleteMembers(f.Route.Analysis, f.Route.Conditions, f.Analysis.Document.Uri, cursor, macroName.Substring(0, prefixLength));
            Assert.Equal(GuardedQueryStatus.UnknownContext, result.Status);
            Assert.Empty(result.Candidates);
            Assert.Empty(HlslFeatureProvider.Completion(f.Analysis, cursor));
            Assert.False(f.Route.CompatibilityAttempted);
        }
        [Fact]
        public void CompleteCallUsesUtf16OffsetsAndRejectsIncorrectPrefix()
        {
            var f = Capture("// 😀 UTF-16\nstruct S {float field; int fields;};\nS make();\nfloat use(){return make(/*comment*/).field;}");
            Assert.Equal(2, HlslFeatureProvider.Completion(f.Analysis, f.Offset).Count);
            var result = GuardedLookup.CompleteMembers(f.Route.Analysis, f.Route.Conditions, f.Analysis.Document.Uri, f.Offset, "x");
            Assert.Equal(GuardedQueryStatus.UnknownContext, result.Status);
            Assert.Empty(result.Candidates);
        }
        [Fact]
        public void SharedCallCompletionSuppressesKnownConsumerWhenActualOtherConsumerIsUnsupported()
        {
            string text = "Shader \"T\" { HLSLINCLUDE\nstruct S {float field; int fields;}; S make();\nfloat helper(){return make().field;}\nENDHLSL\nSubShader { Pass { HLSLPROGRAM\nfloat a;\nENDHLSL\n} Pass { HLSLPROGRAM\nstruct Bad { Missing field; };\nENDHLSL\n} } }";
            string uri = "file:///shared-call-unsupported.shader";
            var store = new ShaderLab.Workspaces.DocumentStore(); store.Open(uri, "shaderlab", text, 1);
            var analysis = new DocumentAnalysis(store.Get(uri)!);
            EntryDependencies.Capture(analysis, new ShaderLab.Workspaces.WorkspaceFileProvider(store), new ShaderLab.Workspaces.IncludeConfiguration(System.IO.Path.GetTempPath()), CancellationToken.None);
            Assert.Equal(2, analysis.RoutedEntries.Count);
            var known = Assert.Single(analysis.RoutedEntries, r => r.Analysis.Status == ShaderLab.Preprocessing.GuardedAnalysisStatus.Accepted);
            Assert.Single(analysis.RoutedEntries, r => r.Analysis.Status == ShaderLab.Preprocessing.GuardedAnalysisStatus.Unsupported);
            var initialCompatibility = analysis.RoutedEntries.Select(r => r.CompatibilityAttempted).ToArray();
            int offset = text.IndexOf("make().field", StringComparison.Ordinal) + "make().f".Length;
            Assert.Equal(GuardedQueryStatus.Resolved, GuardedLookup.CompleteMembers(known.Analysis, known.Conditions, uri, offset, "f").Status);
            Assert.Empty(HlslFeatureProvider.Completion(analysis, offset));
            Assert.Equal(initialCompatibility, analysis.RoutedEntries.Select(r => r.CompatibilityAttempted).ToArray());
        }
        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        public void OptionalInvocationIndexFailurePreservesOrdinaryAnalysisAndUnrelatedCompletion(int completionWork)
        {
            var f = Capture("struct S {float field; int fields;};\nS make();\n#define MEMBER field\nfloat use(S input){float a=input.field; float b=make().field; return make().MEMBER;}", false);
            var source = f.Analysis.Document.Snapshot;
            string uri = f.Analysis.Document.Uri, text = source.Text;
            var input = ShaderLab.Preprocessing.GuardedPreprocessor.Process(ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(source), uri);
            var snapshot = new ShaderLab.Workspaces.DependencySnapshot(new ShaderLab.Workspaces.WorkspaceFileProvider(new ShaderLab.Workspaces.DocumentStore()));
            var declarations = GuardedDeclarations.BuildStructuralCore(input, snapshot, uri, source, CancellationToken.None, 200000,
                maximumCallSiteWork: 100000, maximumCompletionSiteWork: completionWork);
            Assert.Equal(ShaderLab.Preprocessing.GuardedAnalysisStatus.Accepted, declarations.Status);
            Assert.Equal(GuardedQueryStatus.BudgetExceeded, declarations.CallSites!.CompletionIndexStatus);
            var view = f.Analysis.GuardedView(declarations, input.Conditions);
            int exact = text.IndexOf("input.field", StringComparison.Ordinal) + "input.".Length;
            Assert.NotEmpty(HlslFeatureProvider.Definitions(view, exact));
            Assert.NotNull(HlslFeatureProvider.Hover(view, exact));
            Assert.Equal(GuardedQueryStatus.Resolved, GuardedLookup.CompleteMembers(declarations, input.Conditions, uri, exact + 1, "f").Status);
            int call = text.IndexOf("make().field", StringComparison.Ordinal) + "make().".Length;
            Assert.Equal(GuardedQueryStatus.Resolved, GuardedLookup.CompleteMembers(declarations, input.Conditions, uri, call + 1, "f").Status);
            int invocation = text.LastIndexOf("MEMBER", StringComparison.Ordinal);
            var failed = GuardedLookup.CompleteMembers(declarations, input.Conditions, uri, invocation, "");
            Assert.Equal(GuardedQueryStatus.BudgetExceeded, failed.Status); Assert.Empty(failed.Candidates);
            Assert.Throws<GuardedQueryBudgetException>(() => HlslFeatureProvider.Completion(view, invocation));
            Assert.False(f.Route.CompatibilityAttempted);
            Assert.Throws<OperationCanceledException>(() => GuardedCallMembers.Complete(declarations, input.Conditions, uri, invocation, "", CancellationToken.None, new GuardedCallBudget(new CancellationToken(true))));
            using var cancellation = new CancellationTokenSource();
            Assert.Throws<OperationCanceledException>(() => GuardedCallMembers.Complete(declarations, input.Conditions, uri, invocation, "", cancellation.Token,
                new GuardedCallBudget(cancellation.Token, checkpoint: work => { if (work == 5) { cancellation.Cancel(); } })));
            Assert.Throws<GuardedQueryBudgetException>(() => GuardedCallMembers.Complete(declarations, input.Conditions, uri, invocation, "", CancellationToken.None, new GuardedCallBudget(CancellationToken.None, 1)));
            Assert.Throws<OperationCanceledException>(() => GuardedCallSites.Build(declarations.Regions, new CancellationToken(true), maximumCompletionWork: 0));
        }
        [Fact]
        public void CompleteCallBudgetBoundariesAndCancellationAreAtomic()
        {
            var f = Capture("struct S {float field; int fields;};\nS make();\nfloat use(){return make().field;}");
            GuardedQueryResult? Run(GuardedCallBudget budget) => GuardedCallMembers.Complete(f.Route.Analysis, f.Route.Conditions, f.Analysis.Document.Uri, f.Offset, "f", CancellationToken.None, budget);
            var measured = new GuardedCallBudget(CancellationToken.None);
            Assert.Equal(GuardedQueryStatus.Resolved, Run(measured)!.Status);
            Assert.Equal(GuardedQueryStatus.Resolved, Run(new GuardedCallBudget(CancellationToken.None, measured.Work))!.Status);
            Assert.Throws<GuardedQueryBudgetException>(() => Run(new GuardedCallBudget(CancellationToken.None, measured.Work - 1)));
            Assert.Equal(GuardedQueryStatus.Resolved, Run(new GuardedCallBudget(CancellationToken.None, factLimit: measured.Facts, candidateLimit: measured.Candidates))!.Status);
            Assert.Throws<GuardedQueryBudgetException>(() => Run(new GuardedCallBudget(CancellationToken.None, candidateLimit: measured.Candidates - 1)));
            Assert.Throws<GuardedQueryBudgetException>(() => Run(new GuardedCallBudget(CancellationToken.None, factLimit: measured.Facts - 1)));
            using var canceled = new CancellationTokenSource();
            Assert.Throws<OperationCanceledException>(() => Run(new GuardedCallBudget(canceled.Token, checkpoint: work => { if (work == measured.Work / 2) { canceled.Cancel(); } })));
        }
    }
}
