using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.LanguageServer.Features;
using ShaderLab.Preprocessing;
using ShaderLab.Text;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Workspaces;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class GuardedDeclaredTypeReviewTests
    {
        [Theory]
        [InlineData("A first, second; float use(){return second.field;}", true)]
        [InlineData("A first, second[2]; float use(){return second.field;}", false)]
        [InlineData("linear A input; float use(){return input.field;}", true)]
        [InlineData("noperspective A input; float use(){return input.field;}", true)]
        [InlineData("sample A input; float use(){return input.field;}", true)]
        [InlineData("float use(linear A input){return input.field;}", true)]
        [InlineData("float use(noperspective A input){return input.field;}", true)]
        [InlineData("float use(sample A input){return input.field;}", true)]
        [InlineData("const A input; float use(){return input.field;}", true)]
        [InlineData("float use(const A input){return input.field;}", true)]
        [InlineData("static A make(); float use(){return make().field;}", true)]
        [InlineData("inline A make(); float use(){return make().field;}", true)]
        public void OwnedQualifiedAndSharedTypesPreserveMemberConsumers(string body, bool supported)
        {
            string text = "struct A { float field; }; " + body;
            string uri = new Uri(Path.Combine(Path.GetTempPath(), "owned-review.hlsl")).AbsoluteUri;
            var store = new DocumentStore(); store.Open(uri, "hlsl", text, 1);
            var analysis = new DocumentAnalysis(store.Get(uri)!);
            EntryDependencies.Capture(analysis, new WorkspaceFileProvider(store), new IncludeConfiguration(Path.GetTempPath()), default);
            var route = Assert.Single(analysis.RoutedEntries);
            int offset = text.LastIndexOf("field", StringComparison.Ordinal);
            var found = HlslFeatureProvider.Definitions(analysis, offset);
            Assert.Equal(supported ? 1 : 0, found.Count);
            if (supported)
            {
                var location = Assert.Single(found);
                Assert.Equal(uri, location.Uri); Assert.Equal(17, location.Range.Start.Character); Assert.Equal(22, location.Range.End.Character);
                var completed = GuardedLookup.CompleteMembers(route.Analysis, route.Conditions, uri, offset + 1, "f");
                Assert.Contains(completed.Candidates, c => c.Symbol.Name == "field");
            }
        }
        [Theory]
        [InlineData("linear")]
        [InlineData("noperspective")]
        [InlineData("sample")]
        public void InterpolationModifiedNamedFieldRetainsCanonicalType(string modifier)
        {
            var result = Build("struct A{float x;}; struct B{" + modifier + " A value;};", 100000);
            Assert.Equal(GuardedAnalysisStatus.Accepted, result.Status);
            var slot = Assert.Single(result.DeclaredTypes!.Fields);
            Assert.Single(slot.Edges);
        }
        [Fact]
        public void SharedFieldTypeRetainsDeclaratorArrayEvidence()
        {
            var result = Build("struct A{float x;}; struct B{A first, second[2];};", 100000);
            Assert.Equal(GuardedAnalysisStatus.Accepted, result.Status);
            var slots = result.DeclaredTypes!.Fields;
            Assert.Equal(2, slots.Count);
            Assert.Same(slots[0].Syntax, slots[1].Syntax);
            Assert.Same(slots[0].Edges[0].Target, slots[1].Edges[0].Target);
            Assert.Equal(2, slots[1].Type.ArrayDimension!.ConstantExtent);
        }
        private static GuardedDeclarations Build(string text, int limit)
        {
            var source = new TextSnapshot(text, 1);
            var input = GuardedPreprocessor.Process(HlslSource.FromDocument(source), "file:///budget.hlsl");
            return GuardedDeclarations.BuildStructuralCore(input, new DependencySnapshot(new WorkspaceFileProvider(new DocumentStore())), "file:///budget.hlsl", source, default, 200000, maximumDeclaredTypeWork: limit);
        }
        [Fact]
        public void ConstructorBudgetDiscardsDeclarationsAndSidecar()
        {
            var result = Build(string.Concat(Enumerable.Range(0, 100).Select(i => "struct S" + i + "{float x;};")), 8);
            Assert.Equal(GuardedAnalysisStatus.BudgetExceeded, result.Status);
            Assert.Empty(result.Declarations); Assert.Null(result.DeclaredTypes);
            Assert.Contains(result.Limitations, l => l.Contains("consumed=9, limit=8"));
        }
        private sealed class CancelDuringRegions : IReadOnlyList<GuardedRegionAnalysis>
        {
            private readonly GuardedRegionAnalysis region; private readonly CancellationTokenSource cancellation;
            internal CancelDuringRegions(GuardedRegionAnalysis region, CancellationTokenSource cancellation) { this.region = region; this.cancellation = cancellation; }
            public int Count => 2;
            public GuardedRegionAnalysis this[int index] => region;
            public IEnumerator<GuardedRegionAnalysis> GetEnumerator() { yield return region; cancellation.Cancel(); yield return region; }
            IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        }
        [Fact]
        public void ConstructorObservesCancellationDuringIndexPass()
        {
            var accepted = Build("struct A{float x;};", 100000);
            using var cancellation = new CancellationTokenSource();
            Assert.Throws<OperationCanceledException>(() => new GuardedDeclaredTypes(accepted.Declarations,
                new CancelDuringRegions(accepted.Regions[0], cancellation), new PresenceConditions(), cancellation.Token));
        }
    }
}
