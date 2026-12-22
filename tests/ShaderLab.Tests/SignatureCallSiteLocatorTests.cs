using System;
using System.IO;
using System.Linq;
using System.Threading;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.Preprocessing;
using ShaderLab.Text;
using ShaderLab.Workspaces;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class SignatureCallSiteLocatorTests
    {
        private sealed class Fixture
        {
            internal Fixture(string source, bool shader = false)
            {
                string text = shader ? "Shader \"T\" { SubShader { Pass {\nHLSLPROGRAM\n" + source + "\nENDHLSL\n} } }" : source;
                Uri = new Uri(Path.Combine(Path.GetTempPath(), shader ? "signature-location.shader" : "signature-location.hlsl")).AbsoluteUri;
                var store = new DocumentStore(); store.Open(Uri, shader ? "shaderlab" : "hlsl", text, 1);
                var analysis = new DocumentAnalysis(store.Get(Uri)!);
                EntryDependencies.Capture(analysis, new WorkspaceFileProvider(store), new IncludeConfiguration(Path.GetTempPath()), CancellationToken.None);
                Entry = Assert.Single(analysis.RoutedEntries); Source = new TextSnapshot(text, 1);
            }
            internal string Uri { get; }
            internal TextSnapshot Source { get; }
            internal RoutedHlslEntry Entry { get; }
            internal SignatureLocationResult At(int offset, GuardedCallBudget? budget = null)
                => SignatureCallSiteLocator.Locate(Entry, Uri, Source, offset, budget ?? new GuardedCallBudget(CancellationToken.None));
            internal int Position(string text) => Source.Text.LastIndexOf(text, StringComparison.Ordinal);
        }
        private static SignatureCallSite Located(SignatureLocationResult result)
        { Assert.Equal(SignatureLocationStatus.Located, result.Status); return Assert.Single(result.Sites); }
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void RealSourceWhitespaceAndExactBoundaries(bool shader)
        {
            var f = new Fixture("float f(int x, int y);\nfloat use(){return f( 1, \r\n 2 );}", shader);
            Assert.Equal(GuardedAnalysisStatus.Accepted, f.Entry.Analysis.Status);
            int open = f.Position("f( 1") + 1, comma = f.Position(", \r"), close = f.Position(");");
            Assert.Equal(SignatureLocationStatus.NoCall, f.At(open).Status);
            var first = Located(f.At(open + 1)); Assert.Equal(0, first.ActiveParameter);
            Assert.Same(f.Entry, first.Entry); Assert.Same(f.Entry.Conditions, first.Conditions);
            Assert.Contains(first.Region, f.Entry.Analysis.Regions); Assert.Equal("f", first.Identifier.Text);
            Assert.NotNull(first.Binding); Assert.Equal(2, first.Arguments.Count);
            Assert.Equal(0, Located(f.At(comma)).ActiveParameter);
            Assert.Equal(1, Located(f.At(comma + 1)).ActiveParameter);
            Assert.Equal(1, Located(f.At(comma + 3)).ActiveParameter);
            Assert.Equal(1, Located(f.At(close)).ActiveParameter);
            Assert.Equal(open + 1, first.CursorInterval.Start); Assert.Equal(close, first.CursorInterval.End);
            Assert.Equal(SignatureLocationStatus.NoCall, f.At(close + 1).Status);
            Assert.False(f.Entry.CompatibilityAttempted);
        }
        [Fact]
        public void ZeroArgumentWhitespaceIsARealCursorInterval()
        {
            var f = new Fixture("float f(); float use(){return f(  );}");
            var site = Located(f.At(f.Position("  )") + 1));
            Assert.Empty(site.Arguments); Assert.Empty(site.Commas); Assert.Equal(0, site.ActiveParameter);
        }
        [Fact]
        public void NestedSelectionAndDirectCommasAreIndependentOfArgumentInference()
        {
            var f = new Fixture("float outer(float x,int y); float inner(int a,int b); float use(){return outer(inner(1, 2), 3);}");
            int innerClose = f.Position("), 3");
            var inner = Located(f.At(f.Position(" 2"))); Assert.Equal("inner", inner.Identifier.Text); Assert.Equal(1, inner.ActiveParameter);
            Assert.Equal("inner", Located(f.At(innerClose)).Identifier.Text);
            var outer = Located(f.At(innerClose + 1)); Assert.Equal("outer", outer.Identifier.Text); Assert.Equal(0, outer.ActiveParameter);
            Assert.Equal(1, Located(f.At(innerClose + 2)).ActiveParameter); Assert.Single(outer.Commas);
        }
        [Fact]
        public void UnsupportedInnerMemberCallCannotFallBackToOuter()
        {
            var f = new Fixture("float outer(float x); float use(){return outer(obj.method( 1 ));}");
            var result = f.At(f.Position(" 1"));
            Assert.Equal(SignatureLocationStatus.Unsupported, result.Status); Assert.Empty(result.Sites);
        }
        [Fact]
        public void CommentsAndParenthesizedCommasDoNotAdvanceOuterSlot()
        {
            var f = new Fixture("float f(int a,int b); float use(){return f((1,2) /* , , */ , // ,\r\n 3);}");
            Assert.Equal(0, Located(f.At(f.Position("/* ,") + 4)).ActiveParameter);
            var site = Located(f.At(f.Position(" 3"))); Assert.Equal(1, site.ActiveParameter); Assert.Single(site.Commas);
        }
        [Theory]
        [InlineData("#define F f\n", "F( 1 )")]
        [InlineData("#define CALL(x) f(x)\n", "CALL( 1 )")]
        [InlineData("#define X 1\n", "f( X )")]
        public void MacroCallOrArgumentAnchorsAreRejected(string definitions, string call)
        {
            var f = new Fixture(definitions + "float f(int x); float use(){return " + call + ";}");
            var result = f.At(f.Position(" )"));
            Assert.NotEqual(SignatureLocationStatus.Located, result.Status); Assert.Empty(result.Sites);
        }
        [Fact]
        public void DeclarationMacroDoesNotRejectAnOrdinaryCall()
        {
            var f = new Fixture("#define TYPE float\nTYPE f(int x); float use(){return f( 1 );}");
            Assert.Equal("f", Located(f.At(f.Position(" 1"))).Identifier.Text);
        }
        [Fact]
        public void Utf16AndRepeatedQueriesPreserveOriginalSyntax()
        {
            var f = new Fixture("// \U0001F600\r\nfloat f(int x); float use(){return f( /* \U0001F600 , */ 1 );}");
            int offset = f.Position(" 1"); var first = Located(f.At(offset));
            string expanded = first.Region.Composition.Semantics.Parse.Lex.Source.Document.Text;
            var elements = first.Call.Elements.ToArray();
            var again = Located(f.At(offset)); Assert.Same(first.Call, again.Call);
            Assert.Equal(elements, again.Call.Elements.ToArray());
            Assert.Equal(expanded, again.Region.Composition.Semantics.Parse.Lex.Source.Document.Text);
            Assert.Equal(f.Position("f( /*") + 2, first.CursorInterval.Start);
        }
        [Fact]
        public void WrongUriAndAlteredSourceDoNotPublishSites()
        {
            var f = new Fixture("float f(int x); float use(){return f( 1 );}"); int offset = f.Position(" 1");
            var wrong = SignatureCallSiteLocator.Locate(f.Entry, "file:///other.hlsl", f.Source, offset, new GuardedCallBudget(CancellationToken.None));
            Assert.Equal(SignatureLocationStatus.NoCall, wrong.Status); Assert.Empty(wrong.Sites);
            var changed = new TextSnapshot(f.Source.Text.Replace("f( 1", "g( 1"), 2);
            var stale = SignatureCallSiteLocator.Locate(f.Entry, f.Uri, changed, offset, new GuardedCallBudget(CancellationToken.None));
            Assert.Equal(SignatureLocationStatus.Unsupported, stale.Status); Assert.Empty(stale.Sites);
        }
        [Fact]
        public void IndependentProgramsRetainTheirActualEntryIdentity()
        {
            string text = "Shader \"T\" { SubShader { Pass { HLSLPROGRAM\nfloat f(int x); float use(){return f( 1 );}\nENDHLSL\n} Pass { HLSLPROGRAM\nfloat f(float x); float use(){return f( 2 );}\nENDHLSL\n} } }";
            string uri = new Uri(Path.Combine(Path.GetTempPath(), "signature-programs.shader")).AbsoluteUri;
            var store = new DocumentStore(); store.Open(uri, "shaderlab", text, 1); var analysis = new DocumentAnalysis(store.Get(uri)!);
            EntryDependencies.Capture(analysis, new WorkspaceFileProvider(store), new IncludeConfiguration(Path.GetTempPath()), CancellationToken.None);
            Assert.Equal(2, analysis.RoutedEntries.Count); var source = new TextSnapshot(text, 1);
            int firstOffset = text.IndexOf(" 1", StringComparison.Ordinal), secondOffset = text.IndexOf(" 2", StringComparison.Ordinal);
            var first = Located(SignatureCallSiteLocator.Locate(analysis.RoutedEntries[0], uri, source, firstOffset, new GuardedCallBudget(CancellationToken.None)));
            var second = Located(SignatureCallSiteLocator.Locate(analysis.RoutedEntries[1], uri, source, secondOffset, new GuardedCallBudget(CancellationToken.None)));
            Assert.NotSame(first.Entry, second.Entry); Assert.NotSame(first.Conditions, second.Conditions);
            Assert.NotSame(first.Call, second.Call);
            Assert.Equal(SignatureLocationStatus.NoCall, SignatureCallSiteLocator.Locate(first.Entry, uri, source, secondOffset, new GuardedCallBudget(CancellationToken.None)).Status);
        }
        [Fact]
        public void WorkLimitAndCancellationDiscardAllStagedSites()
        {
            var f = new Fixture("float f(int x); float use(){return f( 1 );}\nfloat later(){return f(2);}"); int offset = f.Position(" 1");
            var measured = new GuardedCallBudget(CancellationToken.None); Located(f.At(offset, measured));
            var exhausted = f.At(offset, new GuardedCallBudget(CancellationToken.None, workLimit: measured.Work - 1));
            Assert.Equal(SignatureLocationStatus.BudgetExceeded, exhausted.Status); Assert.Empty(exhausted.Sites);
            Located(f.At(offset, new GuardedCallBudget(CancellationToken.None, workLimit: measured.Work)));
            using var cancellation = new CancellationTokenSource();
            Assert.Throws<OperationCanceledException>(() => f.At(offset, new GuardedCallBudget(cancellation.Token,
                checkpoint: work => { if (work == measured.Work - 1) { cancellation.Cancel(); } })));
            Assert.Throws<OperationCanceledException>(() => f.At(offset, new GuardedCallBudget(new CancellationToken(canceled: true))));
            Assert.Equal(SignatureLocationStatus.BudgetExceeded, f.At(offset, new GuardedCallBudget(CancellationToken.None, workLimit: 0)).Status);
        }
        [Fact]
        public void CandidateAndFactLimitsAreEnforcedForSingleSite()
        {
            var f = new Fixture("float f(int x); float use(){return f( 1 );}"); int offset = f.Position(" 1");
            Located(f.At(offset, new GuardedCallBudget(CancellationToken.None, candidateLimit: 1, factLimit: 1)));
            var noCandidates = f.At(offset, new GuardedCallBudget(CancellationToken.None, candidateLimit: 0));
            Assert.Equal(SignatureLocationStatus.BudgetExceeded, noCandidates.Status); Assert.Empty(noCandidates.Sites);
            var noFacts = f.At(offset, new GuardedCallBudget(CancellationToken.None, factLimit: 0));
            Assert.Equal(SignatureLocationStatus.BudgetExceeded, noFacts.Status); Assert.Empty(noFacts.Sites);
        }
        private static void AssertTwoSiteBudgetBoundaries(Func<GuardedCallBudget, SignatureLocationResult> query)
        {
            var exact = query(new GuardedCallBudget(CancellationToken.None, candidateLimit: 2, factLimit: 2));
            Assert.Equal(SignatureLocationStatus.Located, exact.Status); Assert.Equal(2, exact.Sites.Count);
            foreach (int candidateLimit in new[] { 0, 1 })
            {
                var exhausted = query(new GuardedCallBudget(CancellationToken.None, candidateLimit: candidateLimit));
                Assert.Equal(SignatureLocationStatus.BudgetExceeded, exhausted.Status); Assert.Empty(exhausted.Sites);
            }
            foreach (int factLimit in new[] { 0, 1 })
            {
                var exhausted = query(new GuardedCallBudget(CancellationToken.None, factLimit: factLimit));
                Assert.Equal(SignatureLocationStatus.BudgetExceeded, exhausted.Status); Assert.Empty(exhausted.Sites);
            }
        }
        [Fact]
        public void ConditionalExpansionsAreNotDeduplicatedByOriginalSpan()
        {
            var f = new Fixture("#if FEATURE\n#define TYPE float\n#else\n#define TYPE int\n#endif\nTYPE use(){return f( 1 );}");
            var result = f.At(f.Position(" 1")); Assert.Equal(SignatureLocationStatus.Located, result.Status);
            Assert.Equal(2, result.Sites.Count);
            Assert.NotSame(result.Sites[0].Region, result.Sites[1].Region);
            Assert.Equal(result.Sites[0].CursorInterval, result.Sites[1].CursorInterval);
            Assert.NotSame(result.Sites[0].Call, result.Sites[1].Call);
            AssertTwoSiteBudgetBoundaries(budget => f.At(f.Position(" 1"), budget));
        }
        [Theory]
        [InlineData("#define DUP(x) f(x,x)\n", "DUP(1)")]
        [InlineData("#define SWAP(x,y) f(y,x)\n", "SWAP(1,2)")]
        [InlineData("#define JOIN(a,b) a ## b\n", "JOIN(f,oo)(1)")]
        public void DuplicatedReorderedAndPastedCallProvenanceCannotPublish(string definitions, string call)
        {
            var f = new Fixture(definitions + "float f(int a,int b); float foo(int a); float use(){return " + call + ";}");
            var result = f.At(f.Position("1")); Assert.NotEqual(SignatureLocationStatus.Located, result.Status); Assert.Empty(result.Sites);
        }
        [Fact]
        public void IncludedSourceUsesItsOwnUriAndKeepsIncludeInstances()
        {
            string directory = Path.Combine(Path.GetTempPath(), "signature-includes");
            string uri = new Uri(Path.Combine(directory, "main.shader")).AbsoluteUri;
            string headerUri = new Uri(Path.Combine(directory, "calls.hlsl")).AbsoluteUri;
            string header = "float use(){return f( 1 );}";
            string text = "Shader \"T\" { SubShader { Pass { HLSLPROGRAM\nfloat f(int x);\n#include \"calls.hlsl\"\n#include \"calls.hlsl\"\nENDHLSL\n} } }";
            var store = new DocumentStore(); store.Open(uri, "shaderlab", text, 1); store.Open(headerUri, "hlsl", header, 1);
            var analysis = new DocumentAnalysis(store.Get(uri)!);
            EntryDependencies.Capture(analysis, new WorkspaceFileProvider(store), new IncludeConfiguration(directory), CancellationToken.None);
            var entry = Assert.Single(analysis.RoutedEntries);
            var result = SignatureCallSiteLocator.Locate(entry, headerUri, new TextSnapshot(header, 1), header.IndexOf(" 1", StringComparison.Ordinal), new GuardedCallBudget(CancellationToken.None));
            Assert.Equal(SignatureLocationStatus.Located, result.Status); Assert.Equal(2, result.Sites.Count);
            Assert.NotEqual(result.Sites[0].Region.IncludeInstance, result.Sites[1].Region.IncludeInstance);
            Assert.NotSame(result.Sites[0].Region, result.Sites[1].Region);
            Assert.All(result.Sites, site => Assert.Same(entry, site.Entry));
            AssertTwoSiteBudgetBoundaries(budget => SignatureCallSiteLocator.Locate(entry, headerUri,
                new TextSnapshot(header, 1), header.IndexOf(" 1", StringComparison.Ordinal), budget));
        }
        [Fact]
        public void MissingCloseDoesNotBypassProductionCompletenessGate()
        {
            var f = new Fixture("float f(int x); float use(){return f(1;}");
            Assert.NotEqual(GuardedAnalysisStatus.Accepted, f.Entry.Analysis.Status);
            var result = f.At(f.Position("1;")); Assert.NotEqual(SignatureLocationStatus.Located, result.Status); Assert.Empty(result.Sites);
        }
        [Fact]
        public void ComposedHlslReusesExistingSemanticsWithoutReparsing()
        {
            var f = new Fixture("float f(int x); float use(){return f(1);}");
            Assert.NotEmpty(f.Entry.Analysis.Regions);
            foreach (var region in f.Entry.Analysis.Regions)
            {
                Assert.Same(region.Composition.Semantics, region.Composition.FeatureDocument.HlslSemantics);
                Assert.Same(region.Composition.Semantics.Parse, region.Composition.FeatureDocument.Hlsl);
            }
        }
        [Fact]
        public void SignatureLocatorSkipsUnrelatedRegionsAndUsesLogarithmicAnchorLookup()
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("float helper(int x) { return x; }");
            for (int fn = 0; fn < 60; fn++)
            {
                sb.Append("float other").Append(fn).Append("(int v) { float s = 0; ");
                for (int c = 0; c < 15; c++) { sb.Append("s += helper(v); "); }
                sb.AppendLine("return s; }");
            }
            sb.Append("float targetFn(int v) { float s = 0; ");
            for (int c = 0; c < 30; c++) { sb.Append("s += helper(v); "); }
            sb.AppendLine("return helper( 1 ); }");
            var f = new Fixture(sb.ToString());
            var result = f.At(f.Position(" 1"), new GuardedCallBudget(CancellationToken.None, workLimit: 5000));
            Assert.Equal(SignatureLocationStatus.Located, result.Status);
            var site = Assert.Single(result.Sites);
            Assert.Equal("helper", site.Identifier.Text);
            Assert.Equal(0, site.ActiveParameter);
        }
    }
}
