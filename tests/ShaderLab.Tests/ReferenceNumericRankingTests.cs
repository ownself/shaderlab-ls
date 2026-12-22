using System;
using System.IO;
using System.Linq;
using System.Threading;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.Workspaces;
using ShaderLab.Preprocessing;
using ShaderLab.Semantics;
using ShaderLab.Syntax.Hlsl;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class ReferenceNumericRankingTests : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "reference-numeric-" + Guid.NewGuid());
        public ReferenceNumericRankingTests() { Directory.CreateDirectory(root); }
        public void Dispose() { Directory.Delete(root, true); }
        private static string UriFor(string path) => new Uri(path).AbsoluteUri;
        private OnDemandReferenceIndex Index()
        {
            var index = new OnDemandReferenceIndex(new WorkspaceFileProvider(new DocumentStore()),
                new WorkspaceIndexConfiguration(new WorkspaceIndexScope(new[] { root }, Array.Empty<string>()), Array.Empty<string>(), true, true), new IncludeConfiguration(root));
            while (index.Step(default)) { }
            return index;
        }
        [Theory]
        [InlineData("v")]
        [InlineData("v + s")]
        [InlineData("(v * s) + (v * v)")]
        public void ExactVectorIdentityBeatsViableTruncationFromEveryAnchor(string expression)
        {
            string text = "float3 Adjust(float3 x){return x;} float2 Adjust(float2 x){return x;} float3 use(float3 v,float s){float3 local=v; return Adjust(" + expression + ") + Adjust(local);}";
            string path = Path.Combine(root, "main.hlsl"); File.WriteAllText(path, text);
            int definition = text.IndexOf("Adjust", StringComparison.Ordinal);
            int first = text.IndexOf("Adjust(" + expression, StringComparison.Ordinal), second = text.IndexOf("Adjust(local)", StringComparison.Ordinal);
            using var index = Index();
            foreach (int anchor in new[] { definition, first, second })
            foreach (bool declaration in new[] { false, true })
            {
                var result = index.Query(UriFor(path), anchor, declaration, default);
                Assert.Equal((declaration ? new[] { definition, first, second } : new[] { first, second }).Order(), result.References.Select(r => r.Span.Start).Order());
                Assert.All(result.References, r => { Assert.Equal(UriFor(path), r.Uri); Assert.Equal(6, r.Span.Length); });
            }
        }
        [Theory]
        [InlineData("v")]
        [InlineData("v + s")]
        [InlineData("v.xyz")]
        [InlineData("v * 1.0")]
        [InlineData("(v * 1.5 + 0.5) * v")]
        [InlineData("(v * s) + (v * v)")]
        public void HalfFamilyIdentityBeatsSameFamilyTruncation(string expression)
        {
            string text = "half3 Adjust(half3 x){return x;} half2 Adjust(half2 x){return x;} half3 use(half3 v,half s){return Adjust(" + expression + ");}";
            string path = Path.Combine(root, "main.hlsl"); File.WriteAllText(path, text);
            int definition = text.IndexOf("Adjust", StringComparison.Ordinal), call = text.LastIndexOf("Adjust", StringComparison.Ordinal);
            using var index = Index();
            foreach (int anchor in new[] { definition, call })
            foreach (bool declaration in new[] { false, true })
            {
                var result = index.Query(UriFor(path), anchor, declaration, default);
                Assert.Equal(declaration ? new[] { definition, call } : new[] { call }, result.References.Select(r => r.Span.Start).Order());
                Assert.All(result.References, r => { Assert.Equal(UriFor(path), r.Uri); Assert.Equal(6, r.Span.Length); });
            }
        }
        [Theory]
        [InlineData("v / v")]
        [InlineData("v.xy + v")]
        public void HalfUnsupportedArithmeticRemainsUnknown(string expression)
        {
            var (route, region, call) = Capture("half3 f(half3 x){return x;} half2 f(half2 x){return x;} half3 use(half3 v){return f(" + expression + ");}");
            var result = ConditionalArgumentInputs.EvaluateReferences(route.Analysis, route.Conditions, region, call, new GuardedCallBudget(default), default);
            Assert.Equal(ArgumentRelationCoverage.HasUnknown, result.Coverage);
        }
        [Theory]
        [InlineData("half f(half3 x){return 0;} half f(half2 x){return 0;}", "half2 v", true)]
        [InlineData("half f(half3 x){return 0;} half f(half2 x){return 0;}", "half4 v", false)]
        [InlineData("half f(half3 x){return 0;} half f(half2 x){return 0;}", "half v", false)]
        [InlineData("half f(half3 x){return 0;} half f(float3 x){return 0;}", "half3 v", true)]
        [InlineData("half f(half3 x){return 0;} half f(out half2 x){return 0;}", "half3 v", false)]
        [InlineData("half f(half3 x){return 0;} half f(inout half2 x){return 0;}", "half3 v", false)]
        [InlineData("half f(half3 x){return 0;} half f(half2 x=0){return 0;}", "half3 v", false)]
        [InlineData("half f(half3 x){return 0;} half f(half3 x){return 0;}", "half3 v", false)]
        public void HalfCompetitorsRetainConservativeConstraints(string definitions, string parameter, bool known)
        {
            var (route, region, call) = Capture(definitions + " half use(" + parameter + "){return f(v);}");
            var references = ConditionalArgumentInputs.EvaluateReferences(route.Analysis, route.Conditions, region, call, new GuardedCallBudget(default), default);
            Assert.Equal(known ? ArgumentRelationCoverage.Complete : ArgumentRelationCoverage.HasUnknown, references.Coverage);
            var shared = ConditionalArgumentInputs.Evaluate(route.Analysis, route.Conditions, region, call);
            Assert.Equal(ArgumentRelationCoverage.HasUnknown, shared.Coverage);
        }
        [Theory]
        [InlineData("half4", "float2", "float4", true)]
        [InlineData("float3", "half3", "float4", true)]
        [InlineData("half3", "float3", "half4", true)]
        [InlineData("float3", "float2", "half4", false)]
        [InlineData("half3", "half2", "float4", false)]
        [InlineData("float3", "float2", "half", false)]
        [InlineData("half3", "float2", "float", false)]
        [InlineData("half2", "float3", "half", true)]
        public void FormalFloatingConversionRanksChooseOnlyStrictWinner(string first, string second, string source, bool known)
        {
            string text = "float f(" + first + " x){return 0;} float f(" + second + " x){return 0;} float use(" + source + " v){return f(v);}";
            string path = Path.Combine(root, "main.hlsl"); File.WriteAllText(path, text);
            using var index = Index();
            int definition = text.IndexOf("f(", StringComparison.Ordinal), call = text.LastIndexOf("f(v)", StringComparison.Ordinal);
            var result = index.Query(UriFor(path), definition, false, default);
            Assert.Equal(known ? new[] { call } : Array.Empty<int>(), result.References.Select(r => r.Span.Start));
        }
        [Theory]
        [InlineData("float3,half3", "half3,float3", false)]
        [InlineData("half3,float3", "half2,half3", true)]
        [InlineData("half3,float3", "half3,half3", true)]
        [InlineData("half3,float3", "half3,float3", false)]
        public void FloatingRanksUsePerArgumentParetoNotRankSum(string first, string second, bool known)
        {
            string Parameters(string types) => string.Join(",", types.Split(',').Select((t, i) => t + " p" + i));
            var (route, region, call) = Capture("float f(" + Parameters(first) + "){return 0;} float f(" + Parameters(second) + "){return 0;} float use(float3 v){return f(v,v);}");
            var result = ConditionalArgumentInputs.EvaluateReferences(route.Analysis, route.Conditions, region, call, new GuardedCallBudget(default), default);
            Assert.Equal(known ? ArgumentRelationCoverage.Complete : ArgumentRelationCoverage.HasUnknown, result.Coverage);
        }
        [Fact]
        public void HalfFactoryDoesNotExpandSharedApplicability()
        {
            for (int width = 1; width <= 4; width++)
            { Assert.Null(SupportedArgumentRules.ClassifyExactIdentity(HlslNumericTypes.Create(HlslNumericBase.Half, width), () => { })); }
        }
        [Fact]
        public void BothVectorOverloadSetsRemainPhysicallySeparate()
        {
            string text = "float3 Adjust(float3 x){return x;} float2 Adjust(float2 x){return x;} float3 a(float3 v){return Adjust(v);} float2 b(float2 v){float2 local=v; return Adjust(local)+Adjust(v*1.0);}";
            string path = Path.Combine(root, "main.hlsl"); File.WriteAllText(path, text);
            using var index = Index();
            int firstDefinition = text.IndexOf("Adjust", StringComparison.Ordinal), secondDefinition = text.IndexOf("Adjust", firstDefinition + 1, StringComparison.Ordinal);
            int firstCall = text.IndexOf("Adjust(v)", StringComparison.Ordinal), secondCall = text.IndexOf("Adjust(local)", StringComparison.Ordinal), thirdCall = text.IndexOf("Adjust(v*", StringComparison.Ordinal);
            foreach (var set in new[] { new[] { firstDefinition, firstCall }, new[] { secondDefinition, secondCall, thirdCall } })
            foreach (int anchor in set)
            foreach (bool declaration in new[] { false, true })
            {
                var result = index.Query(UriFor(path), anchor, declaration, default);
                Assert.Equal((declaration ? set : set.Skip(1)).Order(), result.References.Select(r => r.Span.Start).Order());
                Assert.All(result.References, r => { Assert.Equal(UriFor(path), r.Uri); Assert.Equal(6, r.Span.Length); });
            }
        }
        [Theory]
        [InlineData("float f(float x){return x;} float f(int x){return x;}", "int v", "f(v)", true)]
        [InlineData("float f(float3 x){return 0;} float f(float2 x){return 0;}", "float2 v", "f(v)", true)]
        [InlineData("float f(float4 x){return 0;} float f(float3 x){return 0;}", "float3 v", "f(v)", true)]
        [InlineData("float f(float4 x){return 0;} float f(float3 x){return 0;}", "float2 v", "f(float3(v,1.0))", false)]
        [InlineData("float f(int3 x){return 0;} float f(float2 x){return 0;}", "float2 v", "f(v)", false)]
        [InlineData("float f(out float3 x){return 0;} float f(float2 x){return 0;}", "float2 v", "f(v)", false)]
        [InlineData("float f(float x){return x;} float f(float3 x){return 0;}", "float v", "f(v)", true)]
        [InlineData("float f(float3 x){return 0;} float f(float2 x){return 0;}", "float4 v", "f(v)", false)]
        [InlineData("float f(float3 x){return 0;} float f(float2 x){return 0;}", "float v", "f(v)", false)]
        [InlineData("float f(float3 x){return 0;} float f(float2 x){return 0;}", "float3 v", "f(v / v)", false)]
        [InlineData("float f(float3 x){return 0;} float f(float2 x){return 0;}", "float3 v", "f(v.xy + v)", false)]
        [InlineData("float f(float3 x){return 0;} float f(float3 x){return 0;}", "float3 v", "f(v)", false)]
        [InlineData("float f(float3 x){return 0;} float f(float2 x=0){return 0;}", "float3 v", "f(v)", false)]
        [InlineData("float f(float3 x){return 0;} float f(out float2 x){return 0;}", "float3 v", "f(v)", false)]
        [InlineData("float f(float3 x){return 0;} float f(half3 x){return 0;}", "float3 v", "f(v)", true)]
        [InlineData("float f(float3<int> x){return 0;} float f(float2 x){return 0;}", "float3 v", "f(v)", false)]
        [InlineData("float f(float3 x,float y){return 0;} float f(float2 x,int y){return 0;}", "float3 v", "f(v,1)", false)]
        public void SupportedDominanceAndNegativeAmbiguity(string definitions, string parameter, string call, bool known)
        {
            string text = definitions + " float use(" + parameter + "){return " + call + ";}";
            string path = Path.Combine(root, "main.hlsl"); File.WriteAllText(path, text);
            using var index = Index(); int offset = text.LastIndexOf(call, StringComparison.Ordinal);
            Assert.Equal(known ? new[] { offset } : Array.Empty<int>(), index.Query(UriFor(path), offset, false, default).References.Select(r => r.Span.Start));
        }
        [Fact]
        public void HeaderOverloadsUnitePhysicalTargetsAcrossProgramsNotSiblingDeclarations()
        {
            string header = "float3 Adjust(float3 x){return x;} float2 Adjust(float2 x){return x;}";
            string headerPath = Path.Combine(root, "shared.hlsl"); File.WriteAllText(headerPath, header);
            string pass = "Pass { HLSLPROGRAM\n#include \"shared.hlsl\"\nfloat3 use(float3 v,float s){return Adjust((v+s)*s);}\nENDHLSL\n}";
            string text = "Shader \"X\" { SubShader {" + pass + pass + "}}";
            string path = Path.Combine(root, "main.shader"); File.WriteAllText(path, text);
            using var index = Index(); index.MaximumQueryBuilds = 32; index.QueryBudgetMilliseconds = 100000;
            int first = text.IndexOf("Adjust", StringComparison.Ordinal), second = text.LastIndexOf("Adjust", StringComparison.Ordinal);
            var expected = new[] { (UriFor(headerPath), header.IndexOf("Adjust", StringComparison.Ordinal)), (UriFor(path), first), (UriFor(path), second) }.Order();
            foreach (var anchor in new[] { (UriFor(headerPath), header.IndexOf("Adjust", StringComparison.Ordinal)), (UriFor(path), first), (UriFor(path), second) })
            {
                var result = index.Query(anchor.Item1, anchor.Item2, true, default);
                Assert.Equal(expected, result.References.Select(r => (r.Uri, r.Span.Start)).Order());
            }
        }
        [Theory]
        [InlineData("#if defined(FEATURE)\nfloat3 f(float3 x){return x;}\n#else\nfloat2 f(float2 x){return x;}\n#endif\n", 2)]
        [InlineData("float3 f(float3 x){return x;}\n#if defined(FEATURE)\nfloat2 f(float2 x){return x;}\n#endif\n", 1)]
        public void ConditionalCompetitorsRetainDisjointWinnersAndResolveOverlap(string definitions, int winners)
        {
            var (route, region, call) = Capture(definitions + "float3 use(float3 v){return f(v);}");
            var result = ConditionalArgumentInputs.EvaluateReferences(route.Analysis, route.Conditions, region, call, new GuardedCallBudget(default), default);
            Assert.Equal(ArgumentRelationCoverage.Complete, result.Coverage);
            Assert.Equal(winners, result.Facts.Count(f => f.Kind == ArgumentApplicabilityKind.KnownApplicable));
        }
        [Fact]
        public void RankingBudgetAndMidQueryCancellationCannotReturnPartialProof()
        {
            var (route, region, call) = Capture("float3 f(float3 x){return x;} float2 f(float2 x){return x;} float3 use(float3 v,float s){return f((v+s)*s);}");
            var baseline = new GuardedCallBudget(default);
            Assert.Equal(ArgumentRelationCoverage.Complete, ConditionalArgumentInputs.EvaluateReferences(route.Analysis, route.Conditions, region, call, baseline, default).Coverage);
            Assert.Throws<GuardedQueryBudgetException>(() => ConditionalArgumentInputs.EvaluateReferences(route.Analysis, route.Conditions, region, call,
                new GuardedCallBudget(default, baseline.Work - 1), default));
            using var cancellation = new CancellationTokenSource();
            Assert.Throws<OperationCanceledException>(() => ConditionalArgumentInputs.EvaluateReferences(route.Analysis, route.Conditions, region, call,
                new GuardedCallBudget(cancellation.Token, checkpoint: work => { if (work == baseline.Work / 2) { cancellation.Cancel(); } }), cancellation.Token));
        }
        private (RoutedHlslEntry Route, GuardedRegionAnalysis Region, HlslNode Call) Capture(string text)
        {
            string uri = UriFor(Path.Combine(root, "relation.hlsl"));
            var store = new DocumentStore(); store.Open(uri, "hlsl", text, 1);
            var analysis = new DocumentAnalysis(store.Get(uri)!);
            EntryDependencies.Capture(analysis, new WorkspaceFileProvider(store), new IncludeConfiguration(root), default);
            var route = Assert.Single(analysis.RoutedEntries);
            foreach (var region in route.Analysis.Regions)
            {
                var pending = new System.Collections.Generic.Stack<HlslNode>(); pending.Push(region.Composition.Semantics.Parse.Root);
                while (pending.Count != 0)
                {
                    var node = pending.Pop();
                    if (ConditionalArgumentInputs.CompleteCall(node, () => { }, out var name, out _) && name!.Text == "f") { return (route, region, node); }
                    foreach (var child in node.Elements.OfType<HlslNode>()) { pending.Push(child); }
                }
            }
            throw new InvalidOperationException("Expected public synthetic call.");
        }
        [Fact]
        public void PreCancelledNumericQueryPublishesNothing()
        {
            string text = "float3 f(float3 x){return x;} float2 f(float2 x){return x;} float3 use(float3 v){return f(v+v);}";
            string path = Path.Combine(root, "main.hlsl"); File.WriteAllText(path, text);
            using var index = Index(); using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
            Assert.Throws<OperationCanceledException>(() => index.Query(UriFor(path), text.LastIndexOf("f(v", StringComparison.Ordinal), false, cancellation.Token));
        }
    }
}
