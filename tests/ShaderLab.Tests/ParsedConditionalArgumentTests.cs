using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.Preprocessing;
using ShaderLab.Semantics;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Workspaces;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class ParsedConditionalArgumentTests
    {
        [Theory]
        [InlineData("float2", "float2 v;", "v")]
        [InlineData("float3", "float3 v;", "v")]
        [InlineData("float4", "float4 v;", "v")]
        [InlineData("float2", "float4 v;", "v.yx")]
        [InlineData("float3", "float2 v;", "v.xyy")]
        [InlineData("float4", "static const float4 first,v;", "v")]
        public void NormalizeNestedCertifiedFloatVectors(string target, string declarations, string argument)
        {
            var result = Run(Capture("float f(" + target + " a); " + declarations + " float use(){return f(normalize(" + argument + "));}"));
            Assert.Equal(ArgumentRelationCoverage.Complete, result.Coverage);
            Assert.Equal(ArgumentApplicabilityKind.KnownApplicable, Assert.Single(result.Facts).Kind);
        }
        [Theory]
        [InlineData("float use(in const float3 v){return f(normalize(v));}")]
        [InlineData("float use(){float3 first,v; return f(normalize(v));}")]
        public void NormalizeCertifiesParametersAndLocalSecondaryDeclarators(string body)
        {
            Assert.Equal(ArgumentApplicabilityKind.KnownApplicable,
                Assert.Single(Run(Capture("float f(float3 a); " + body)).Facts).Kind);
        }
        [Theory]
        [InlineData("float v;", "v")]
        [InlineData("float1 v;", "v")]
        [InlineData("int3 v;", "v")]
        [InlineData("bool3 v;", "v")]
        [InlineData("half3 v;", "v")]
        [InlineData("float3x3 v;", "v")]
        [InlineData("float3<int> v;", "v")]
        [InlineData("float3<int> first,v;", "v")]
        [InlineData("float4<int> v;", "v.xyz")]
        [InlineData("float3 v;", "1.0")]
        [InlineData("float3 v;", "normalize(v)")]
        [InlineData("float3 v;", "v+v")]
        [InlineData("float3 v;", "v,v")]
        [InlineData("float3 v;", "")]
        public void NormalizeUnsupportedInputStaysUnknown(string declarations, string argument)
        {
            var result = Run(Capture("float f(float3 a); " + declarations + " float use(){return f(normalize(" + argument + "));}"));
            Assert.Equal(ArgumentRelationCoverage.HasUnknown, result.Coverage);
            Assert.Equal(ArgumentApplicabilityKind.Unknown, Assert.Single(result.Facts).Kind);
        }
        [Theory]
        [InlineData("out")]
        [InlineData("inout")]
        public void NormalizeResultsAreReadOnly(string direction)
        {
            Assert.Equal(ArgumentApplicabilityKind.Unknown, Assert.Single(Run(Capture(
                "float f(" + direction + " float3 a); float3 v; float use(){return f(normalize(v));}")).Facts).Kind);
        }
        [Theory]
        [InlineData("float normalize(float3 a);", "NoMatch")]
        [InlineData("float3 normalize(float3 a);", "KnownApplicable")]
        [InlineData("float3 normalize(float3 a = 0);", "Unknown")]
        [InlineData("float normalize;", "Unknown")]
        public void NormalizeRealBindingsAlwaysTakeSourceRoute(string declaration, string expected)
        {
            Assert.Equal(expected, Assert.Single(Run(Capture("float f(float3 a); " + declaration
                + " float3 v; float use(){return f(normalize(v));}")).Facts).Kind.ToString());
        }
        [Fact]
        public void FixedArrayCertificateRejectsForeignWrongSlotAndDeclarationFreeEvidence()
        {
            const string text = "float f(float a[2], int b[2]); float v[2]; float use(){return f(v,v);}";
            var route = Capture(text); var foreign = Capture(text);
            var region = route.Analysis.Regions.Single(r => r.Composition.Semantics.RootScope.Symbols.Any(s => s.Name == "v"));
            var variable = region.Composition.Semantics.RootScope.Symbols.Single(s => s.Name == "v");
            var functionRegion = route.Analysis.Regions.Single(r => r.Composition.Semantics.RootScope.Symbols.Any(s => s.Name == "f"));
            var function = functionRegion.Composition.Semantics.RootScope.Symbols.Single(s => s.Name == "f");
            var target = new CallDeclarationRef(functionRegion, function);
            var source = new CallDeclarationRef(region, variable);
            var parameter = function.FunctionSignature!.Parameters[0];
            var budget = new GuardedCallBudget(CancellationToken.None);
            var resolver = new ContextualArrayIdentity(route.Analysis.Regions, budget.Tick, budget.Fact);
            var active = route.Conditions.True;
            Assert.Equal(ArgumentApplicabilityKind.KnownApplicable, resolver.Match(target, parameter, new ConditionalArgumentType(active, variable.Type, source)));
            Assert.Equal(ArgumentApplicabilityKind.Unknown, resolver.Match(target, parameter, new ConditionalArgumentType(active, variable.Type)));
            Assert.Equal(ArgumentApplicabilityKind.Unknown, resolver.Match(target, parameter, new ConditionalArgumentType(active, parameter.Type, source)));
            Assert.Equal(ArgumentApplicabilityKind.Unknown, resolver.Match(target, parameter, new ConditionalArgumentType(active, variable.Type, source, true)));
            var foreignRegion = foreign.Analysis.Regions.Single(r => r.Composition.Semantics.RootScope.Symbols.Any(s => s.Name == "v"));
            var foreignVariable = foreignRegion.Composition.Semantics.RootScope.Symbols.Single(s => s.Name == "v");
            Assert.Equal(ArgumentApplicabilityKind.Unknown, resolver.Match(target, parameter, new ConditionalArgumentType(active, foreignVariable.Type, new CallDeclarationRef(foreignRegion, foreignVariable))));
            var syntax = new OwnedDeclaredTypeSyntax(route.Analysis, budget.Tick);
            Assert.Null(syntax.OwnedSlot(target, parameter.Type, 1));
            Assert.Null(syntax.OwnedSlot(target, parameter.Type, 2));
            int work = 0, facts = 0;
            var measured = new ContextualArrayIdentity(route.Analysis.Regions, () => work++, () => facts++);
            Assert.Equal(ArgumentApplicabilityKind.KnownApplicable, measured.Match(target, parameter, new ConditionalArgumentType(active, variable.Type, source)));
            Assert.Equal(3, facts);
            var exact = new GuardedCallBudget(CancellationToken.None, work + facts, facts);
            Assert.Equal(ArgumentApplicabilityKind.KnownApplicable, new ContextualArrayIdentity(route.Analysis.Regions, exact.Tick, exact.Fact).Match(target, parameter, new ConditionalArgumentType(active, variable.Type, source)));
            var shortWork = new GuardedCallBudget(CancellationToken.None, work + facts - 1, facts);
            Assert.Throws<GuardedQueryBudgetException>(() => new ContextualArrayIdentity(route.Analysis.Regions, shortWork.Tick, shortWork.Fact).Match(target, parameter, new ConditionalArgumentType(active, variable.Type, source)));
            var shortFacts = new GuardedCallBudget(CancellationToken.None, factLimit: facts - 1);
            Assert.Throws<GuardedQueryBudgetException>(() => new ContextualArrayIdentity(route.Analysis.Regions, shortFacts.Tick, shortFacts.Fact).Match(target, parameter, new ConditionalArgumentType(active, variable.Type, source)));
            using var cancellation = new CancellationTokenSource();
            var interrupted = new GuardedCallBudget(cancellation.Token, checkpoint: n => { if (n == work / 2) { cancellation.Cancel(); } });
            Assert.Throws<OperationCanceledException>(() => new ContextualArrayIdentity(route.Analysis.Regions, interrupted.Tick, interrupted.Fact).Match(target, parameter, new ConditionalArgumentType(active, variable.Type, source)));
        }
        [Fact]
        public void ResourceCertificateRejectsForeignWrongSlotAndDeclarationFreeEvidence()
        {
            const string text = "float f(Texture2D<float4> a, SamplerState b); Texture2D<float4> v; float use(){return f(v,v);}";
            var route = Capture(text); var foreign = Capture(text);
            var region = route.Analysis.Regions.Single(r => r.Composition.Semantics.RootScope.Symbols.Any(s => s.Name == "v"));
            var variable = region.Composition.Semantics.RootScope.Symbols.Single(s => s.Name == "v");
            var functionRegion = route.Analysis.Regions.Single(r => r.Composition.Semantics.RootScope.Symbols.Any(s => s.Name == "f"));
            var function = functionRegion.Composition.Semantics.RootScope.Symbols.Single(s => s.Name == "f");
            var target = new CallDeclarationRef(functionRegion, function);
            var source = new CallDeclarationRef(region, variable);
            var parameter = function.FunctionSignature!.Parameters[0];
            var budget = new GuardedCallBudget(CancellationToken.None);
            var resolver = new ContextualResourceIdentity(route.Analysis.Regions, budget.Tick, budget.Fact);
            var active = route.Conditions.True;
            Assert.Equal(ArgumentApplicabilityKind.KnownApplicable, resolver.Match(target, parameter, new ConditionalArgumentType(active, variable.Type, source)));
            Assert.Equal(ArgumentApplicabilityKind.Unknown, resolver.Match(target, parameter, new ConditionalArgumentType(active, variable.Type)));
            Assert.Equal(ArgumentApplicabilityKind.Unknown, resolver.Match(target, parameter, new ConditionalArgumentType(active, parameter.Type, source)));
            Assert.Equal(ArgumentApplicabilityKind.Unknown, resolver.Match(target, parameter, new ConditionalArgumentType(active, variable.Type, source, true)));
            var foreignRegion = foreign.Analysis.Regions.Single(r => r.Composition.Semantics.RootScope.Symbols.Any(s => s.Name == "v"));
            var foreignVariable = foreignRegion.Composition.Semantics.RootScope.Symbols.Single(s => s.Name == "v");
            Assert.Equal(ArgumentApplicabilityKind.Unknown, resolver.Match(target, parameter, new ConditionalArgumentType(active, foreignVariable.Type, new CallDeclarationRef(foreignRegion, foreignVariable))));
            Assert.Equal(ArgumentApplicabilityKind.Unknown, resolver.Match(target, parameter,
                new ConditionalArgumentType(active, variable.Type, new CallDeclarationRef(foreignRegion, variable))));
            Assert.Equal(ArgumentApplicabilityKind.Unknown, resolver.Match(target, parameter,
                new ConditionalArgumentType(active, foreignVariable.Type, source)));
            var foreignFunction = foreign.Analysis.Regions.SelectMany(r => r.Composition.Semantics.Symbols).First(s => s.Name == "f");
            Assert.Equal(ArgumentApplicabilityKind.Unknown, resolver.Match(target, foreignFunction.FunctionSignature!.Parameters[0],
                new ConditionalArgumentType(active, variable.Type, source)));
            var foreignArena = new ShaderLab.Preprocessing.PresenceConditions();
            Assert.Throws<ArgumentException>(() => ConditionalArgumentApplicability.Evaluate(route.Conditions, foreignArena.True,
                Array.Empty<ConditionalOverload>(), Array.Empty<System.Collections.Generic.IReadOnlyList<ConditionalArgumentType>>()));
            var syntax = new OwnedDeclaredTypeSyntax(route.Analysis, budget.Tick);
            Assert.Null(syntax.OwnedSlot(target, parameter.Type, 1));
            Assert.Null(syntax.OwnedSlot(target, parameter.Type, 2));
            int work = 0, facts = 0;
            var measured = new ContextualResourceIdentity(route.Analysis.Regions, () => work++, () => facts++);
            Assert.Equal(ArgumentApplicabilityKind.KnownApplicable, measured.Match(target, parameter, new ConditionalArgumentType(active, variable.Type, source)));
            Assert.Equal(3, facts);
            var exact = new GuardedCallBudget(CancellationToken.None, work + facts, facts);
            Assert.Equal(ArgumentApplicabilityKind.KnownApplicable, new ContextualResourceIdentity(route.Analysis.Regions, exact.Tick, exact.Fact).Match(target, parameter, new ConditionalArgumentType(active, variable.Type, source)));
            var shortWork = new GuardedCallBudget(CancellationToken.None, work + facts - 1, facts);
            Assert.Throws<GuardedQueryBudgetException>(() => new ContextualResourceIdentity(route.Analysis.Regions, shortWork.Tick, shortWork.Fact).Match(target, parameter, new ConditionalArgumentType(active, variable.Type, source)));
            var shortFacts = new GuardedCallBudget(CancellationToken.None, factLimit: facts - 1);
            Assert.Throws<GuardedQueryBudgetException>(() => new ContextualResourceIdentity(route.Analysis.Regions, shortFacts.Tick, shortFacts.Fact).Match(target, parameter, new ConditionalArgumentType(active, variable.Type, source)));
            using var cancellation = new CancellationTokenSource();
            var interrupted = new GuardedCallBudget(cancellation.Token, checkpoint: n => { if (n == work / 2) { cancellation.Cancel(); } });
            Assert.Throws<OperationCanceledException>(() => new ContextualResourceIdentity(route.Analysis.Regions, interrupted.Tick, interrupted.Fact).Match(target, parameter, new ConditionalArgumentType(active, variable.Type, source)));
        }
        [Fact]
        public void NormalizePossibleConditionalRealDeclarationSuppressesWholeBuiltinUse()
        {
            var result = Run(Capture("float f(float3 a);\n#if defined(FEATURE)\nfloat normalize;\n#endif\nfloat3 v; float use(){return f(normalize(v));}"));
            Assert.Equal(ArgumentRelationCoverage.HasUnknown, result.Coverage);
            Assert.DoesNotContain(result.Facts, f => f.Kind == ArgumentApplicabilityKind.KnownApplicable);
        }
        [Theory]
        [InlineData("float3 v; float use(){float normalize; return f(normalize(v));}")]
        [InlineData("float3 v; float use(float normalize){return f(normalize(v));}")]
        [InlineData("float3 v; float3 normalize(float3 a){return f(normalize(v));}")]
        [InlineData("float3<int> v; float use(){return f(normalize(v));}")]
        [InlineData("float use(float3<int> v){return f(normalize(v));}")]
        [InlineData("float3 v;\n#define N normalize\nfloat use(){return f(N(v));}")]
        public void NormalizeNeverBypassesHidingRecursionOrMappedOrigins(string body)
        {
            var result = Run(Capture("float f(float3 a); " + body));
            Assert.Equal(ArgumentRelationCoverage.HasUnknown, result.Coverage);
            Assert.Equal(ArgumentApplicabilityKind.Unknown, Assert.Single(result.Facts).Kind);
        }
        [Fact]
        public void NormalizeConditionalRealFunctionIsNotReplacedInUncoveredDomain()
        {
            var result = Run(Capture("float f(float3 a);\n#if defined(FEATURE)\nfloat normalize(float3 a);\n#endif\nfloat3 v; float use(){return f(normalize(v));}"));
            Assert.Equal(ArgumentRelationCoverage.HasUnknown, result.Coverage);
            Assert.DoesNotContain(result.Facts, f => f.Kind == ArgumentApplicabilityKind.KnownApplicable);
        }
        [Fact]
        public void NormalizeOrdinaryContainingCallWithTriviaRemainsCertified()
        {
            var result = Run(Capture("float f(float3 a); float3 v; float use(){return f /* outer */ (normalize /* inner */ (v));}"));
            Assert.Equal(ArgumentRelationCoverage.Complete, result.Coverage);
            Assert.Equal(ArgumentApplicabilityKind.KnownApplicable, Assert.Single(result.Facts).Kind);
        }
        [Theory]
        [InlineData("#define F f", "F(normalize(v))")]
        [InlineData("#define F(x) f(x)", "F(normalize(v))")]
        [InlineData("#define F(x) f(normalize(x))", "F(v)")]
        [InlineData("#define CAT(a,b) a ## b", "CAT(f,oo)(normalize(v))")]
        public void NormalizeContainingMacroCallCannotPublishParsedEvidence(string macro, string expression)
        {
            var route = Capture("float f(float3 a); float foo(float3 a); float3 v;\n" + macro
                + "\nfloat use(){return " + expression + ";}");
            var site = Assert.Single(Sites(route, expression.StartsWith("CAT", StringComparison.Ordinal) ? "foo" : "f"));
            var result = ConditionalArgumentInputs.Evaluate(route.Analysis, route.Conditions, site.Region, site.Call);
            Assert.Equal(ArgumentRelationCoverage.HasUnknown, result.Coverage);
            Assert.Equal(ArgumentApplicabilityKind.Unknown, Assert.Single(result.Facts).Kind);
        }
        [Fact]
        public void NormalizeNestedWorkBoundaryAndCancellationAreAtomic()
        {
            var route = Capture("float f(float3 a); float3 v; float use(){return f(normalize(v));}");
            var baseline = Run(route);
            Assert.Equal(ArgumentRelationExecution.Accepted, baseline.Execution);
            Assert.Equal(ArgumentRelationExecution.Accepted, Run(route, baseline.Work).Execution);
            var shortResult = Run(route, baseline.Work - 1);
            Assert.Equal(ArgumentRelationExecution.BudgetExceeded, shortResult.Execution);
            Assert.Empty(shortResult.Facts);
            using var cancel = new CancellationTokenSource();
            Assert.Throws<OperationCanceledException>(() => Run(route, cancellation: cancel.Token,
                checkpoint: work => { if (work == baseline.Work / 2) { cancel.Cancel(); } }));
        }
        [Fact]
        public void NormalizeRuleIdentityHasNoSourceDeclarationAndIsFinite()
        {
            foreach (string identity in new[] { "float2", "float3", "float4" })
            {
                var rule = BuiltinRuleIdentity.Normalize(identity, () => { });
                Assert.NotNull(rule);
                Assert.Equal("hlsl.normalize.float-vector", rule!.Id);
                Assert.Equal(1, rule.Version);
                Assert.Equal(identity, rule.ParameterIdentity);
                Assert.Equal(identity, rule.ResultIdentity);
                Assert.Equal(identity, rule.Result(() => { }).Name);
                Assert.StartsWith("https://learn.microsoft.com/", rule.EvidenceUrl);
                var fact = new ConditionalArgumentType(new PresenceConditions().True, rule.Result(() => { }),
                    isReadOnlyExpression: true, builtinRule: rule);
                Assert.Null(fact.Declaration);
                Assert.Same(rule, fact.BuiltinRule);
                Assert.True(fact.IsReadOnlyExpression);
            }
            Assert.Null(BuiltinRuleIdentity.Normalize("float", () => { }));
            Assert.Null(BuiltinRuleIdentity.Normalize("int3", () => { }));
        }
        private static RoutedHlslEntry Capture(string source)
        {
            string uri = new Uri(Path.Combine(Path.GetTempPath(), "parsed-arguments.hlsl")).AbsoluteUri;
            var store = new DocumentStore(); store.Open(uri, "hlsl", source, 1);
            var analysis = new DocumentAnalysis(store.Get(uri)!);
            EntryDependencies.Capture(analysis, new WorkspaceFileProvider(store), new IncludeConfiguration(Path.GetTempPath()), CancellationToken.None);
            var route = Assert.Single(analysis.RoutedEntries);
            Assert.Equal(GuardedAnalysisStatus.Accepted, route.Analysis.Status);
            return route;
        }
        private static IEnumerable<(GuardedRegionAnalysis Region, HlslNode Call)> Sites(RoutedHlslEntry route, string name = "f")
        {
            foreach (var region in route.Analysis.Regions)
            {
                var pending = new Stack<HlslNode>(); pending.Push(region.Composition.Semantics.Parse.Root);
                while (pending.Count != 0)
                {
                    var node = pending.Pop();
                    if (node.Kind == HlslNodeKind.CallExpression && node.Elements[0] is HlslNode callee
                        && callee.Kind == HlslNodeKind.NameExpression && callee.Elements[0] is HlslToken token && token.Text == name)
                    { yield return (region, node); }
                    foreach (var child in node.Elements.OfType<HlslNode>()) { pending.Push(child); }
                }
            }
        }
        private static ParsedArgumentResult Run(RoutedHlslEntry route, int limit = 100000, CancellationToken cancellation = default, Action<int>? checkpoint = null)
        {
            var site = Assert.Single(Sites(route));
            return ConditionalArgumentInputs.Evaluate(route.Analysis, route.Conditions, site.Region, site.Call, limit, cancellation, checkpoint);
        }
        private static ParsedArgumentResult[] All(RoutedHlslEntry route) => Sites(route).Select(site =>
            ConditionalArgumentInputs.Evaluate(route.Analysis, route.Conditions, site.Region, site.Call)).ToArray();
        [Theory]
        [InlineData("int v;", "v", "", "KnownApplicable")]
        [InlineData("int2 v;", "v.x", "", "KnownApplicable")]
        [InlineData("int2 v;", "v.x", "in", "KnownApplicable")]
        [InlineData("int2 v;", "v.x", "out", "Unknown")]
        [InlineData("int2 v;", "v.x", "inout", "Unknown")]
        [InlineData("int g(int a);", "g(1)", "", "KnownApplicable")]
        [InlineData("float g(float a); int g(int a);", "g(1)", "", "Unknown")]
        [InlineData("int g(int a); float g(float a);", "g(1)", "", "Unknown")]
        public void ScalarConversionUsesCertifiedEvidenceAndRejectsNestedOverlap(string declarations, string argument, string direction, string expected)
        {
            var result = Run(Capture("float f(" + direction + " float a); " + declarations + " float use(){return f(" + argument + ");}"));
            Assert.Equal(expected, Assert.Single(result.Facts).Kind.ToString());
        }
        [Fact]
        public void ScalarMacroCorrelationIncludesConvertedDecoy()
        {
            var route = Capture("float f(float a,int b); int f(int a,float b); float f(float a,float b);\n#if FEATURE\n#define X left\n#define Y right\nfloat left; int right;\n#else\n#define X right\n#define Y left\nfloat left; int right;\n#endif\nfloat use(){return f(X,Y);}");
            var results = All(route);
            Assert.Equal(2, results.Length);
            Assert.All(results, r => {
                Assert.Equal(ArgumentRelationCoverage.Complete, r.Coverage);
                Assert.Contains(r.Facts, f => f.Kind == ArgumentApplicabilityKind.KnownApplicable && f.Overload.Symbol.FunctionSignature!.Parameters.All(p => p.Type.Name == "float"));
            });
        }
        [Fact]
        public void ConditionalNestedIntReturnConvertsAcrossBothRegions()
        {
            var result = Run(Capture("float f(float a);\n#if FEATURE\nfloat g();\n#else\nint g();\n#endif\nfloat use(){return f(g());}"));
            Assert.Equal(ArgumentRelationCoverage.Complete, result.Coverage);
            Assert.All(result.Facts, f => Assert.Equal(ArgumentApplicabilityKind.KnownApplicable, f.Kind));
            Assert.NotEmpty(result.Facts);
        }
        [Fact]
        public void SwizzleBothBasesEveryReceiverWidthAlphabetAndResultWidth()
        {
            foreach (string numericBase in new[] { "int", "float" })
            for (int width = 2; width <= 4; width++)
            foreach (string alphabet in new[] { "xyzw", "rgba" })
            for (int count = 1; count <= 4; count++)
            {
                string member = new string(alphabet[width - 1], count);
                string target = numericBase + (count == 1 ? "" : count.ToString());
                var result = Run(Capture("float f(" + target + " a); " + numericBase + width + " v; float use(){return f(v." + member + ");}"));
                Assert.Equal(ArgumentRelationCoverage.Complete, result.Coverage);
                Assert.Equal(ArgumentApplicabilityKind.KnownApplicable, Assert.Single(result.Facts).Kind);
            }
        }
        [Theory]
        [InlineData("float2", "yxxx", "float4")]
        [InlineData("float3", "bgr", "float3")]
        [InlineData("float4", "w", "float")]
        [InlineData("int2", "grrg", "int4")]
        [InlineData("int3", "zy", "int2")]
        [InlineData("int4", "a", "int")]
        public void SwizzleArgumentsProjectExactDeclaredVectorTypes(string receiver, string member, string target)
        {
            var result = Run(Capture("float f(" + target + " a); " + receiver + " v; float use(){return f(v." + member + ");}"));
            Assert.Equal(ArgumentRelationCoverage.Complete, result.Coverage);
            Assert.Equal(ArgumentApplicabilityKind.KnownApplicable, Assert.Single(result.Facts).Kind);
        }
        [Theory]
        [InlineData("float2 v;", "v.z")]
        [InlineData("float4 v;", "v.xr")]
        [InlineData("float4 v;", "v.xxxxx")]
        [InlineData("float v;", "v.x")]
        [InlineData("float1 v;", "v.x")]
        [InlineData("bool2 v;", "v.x")]
        [InlineData("uint2 v;", "v.x")]
        [InlineData("float2x2 v;", "v.x")]
        [InlineData("float2 v[2];", "v.x")]
        [InlineData("Texture2D v;", "v.x")]
        [InlineData("struct S {float x;}; S v;", "v.x")]
        [InlineData("float2 v;", "v.xy.x")]
        [InlineData("float2 v;", "(v).x")]
        [InlineData("float2 g();", "g().x")]
        [InlineData("float2 v[2];", "v[0].x")]
        public void UnsupportedSwizzleShapesStayUnknown(string declarations, string argument)
        {
            var result = Run(Capture("float f(float a); " + declarations + " float use(){return f(" + argument + ");}"));
            Assert.Equal(ArgumentRelationCoverage.HasUnknown, result.Coverage);
            Assert.Equal(ArgumentApplicabilityKind.Unknown, Assert.Single(result.Facts).Kind);
        }
        [Theory]
        [InlineData("out", "float", "v.x", "Unknown")]
        [InlineData("inout", "int", "v.x", "Unknown")]
        [InlineData("out", "int", "v.z", "Unknown")]
        [InlineData("in", "float", "v.x", "KnownApplicable")]
        [InlineData("", "int", "v.x", "NoMatch")]
        [InlineData("out", "float", "1.0", "KnownApplicable")]
        public void ScalarProjectionRetainsReadOnlyDirectionGuard(string direction, string target, string argument, string expected)
        {
            var result = Run(Capture("float f(" + direction + " " + target + " a); float2 v; float use(){return f(" + argument + ");}"));
            Assert.Equal(expected, Assert.Single(result.Facts).Kind.ToString());
        }
        [Theory]
        [InlineData("float v; float use(){int2 v;return f(v.xy);}", "NoMatch")]
        [InlineData("float use(){return f(v.x);float2 v;}", "Unknown")]
        [InlineData("float use(){return f(v.x);} float2 v;", "Unknown")]
        [InlineData("float use(float4 v){return f(v.x);}", "KnownApplicable")]
        [InlineData("float g(float2 a); float3 v; float use(){return f(g(v.yx));}", "KnownApplicable")]
        [InlineData("float g(float2 a); float2 h(); float use(){return f(g(h().xy));}", "Unknown")]
        [InlineData("float g(float2 a); float2 h(float2 a); float2 v; float use(){return f(g(h(v.xy)));}", "Unknown")]
        public void SwizzleLexicalAndNestedBoundaries(string body, string expected)
        { Assert.Equal(expected, Assert.Single(Run(Capture("float f(float a); " + body)).Facts).Kind.ToString()); }
        [Fact]
        public void SwizzleConditionalCorrelationCoverageAndCumulativeWorkRemainExact()
        {
            var route = Capture("float f(float2 a,int2 b); int f(int2 a,float2 b); float f(float2 a,float2 b);\n#if defined(FEATURE)\nfloat3 x; int4 y;\n#else\nint2 x; float2 y;\n#endif\nfloat use(){return f(x.yx,y.rg);}");
            var result = Run(route);
            Assert.Equal(ArgumentRelationCoverage.Complete, result.Coverage);
            Assert.Equal(2, result.Facts.Count(f => f.Kind == ArgumentApplicabilityKind.KnownApplicable));
            Assert.DoesNotContain(result.Facts, f => f.Kind == ArgumentApplicabilityKind.KnownApplicable && f.Overload.Symbol.FunctionSignature!.Parameters.All(p => p.Type.Name == "float2"));
            Assert.Equal(ArgumentRelationExecution.Accepted, Run(route, result.Work).Execution);
            var failure = Run(route, result.Work - 1);
            Assert.Equal(ArgumentRelationExecution.BudgetExceeded, failure.Execution); Assert.Empty(failure.Facts);
            using var cancellation = new CancellationTokenSource();
            Assert.Throws<OperationCanceledException>(() => Run(route, cancellation: cancellation.Token, checkpoint: work => { if (work == result.ExtractionWork / 2) { cancellation.Cancel(); } }));
            foreach (string alternative in new[] { "", "bool2 v;", "float2 v;" })
            {
                var gap = Run(Capture("float f(float a);\n#if defined(FEATURE)\nfloat4 v;\n#else\n" + alternative + "\n#endif\nfloat use(){return f(v.w);}"));
                Assert.Equal(ArgumentRelationCoverage.HasUnknown, gap.Coverage);
                Assert.Contains(gap.Facts, f => f.Kind == ArgumentApplicabilityKind.KnownApplicable);
                Assert.Contains(gap.Facts, f => f.Kind == ArgumentApplicabilityKind.Unknown);
            }
        }
        [Fact]
        public void SwizzleSameProjectionAcrossReceiverWidthsKeepsConditionalCoverage()
        {
            var route = Capture("float f(float a);\n#if defined(FEATURE)\nfloat2 v;\n#else\nfloat4 v;\n#endif\nfloat use(){return f(v.x);}");
            var result = Run(route);
            Assert.Equal(ArgumentRelationCoverage.Complete, result.Coverage);
            Assert.All(result.Facts, fact => Assert.Equal(ArgumentApplicabilityKind.KnownApplicable, fact.Kind));
            var covered = route.Conditions.False;
            foreach (var fact in result.Facts) { covered = route.Conditions.Or(covered, fact.Condition); }
            Assert.False(route.Conditions.IsSatisfiable(route.Conditions.Not(covered), maximumAtoms: 32));
        }
        [Theory]
        [InlineData("", "S v;", "v", "KnownApplicable")]
        [InlineData("in", "S v;", "v", "KnownApplicable")]
        [InlineData("out", "S v;", "v", "Unknown")]
        [InlineData("inout", "T v;", "v", "Unknown")]
        [InlineData("", "T v;", "v", "NoMatch")]
        [InlineData("", "S g();", "g()", "KnownApplicable")]
        [InlineData("", "Missing v;", "v", "Unknown")]
        public void StructureIdentityUsesIndependentDeclarationContexts(string direction, string declarations, string argument, string expected)
        {
            var result = Run(Capture("struct S {float x;}; struct T {float x;}; float f(" + direction + " S a); " + declarations + " float use(){return f(" + argument + ");}"));
            Assert.Equal(expected, Assert.Single(result.Facts).Kind.ToString());
        }
        [Theory]
        [InlineData("float f(S a); S<float> v; float use(){return f(v);}", "Unknown")]
        [InlineData("float f(S a); S<int> v; float use(){return f(v);}", "Unknown")]
        [InlineData("float f(S<float> a); S v; float use(){return f(v);}", "Unknown")]
        [InlineData("float f(S a); S<float> g(); float use(){return f(g());}", "Unknown")]
        [InlineData("float f(in const S a); const S v; float use(){return f(v);}", "KnownApplicable")]
        [InlineData("float f(S a); const S g(); float use(){return f(g());}", "KnownApplicable")]
        public void StructureIdentityRequiresOriginalPlainTypeSyntax(string declarations, string expected)
        { Assert.Equal(expected, Assert.Single(Run(Capture("struct S {float x;}; " + declarations)).Facts).Kind.ToString()); }
        [Theory]
        [InlineData("struct S {float x;}; float f(S a); float use(){struct S {float x;}; S v; return f(v);}", "NoMatch")]
        [InlineData("float f(S a); struct S {float x;}; S v; float use(){return f(v);}", "Unknown")]
        [InlineData("S g(); struct S {float x;}; float f(S a); float use(){return f(g());}", "Unknown")]
        [InlineData("struct S {float x;}; float f(S); S v; float use(){return f(v);}", "KnownApplicable")]
        [InlineData("struct S {float x;}; struct S {int x;}; float f(S a); S v; float use(){return f(v);}", "Unknown")]
        public void StructureSlotBindingAndDeclarationOrderAreRequired(string source, string expected)
        { Assert.Equal(expected, Assert.Single(Run(Capture(source)).Facts).Kind.ToString()); }
        [Fact]
        public void StructureConditionalCoverageAndCorrelationDoNotConstructArgumentTuples()
        {
            var route = Capture("struct S {float x;}; struct T {float x;}; float f(S a,T b); float f(T a,S b); float f(S a,S b);\n#if defined(FEATURE)\nS x; T y;\n#else\nT x; S y;\n#endif\nfloat use(){return f(x,y);}");
            var result = Run(route);
            Assert.Equal(ArgumentRelationCoverage.Complete, result.Coverage);
            Assert.Equal(2, result.Facts.Count(f => f.Kind == ArgumentApplicabilityKind.KnownApplicable));
            Assert.DoesNotContain(result.Facts, f => f.Kind == ArgumentApplicabilityKind.KnownApplicable && f.Overload.Symbol.FunctionSignature!.Parameters.All(p => p.Type.Name == "S"));
            var conditional = Run(Capture("#if defined(FEATURE)\nstruct S {float x;};\n#else\nstruct S {int x;};\n#endif\nfloat f(S a); S v; float use(){return f(v);}"));
            Assert.Equal(ArgumentRelationCoverage.Complete, conditional.Coverage);
            Assert.All(conditional.Facts, f => Assert.Equal(ArgumentApplicabilityKind.KnownApplicable, f.Kind));
            var gap = Run(Capture("#if defined(FEATURE)\nstruct S {float x;};\n#endif\nfloat f(S a); S v; float use(){return f(v);}"));
            Assert.Equal(ArgumentRelationCoverage.HasUnknown, gap.Coverage);
            Assert.Contains(gap.Facts, f => f.Kind == ArgumentApplicabilityKind.Unknown);
        }
        [Fact]
        public void StructureResolverRejectsForeignAndWrongSlotAttachments()
        {
            var route = Capture("struct S {float x;}; float f(S a); S v; float use(){return f(v);}");
            var foreign = Capture("struct S {float x;}; float f(S a); S v; float use(){return f(v);}");
            var region = route.Analysis.Regions.Single(r => r.Composition.Semantics.RootScope.Symbols.Any(s => s.Name == "v"));
            var variable = region.Composition.Semantics.RootScope.Symbols.Single(s => s.Name == "v");
            var functionRegion = route.Analysis.Regions.Single(r => r.Composition.Semantics.RootScope.Symbols.Any(s => s.Name == "f"));
            var function = functionRegion.Composition.Semantics.RootScope.Symbols.Single(s => s.Name == "f");
            var budget = new GuardedCallBudget(CancellationToken.None);
            var resolver = new ContextualStructureIdentity(route.Analysis, route.Conditions, budget.Tick, budget.Fact, CancellationToken.None);
            Assert.Empty(resolver.Resolve(new CallDeclarationRef(region, variable), function.FunctionSignature!.Parameters[0].Type, null, route.Conditions.True));
            var foreignRegion = foreign.Analysis.Regions.Single(r => r.Composition.Semantics.RootScope.Symbols.Any(s => s.Name == "v"));
            Assert.Empty(resolver.Resolve(new CallDeclarationRef(foreignRegion, foreignRegion.Composition.Semantics.RootScope.Symbols.Single(s => s.Name == "v")), variable.Type, null, route.Conditions.True));
            Assert.NotEmpty(resolver.Resolve(new CallDeclarationRef(region, variable), variable.Type, null, route.Conditions.True));
        }
        [Fact]
        public void StructureIdentityForwardsOptionalSatWorkWithoutChangingDefaultAccounting()
        {
            var route = Capture("#if defined(A) && (defined(B) || defined(C))\nstruct S {float x;};\nS v;\n#endif\nfloat use(){return 1;}");
            var region = route.Analysis.Regions.Single(r => r.Composition.Semantics.RootScope.Symbols.Any(s => s.Name == "v"));
            var symbol = region.Composition.Semantics.RootScope.Symbols.Single(s => s.Name == "v");
            var declaration = new CallDeclarationRef(region, symbol);
            var ordinary = new GuardedCallBudget(CancellationToken.None);
            Assert.Single(new ContextualStructureIdentity(route.Analysis, route.Conditions, ordinary.Tick, ordinary.Fact, CancellationToken.None)
                .Resolve(declaration, symbol.Type, null, region.Condition));
            var instrumented = new GuardedCallBudget(CancellationToken.None);
            int satWork = 0;
            Assert.Single(new ContextualStructureIdentity(route.Analysis, route.Conditions, instrumented.Tick, instrumented.Fact, CancellationToken.None, () => satWork++)
                .Resolve(declaration, symbol.Type, null, region.Condition));
            Assert.True(satWork > 50);
            Assert.Equal(ordinary.Work, instrumented.Work);
            Assert.Equal(ordinary.Facts, instrumented.Facts);
            Assert.Throws<OperationCanceledException>(() => new ContextualStructureIdentity(route.Analysis, route.Conditions,
                ordinary.Tick, ordinary.Fact, CancellationToken.None, () => throw new OperationCanceledException())
                .Resolve(declaration, symbol.Type, null, region.Condition));
        }
        [Fact]
        public void StructureResolutionChargesRecoveryFactsAndChecksCancellationInsideResolver()
        {
            var route = Capture("struct S {float x;}; float f(S a); S v; float use(){return f(v);}");
            var region = route.Analysis.Regions.Single(r => r.Composition.Semantics.RootScope.Symbols.Any(s => s.Name == "v"));
            var symbol = region.Composition.Semantics.RootScope.Symbols.Single(s => s.Name == "v");
            var declaration = new CallDeclarationRef(region, symbol);
            var baseline = new GuardedCallBudget(CancellationToken.None);
            Assert.Single(new ContextualStructureIdentity(route.Analysis, route.Conditions, baseline.Tick, baseline.Fact, CancellationToken.None).Resolve(declaration, symbol.Type, null, route.Conditions.True));
            var noFacts = new GuardedCallBudget(CancellationToken.None, factLimit: 0);
            Assert.Throws<GuardedQueryBudgetException>(() => new ContextualStructureIdentity(route.Analysis, route.Conditions, noFacts.Tick, noFacts.Fact, CancellationToken.None).Resolve(declaration, symbol.Type, null, route.Conditions.True));
            using var cancellation = new CancellationTokenSource();
            var interrupted = new GuardedCallBudget(cancellation.Token, checkpoint: work => { if (work == baseline.Work / 2) { cancellation.Cancel(); } });
            Assert.Throws<OperationCanceledException>(() => new ContextualStructureIdentity(route.Analysis, route.Conditions, interrupted.Tick, interrupted.Fact, cancellation.Token).Resolve(declaration, symbol.Type, null, route.Conditions.True));
        }

        [Theory]
        [InlineData("float use(){float<int> x; return f(x+1);}")]
        [InlineData("float use(float<int> x){return f(x+1);}")]
        [InlineData("float<int> first,x; float use(){return f(x+1);}")]
        [InlineData("float use(){float<int> first,x; return f(x+1);}")]
        [InlineData("float2<int> v; float use(){return f(v.x+1);}")]
        [InlineData("float use(float2<int> v){return f(v.x+1);}")]
        [InlineData("float2<int> first,v; float use(){return f(v.x+1);}")]
        [InlineData("float use(){float2<int> first,v; return f(v.x+1);}")]
        public void ArithmeticRejectsLossyGenericOperandTypeSyntax(string body)
        {
            var result = Run(Capture("float f(float a); " + body));
            Assert.Equal(ArgumentRelationCoverage.HasUnknown, result.Coverage);
            Assert.Equal(ArgumentApplicabilityKind.Unknown, Assert.Single(result.Facts).Kind);
        }
        [Theory]
        [InlineData("float use(){const float x; return f(x+1);}")]
        [InlineData("float use(in const float x){return f(x+1);}")]
        [InlineData("static const float first,x; float use(){return f(x+1);}")]
        [InlineData("float use(){const float first,x; return f(x+1);}")]
        [InlineData("const float2 v; float use(){return f(v.x+1);}")]
        [InlineData("float use(in const float2 v){return f(v.x+1);}")]
        [InlineData("static const float2 first,v; float use(){return f(v.x+1);}")]
        [InlineData("float use(){const float2 first,v; return f(v.x+1);}")]
        public void ArithmeticCertifiesPlainModifiedOperandSlotsIncludingSecondaryDeclarators(string body)
        {
            var result = Run(Capture("float f(float a); " + body));
            Assert.Equal(ArgumentRelationCoverage.Complete, result.Coverage);
            Assert.Equal(ArgumentApplicabilityKind.KnownApplicable, Assert.Single(result.Facts).Kind);
        }
        [Theory]
        [InlineData("float", "x")]
        [InlineData("float2", "x.r")]
        public void ArithmeticFailedTypeCertificatesRetainConditionalUnknownFacts(string type, string argument)
        {
            var route = Capture("float f(float a);\n#if defined(FEATURE)\n" + type + " x;\n#else\n" + type + "<int> first,x;\n#endif\nfloat use(){return f(" + argument + "+1);}");
            var result = Run(route);
            Assert.Equal(ArgumentRelationCoverage.HasUnknown, result.Coverage);
            var known = Assert.Single(result.Facts, f => f.Kind == ArgumentApplicabilityKind.KnownApplicable);
            var unknown = Assert.Single(result.Facts, f => f.Kind == ArgumentApplicabilityKind.Unknown);
            Assert.False(route.Conditions.IsSatisfiable(route.Conditions.And(known.Condition, unknown.Condition), maximumAtoms: 32));
            Assert.False(route.Conditions.IsSatisfiable(route.Conditions.Not(route.Conditions.Or(known.Condition, unknown.Condition)), maximumAtoms: 32));
        }
        [Fact]
        public void OwnedDeclaredTypeSyntaxRejectsForeignAndWrongTypeAttachments()
        {
            var route = Capture("float x; float f(float a); float use(){return f(x+1);}");
            var foreign = Capture("float x; float f(float a); float use(){return f(x+1);}");
            var region = route.Analysis.Regions.Single(r => r.Composition.Semantics.RootScope.Symbols.Any(s => s.Name == "x"));
            var symbol = region.Composition.Semantics.RootScope.Symbols.Single(s => s.Name == "x");
            var foreignRegion = foreign.Analysis.Regions.Single(r => r.Composition.Semantics.RootScope.Symbols.Any(s => s.Name == "x"));
            var foreignSymbol = foreignRegion.Composition.Semantics.RootScope.Symbols.Single(s => s.Name == "x");
            var budget = new GuardedCallBudget(CancellationToken.None);
            var syntax = new OwnedDeclaredTypeSyntax(route.Analysis, budget.Tick);
            Assert.Null(syntax.Slot(new CallDeclarationRef(foreignRegion, foreignSymbol), foreignSymbol.Type, null));
            Assert.Null(syntax.Slot(new CallDeclarationRef(region, symbol), HlslNumericTypes.Create(HlslNumericBase.Int, 1), null));
            var slot = syntax.Slot(new CallDeclarationRef(region, symbol), symbol.Type, null);
            Assert.NotNull(slot); Assert.Equal("float", syntax.PlainTypeName(slot!)!.Text);
            using var cancellation = new CancellationTokenSource();
            var interrupted = new GuardedCallBudget(cancellation.Token, checkpoint: work => { if (work == budget.Work / 2) { cancellation.Cancel(); } });
            Assert.Throws<OperationCanceledException>(() => new OwnedDeclaredTypeSyntax(route.Analysis, interrupted.Tick).Slot(new CallDeclarationRef(region, symbol), symbol.Type, null));
        }
        [Fact]
        public void ShallowArithmeticAllOperatorsAndOrderedScalarPairs()
        {
            foreach (string op in new[] { "+", "-", "*", "/" })
            foreach (string left in new[] { "int", "float" })
            foreach (string right in new[] { "int", "float" })
            {
                string resultType = left == "int" && right == "int" ? "int" : "float";
                string source = "float f(" + resultType + " a); " + left + " x; " + right + " y; float use(){return f(x" + op + "y);}";
                var result = Run(Capture(source));
                Assert.Equal(ArgumentRelationCoverage.Complete, result.Coverage);
                Assert.Equal(ArgumentApplicabilityKind.KnownApplicable, Assert.Single(result.Facts).Kind);
                if (resultType == "float")
                { Assert.Equal(ArgumentApplicabilityKind.NoMatch, Assert.Single(Run(Capture(source.Replace("float f(float a)", "float f(int a)", StringComparison.Ordinal))).Facts).Kind); }
            }
        }
        [Theory]
        [InlineData("", "1/0")]
        [InlineData("int2 v; int3 w;", "v.x+w.r")]
        [InlineData("float2 v; int3 w;", "v.x/w.r")]
        [InlineData("", "1.0 + 2.0")]
        public void ShallowArithmeticIsStaticAndSupportsScalarReadSwizzles(string declarations, string argument)
        {
            var result = Run(Capture("float f(float a); " + declarations + " float use(){return f(" + argument + ");}"));
            Assert.Equal(ArgumentRelationCoverage.Complete, result.Coverage);
            Assert.Equal(ArgumentApplicabilityKind.KnownApplicable, Assert.Single(result.Facts).Kind);
        }
        [Fact]
        public void ArithmeticIntegerDivisionIncludingZeroKeepsIntResultAndOverlap()
        {
            foreach (string argument in new[] { "3/2", "1/0" })
            {
                var exact = Run(Capture("float f(int a); float use(){return f(" + argument + ");}"));
                Assert.Equal(ArgumentApplicabilityKind.KnownApplicable, Assert.Single(exact.Facts).Kind);
                var overlap = Run(Capture("float f(int a); float f(float a); float use(){return f(" + argument + ");}"));
                Assert.Equal(2, overlap.Facts.Count);
                Assert.All(overlap.Facts, fact => Assert.Equal(ArgumentApplicabilityKind.KnownApplicable, fact.Kind));
            }
        }
        [Fact]
        public void ArithmeticReadOnlyMarkerRejectsAllOutputResultsButNotHistoricalUnmarkedScalars()
        {
            foreach (string direction in new[] { "out", "inout" })
            foreach (string target in new[] { "int", "float" })
            foreach (string expression in new[] { "1+2", "1.0+2.0" })
            { Assert.Equal(ArgumentApplicabilityKind.Unknown, Assert.Single(Run(Capture("float f(" + direction + " " + target + " a); float use(){return f(" + expression + ");}")).Facts).Kind); }
            foreach (string argument in new[] { "v", "1" })
            { Assert.Equal(ArgumentApplicabilityKind.KnownApplicable, Assert.Single(Run(Capture("float f(out int a); int v; float use(){return f(" + argument + ");}")).Facts).Kind); }
        }
        [Theory]
        [InlineData("x%y")]
        [InlineData("x<<y")]
        [InlineData("x>>y")]
        [InlineData("x&y")]
        [InlineData("x|y")]
        [InlineData("x^y")]
        [InlineData("x&&y")]
        [InlineData("x||y")]
        [InlineData("x<y")]
        [InlineData("x==y")]
        [InlineData("x=y")]
        [InlineData("x+y+1")]
        [InlineData("x+y*1")]
        [InlineData("(x+y)")]
        [InlineData("(x)+y")]
        [InlineData("-x+y")]
        [InlineData("(float)x+y")]
        [InlineData("x[0]+y")]
        [InlineData("float(x)+y")]
        [InlineData("g()+y")]
        [InlineData("s.field+y")]
        [InlineData("v+y")]
        [InlineData("m+m")]
        [InlineData("v.xy+v.xy")]
        [InlineData("u+y")]
        [InlineData("b+y")]
        [InlineData("h+y")]
        [InlineData("d+y")]
        [InlineData("1u+y")]
        [InlineData("1e2+y")]
        [InlineData("0x12+y")]
        [InlineData("true+y")]
        [InlineData("g(x+y)")]
        public void ArithmeticUnsupportedShapesRemainUnknown(string expression)
        {
            var result = Run(Capture("struct S {int field;}; S s; int x; int y; float2 v; float2x2 m; uint u; bool b; half h; double d; int g(); float f(float a); float use(){return f(" + expression + ");}"));
            Assert.Equal(ArgumentRelationCoverage.HasUnknown, result.Coverage);
            Assert.Equal(ArgumentApplicabilityKind.Unknown, Assert.Single(result.Facts).Kind);
        }
        [Fact]
        public void ArithmeticConditionalPairingPrunesImpossiblePairsAndRetainsGaps()
        {
            // Only mixed pairs exist. A global union would incorrectly manufacture int+int.
            var route = Capture("float f(int a);\n#if defined(FEATURE)\nint x; float y;\n#else\nfloat x; int y;\n#endif\nfloat use(){return f(x+y);}");
            var result = Run(route);
            Assert.Equal(ArgumentRelationCoverage.Complete, result.Coverage);
            Assert.NotEmpty(result.Facts);
            Assert.All(result.Facts, f => Assert.Equal(ArgumentApplicabilityKind.NoMatch, f.Kind));
            foreach (string alternative in new[] { "", "bool x;", "float2 x;" })
            {
                var gap = Run(Capture("float f(float a); int y;\n#if defined(FEATURE)\nint x;\n#else\n" + alternative + "\n#endif\nfloat use(){return f(x+y);}"));
                Assert.Equal(ArgumentRelationCoverage.HasUnknown, gap.Coverage);
                Assert.Contains(gap.Facts, f => f.Kind == ArgumentApplicabilityKind.KnownApplicable);
                Assert.Contains(gap.Facts, f => f.Kind == ArgumentApplicabilityKind.Unknown);
            }
            var decoy = Run(Capture("float f(int a,float b); float f(float a,int b); float f(int a,int b);\n#if defined(FEATURE)\nint x; float y;\n#else\nfloat x; int y;\n#endif\nfloat use(){return f(x+1,y+1);}"));
            Assert.Equal(ArgumentRelationCoverage.Complete, decoy.Coverage);
            Assert.Equal(2, decoy.Facts.Count(f => f.Kind == ArgumentApplicabilityKind.KnownApplicable));
            Assert.DoesNotContain(decoy.Facts, f => f.Kind == ArgumentApplicabilityKind.KnownApplicable && f.Overload.Symbol.FunctionSignature!.Parameters.All(p => p.Type.Name == "int"));
        }
        [Theory]
        [InlineData("int x; float use(){float2 x;return f(x+1);}", "Unknown")]
        [InlineData("float use(){return f(x+1);int x;}", "Unknown")]
        [InlineData("float use(){return f(x+1);} int x;", "Unknown")]
        [InlineData("float use(){return f(missing+1);}", "Unknown")]
        [InlineData("float use(int x){return f(x+1);}", "KnownApplicable")]
        public void ArithmeticStillRequiresLexicalOperandEvidence(string body, string expected)
        { Assert.Equal(expected, Assert.Single(Run(Capture("float f(float a); " + body)).Facts).Kind.ToString()); }
        [Fact]
        public void ArithmeticWorkBoundaryFactCapAndPairingCancellationAreAtomic()
        {
            var route = Capture("float f(float a); int x; float y; float use(){return f(x+y);}");
            var baseline = Run(route);
            Assert.Equal(ArgumentRelationExecution.Accepted, Run(route, baseline.Work).Execution);
            var failure = Run(route, baseline.Work - 1);
            Assert.Equal(ArgumentRelationExecution.BudgetExceeded, failure.Execution); Assert.Empty(failure.Facts);
            Assert.Equal(baseline.Work - 1, failure.Work);
            var site = Assert.Single(Sites(route));
            // Six facts cover target/operand references and types; the seventh is the pair.
            var pairingBudget = new GuardedCallBudget(CancellationToken.None, factLimit: 6);
            Assert.Throws<GuardedQueryBudgetException>(() => ConditionalArgumentInputs.EvaluateShared(route.Analysis, route.Conditions, site.Region, site.Call, pairingBudget, CancellationToken.None));
            int pairWork = pairingBudget.Work;
            Assert.True(pairWork > 0);
            var noFacts = Run(route, 1); Assert.Empty(noFacts.Facts);
            using var cancellation = new CancellationTokenSource();
            Assert.Throws<OperationCanceledException>(() => Run(route, cancellation: cancellation.Token, checkpoint: work => { if (work == pairWork) { cancellation.Cancel(); } }));
            var exhaustedBudget = new GuardedCallBudget(CancellationToken.None, factLimit: 4);
            Assert.Throws<GuardedQueryBudgetException>(() => ConditionalArgumentInputs.EvaluateShared(route.Analysis, route.Conditions, site.Region, site.Call, exhaustedBudget, CancellationToken.None));
        }
        private const string Overloads = "float f(float2 a, int2 b);\nint f(int2 a, float2 b);\nfloat f(float2 a, float2 b);\n";
        [Fact]
        public void MacroNamesAndConditionalTypesKeepTwoArgumentsCorrelatedWithoutDecoyTuple()
        {
            var route = Capture(Overloads + "#if FEATURE\n#define X left\n#define Y right\nfloat2 left; int2 right;\n#else\n#define X right\n#define Y left\nfloat2 left; int2 right;\n#endif\nfloat use(){return f(X,Y);}");
            var results = All(route); Assert.Equal(2, results.Length);
            Assert.All(results, r => Assert.Equal(ArgumentRelationCoverage.Complete, r.Coverage));
            var facts = results.SelectMany(r => r.Facts).ToArray();
            Assert.DoesNotContain(facts, f => f.Kind == ArgumentApplicabilityKind.KnownApplicable && f.Overload.Symbol.FunctionSignature!.Parameters.All(p => p.Type.Name == "float2"));
            Assert.Equal(2, facts.Count(f => f.Kind == ArgumentApplicabilityKind.KnownApplicable));
            var known = facts.Where(f => f.Kind == ArgumentApplicabilityKind.KnownApplicable).ToArray();
            Assert.False(route.Conditions.IsSatisfiable(route.Conditions.And(known[0].Condition, known[1].Condition), maximumAtoms: 32));
            Assert.False(route.Conditions.IsSatisfiable(route.Conditions.Not(route.Conditions.Or(known[0].Condition, known[1].Condition)), maximumAtoms: 32));

            var types = Capture(Overloads + "#if FEATURE\nfloat2 x; int2 y;\n#else\nint2 x; float2 y;\n#endif\nfloat use(){return f(x,y);}");
            var typed = Run(types);
            Assert.Equal(ArgumentRelationCoverage.Complete, typed.Coverage);
            Assert.Equal(2, typed.Facts.Count(f => f.Kind == ArgumentApplicabilityKind.KnownApplicable));
            Assert.DoesNotContain(typed.Facts, f => f.Kind == ArgumentApplicabilityKind.KnownApplicable && f.Overload.Symbol.FunctionSignature!.Parameters.All(p => p.Type.Name == "float2"));
        }
        [Fact]
        public void ParsedStructuredSignaturesKeepOrdinaryAndConditionalDeclarationOwners()
        {
            var route = Capture("float f(float x);\n#if FEATURE\nint f(float x);\n#else\nfloat f(int x);\n#endif\nfloat use(){return f(1.0);}");
            var result = Run(route);
            Assert.Equal(ArgumentRelationCoverage.Complete, result.Coverage);
            Assert.Equal(3, result.Facts.Count);
            Assert.Equal(2, result.Facts.Count(f => f.Kind == ArgumentApplicabilityKind.KnownApplicable));
            Assert.Equal(3, result.Facts.Select(f => f.Overload.Owner).Distinct().Count());
            foreach (var fact in result.Facts)
            {
                Assert.Contains(fact.Overload.Symbol, fact.Overload.Owner.Symbols);
                Assert.True(fact.Overload.Symbol.FunctionSignature!.IsComplete);
            }
        }
        [Fact]
        public void MissingConditionalArgumentRegionIsUnknownNotNoMatch()
        {
            var route = Capture("float f(float x);\n#if FEATURE\nfloat x;\n#endif\nfloat use(){return f(x);}");
            var result = Run(route);
            Assert.Equal(ArgumentRelationCoverage.HasUnknown, result.Coverage);
            Assert.Single(result.Facts, f => f.Kind == ArgumentApplicabilityKind.KnownApplicable);
            Assert.Single(result.Facts, f => f.Kind == ArgumentApplicabilityKind.Unknown);
            Assert.DoesNotContain(result.Facts, f => f.Kind == ArgumentApplicabilityKind.NoMatch);
        }
        [Theory]
        [InlineData("float x;\nfloat use(){int2 x;return f(x);}", nameof(ArgumentApplicabilityKind.NoMatch))]
        [InlineData("float use(){return f(x);float x;}", nameof(ArgumentApplicabilityKind.Unknown))]
        [InlineData("float use(){return f(x);}\nfloat x;", nameof(ArgumentApplicabilityKind.Unknown))]
        [InlineData("float use(float x){return f(x);}", nameof(ArgumentApplicabilityKind.KnownApplicable))]
        public void LexicalBindingAndDeclarationOrderAreNotGlobalNameGuesses(string body, string expected)
        {
            var result = Run(Capture("float f(float a);\n" + body));
            Assert.Equal(expected, Assert.Single(result.Facts).Kind.ToString());
        }
        [Theory]
        [InlineData("float f(float a[2]);", "1.0")]
        [InlineData("float f(bool2 a);", "x")]
        [InlineData("float f(float a);", "1u")]
        [InlineData("float f(float a);", "1.0 % 2.0")]
        public void IncompleteSignaturesUnsupportedTypesAndExpressionsStayUnknown(string declaration, string argument)
        {
            var result = Run(Capture(declaration + "\nfloat2 x;\nfloat use(){return f(" + argument + ");}"));
            Assert.Equal(ArgumentRelationCoverage.HasUnknown, result.Coverage);
            Assert.Equal(ArgumentApplicabilityKind.Unknown, Assert.Single(result.Facts).Kind);
        }
        [Theory]
        [InlineData("float2 x; float use(){return f(x);}", "KnownApplicable")]
        [InlineData("float use(in float2 x){return f(x);}", "KnownApplicable")]
        [InlineData("float2 x; float use(){int3 x;return f(x);}", "NoMatch")]
        [InlineData("float use(){return f(x);float2 x;}", "Unknown")]
        [InlineData("float use(){return f(x);} float2 x;", "Unknown")]
        [InlineData("float2 g(float2 x); int3 g(int3 x); float2 x; float use(){return f(g(x));}", "KnownApplicable")]
        [InlineData("float2 g(); int3 g(); float use(){return f(g());}", "Unknown")]
        [InlineData("float2 g(float2 x); float2 h(); float use(){return f(g(h()));}", "Unknown")]
        [InlineData("float2 use(){return f(use());}", "Unknown")]
        [InlineData("float use(){return f(1);}", "NoMatch")]
        [InlineData("float use(){return f(1.0);}", "NoMatch")]
        [InlineData("float use(){return f(1u);}", "Unknown")]
        [InlineData("float use(){return f(1e2);}", "Unknown")]
        [InlineData("float use(){return f(0x12);}", "Unknown")]
        [InlineData("float use(){return f(-1);}", "Unknown")]
        [InlineData("float use(){return f(true);}", "Unknown")]
        [InlineData("float use(){return f(float2(1,2));}", "Unknown")]
        [InlineData("float2 x; float use(){return f(x.xy);}", "KnownApplicable")]
        public void VectorNamesNestedReturnsAndUnchangedExpressionBoundary(string body, string expected)
        {
            var result = Run(Capture("float f(float2 a);\n" + body));
            Assert.Equal(expected, Assert.Single(result.Facts).Kind.ToString());
        }
        [Theory]
        [InlineData("out", "x")]
        [InlineData("inout", "x")]
        [InlineData("out", "1.0")]
        [InlineData("inout", "g()")]
        public void VectorOutputDirectionDoesNotPretendToProveWritability(string direction, string argument)
        {
            var result = Run(Capture("float f(" + direction + " float2 a); float2 x; float2 g(); float use(){return f(" + argument + ");}"));
            Assert.Equal(ArgumentRelationCoverage.HasUnknown, result.Coverage);
            Assert.Equal(ArgumentApplicabilityKind.Unknown, Assert.Single(result.Facts).Kind);
        }
        [Fact]
        public void VectorConditionalBindingsMissingCoverageAndNoncallablePruning()
        {
            var route = Capture("float f(float2 a,int3 b); int f(int3 a,float2 b); float f(float2 a,float2 b);\n#if defined(FEATURE)\nfloat2 x; int3 y;\n#else\nint3 x; float2 y;\n#endif\nfloat use(){return f(x,y);}");
            var result = Run(route);
            Assert.Equal(ArgumentRelationCoverage.Complete, result.Coverage);
            Assert.Equal(2, result.Facts.Count(f => f.Kind == ArgumentApplicabilityKind.KnownApplicable));
            Assert.DoesNotContain(result.Facts, f => f.Kind == ArgumentApplicabilityKind.KnownApplicable && f.Overload.Symbol.FunctionSignature!.Parameters.All(p => p.Type.Name == "float2"));
            var gap = Run(Capture("float f(float2 a);\n#if defined(FEATURE)\nfloat2 x;\n#endif\nfloat use(){return f(x);}"));
            Assert.Equal(ArgumentRelationCoverage.HasUnknown, gap.Coverage);
            Assert.Contains(gap.Facts, f => f.Kind == ArgumentApplicabilityKind.KnownApplicable);
            var pruned = Run(Capture("float f(float2 a);\n#if defined(FEATURE)\nfloat2 g();\n#else\nint g;\n#endif\n#if defined(FEATURE)\nfloat use(){return f(g());}\n#endif"));
            Assert.Equal(ArgumentRelationCoverage.Complete, pruned.Coverage);
            Assert.Equal(ArgumentApplicabilityKind.KnownApplicable, Assert.Single(pruned.Facts).Kind);
        }
        [Fact]
        public void VectorExtractionAndNestedRelationBudgetAndCancellationAreAtomic()
        {
            var route = Capture("float f(float2 a); float2 g(float2 a); float2 x; float use(){return f(g(x));}");
            var baseline = Run(route);
            Assert.Equal(ArgumentRelationExecution.Accepted, baseline.Execution);
            Assert.Equal(ArgumentRelationExecution.Accepted, Run(route, baseline.Work).Execution);
            var exhausted = Run(route, baseline.Work - 1);
            Assert.Equal(ArgumentRelationExecution.BudgetExceeded, exhausted.Execution);
            Assert.Empty(exhausted.Facts);
            var extracted = Run(route, baseline.ExtractionWork);
            Assert.Equal(ArgumentRelationExecution.BudgetExceeded, extracted.Execution);
            Assert.Empty(extracted.Facts);
            using var cancellation = new CancellationTokenSource();
            Assert.Throws<OperationCanceledException>(() => Run(route, cancellation: cancellation.Token, checkpoint: work => {
                if (work == baseline.ExtractionWork) { cancellation.Cancel(); }
            }));
        }
        [Theory]
        [InlineData("float2x3 x; float use(){return f(x);}", "KnownApplicable")]
        [InlineData("float use(in float2x3 x){return f(x);}", "KnownApplicable")]
        [InlineData("float2x3 x; float use(){float3x2 x;return f(x);}", "NoMatch")]
        [InlineData("float use(){return f(x);float2x3 x;}", "Unknown")]
        [InlineData("float use(){return f(x);} float2x3 x;", "Unknown")]
        [InlineData("float2x3 g(float2x3 x); float3x2 g(float3x2 x); float2x3 x; float use(){return f(g(x));}", "KnownApplicable")]
        [InlineData("float2x3 g(); float3x2 g(); float use(){return f(g());}", "Unknown")]
        [InlineData("float2x3 g(float2x3 x); float2x3 h(); float use(){return f(g(h()));}", "Unknown")]
        [InlineData("float2x3 use(){return f(use());}", "Unknown")]
        [InlineData("float use(){return f(1);}", "NoMatch")]
        [InlineData("float use(){return f(1.0);}", "NoMatch")]
        [InlineData("float use(){return f(1u);}", "Unknown")]
        [InlineData("float use(){return f(1e2);}", "Unknown")]
        [InlineData("float use(){return f(0x12);}", "Unknown")]
        [InlineData("float use(){return f(-1);}", "Unknown")]
        [InlineData("float use(){return f(true);}", "Unknown")]
        [InlineData("float use(){return f(float2x3(1,2));}", "Unknown")]
        [InlineData("float2x3 x; float use(){return f(x.xy);}", "Unknown")]
        [InlineData("Alias x; float use(){return f(x);}", "Unknown")]
        [InlineData("int2x3 x; float use(){return f(x);}", "Unknown")]
        [InlineData("float2x3 x[2]; float use(){return f(x[0]);}", "Unknown")]
        [InlineData("row_major float2x3 g(); float use(){return f(g());}", "KnownApplicable")]
        [InlineData("column_major float2x3 g(); float use(){return f(g());}", "KnownApplicable")]
        public void MatrixNamesNestedReturnsAndUnchangedExpressionBoundary(string body, string expected)
        {
            var result = Run(Capture("float f(float2x3 a);\n" + body));
            Assert.Equal(expected, Assert.Single(result.Facts).Kind.ToString());
        }
        [Theory]
        [InlineData("out", "x")]
        [InlineData("inout", "x")]
        [InlineData("out", "1.0")]
        [InlineData("inout", "g()")]
        public void MatrixOutputDirectionDoesNotPretendToProveWritability(string direction, string argument)
        {
            var result = Run(Capture("float f(" + direction + " float2x3 a); float2x3 x; float2x3 g(); float use(){return f(" + argument + ");}"));
            Assert.Equal(ArgumentRelationCoverage.HasUnknown, result.Coverage);
            Assert.Equal(ArgumentApplicabilityKind.Unknown, Assert.Single(result.Facts).Kind);
        }
        [Fact]
        public void MatrixConditionalBindingsMissingCoverageAndNoncallablePruning()
        {
            var route = Capture("float f(float2x3 a,float3x2 b); int f(float3x2 a,float2x3 b); float f(float2x3 a,float2x3 b);\n#if defined(FEATURE)\nfloat2x3 x; float3x2 y;\n#else\nfloat3x2 x; float2x3 y;\n#endif\nfloat use(){return f(x,y);}");
            var result = Run(route);
            Assert.Equal(ArgumentRelationCoverage.Complete, result.Coverage);
            Assert.Equal(2, result.Facts.Count(f => f.Kind == ArgumentApplicabilityKind.KnownApplicable));
            Assert.DoesNotContain(result.Facts, f => f.Kind == ArgumentApplicabilityKind.KnownApplicable && f.Overload.Symbol.FunctionSignature!.Parameters.All(p => p.Type.Name == "float2x3"));
            var gap = Run(Capture("float f(float2x3 a);\n#if defined(FEATURE)\nfloat2x3 x;\n#endif\nfloat use(){return f(x);}"));
            Assert.Equal(ArgumentRelationCoverage.HasUnknown, gap.Coverage);
            Assert.Contains(gap.Facts, f => f.Kind == ArgumentApplicabilityKind.KnownApplicable);
            var pruned = Run(Capture("float f(float2x3 a);\n#if defined(FEATURE)\nfloat2x3 g();\n#else\nint g;\n#endif\n#if defined(FEATURE)\nfloat use(){return f(g());}\n#endif"));
            Assert.Equal(ArgumentRelationCoverage.Complete, pruned.Coverage);
            Assert.Equal(ArgumentApplicabilityKind.KnownApplicable, Assert.Single(pruned.Facts).Kind);
        }
        [Fact]
        public void MatrixExtractionAndNestedRelationBudgetAndCancellationAreAtomic()
        {
            var route = Capture("float f(float2x3 a); float2x3 g(float2x3 a); float2x3 x; float use(){return f(g(x));}");
            var baseline = Run(route);
            Assert.Equal(ArgumentRelationExecution.Accepted, baseline.Execution);
            Assert.Equal(ArgumentRelationExecution.Accepted, Run(route, baseline.Work).Execution);
            var exhausted = Run(route, baseline.Work - 1);
            Assert.Equal(ArgumentRelationExecution.BudgetExceeded, exhausted.Execution);
            Assert.Empty(exhausted.Facts);
            var extracted = Run(route, baseline.ExtractionWork);
            Assert.Equal(ArgumentRelationExecution.BudgetExceeded, extracted.Execution);
            Assert.Empty(extracted.Facts);
            using var cancellation = new CancellationTokenSource();
            Assert.Throws<OperationCanceledException>(() => Run(route, cancellation: cancellation.Token, checkpoint: work => {
                if (work == baseline.ExtractionWork) { cancellation.Cancel(); }
            }));
        }
        [Fact]
        public void OneNestedCallUsesApplicableDeclarationReturnNotBinderCallType()
        {
            var route = Capture("float f(float x);\nfloat g(float x);\nint g(int x);\nfloat use(){return f(g(1.0));}");
            var result = Run(route);
            Assert.Equal(ArgumentRelationCoverage.Complete, result.Coverage);
            Assert.Equal(ArgumentApplicabilityKind.KnownApplicable, Assert.Single(result.Facts).Kind);
            Assert.True(result.Associations > 1); // Includes nested applicability, not final candidates only.
            var conditional = Run(Capture("float f(float x);\n#if FEATURE\nfloat g();\n#else\nint2 g();\n#endif\nfloat use(){return f(g());}"));
            Assert.Equal(ArgumentRelationCoverage.Complete, conditional.Coverage);
            Assert.Contains(conditional.Facts, f => f.Kind == ArgumentApplicabilityKind.KnownApplicable);
            Assert.Contains(conditional.Facts, f => f.Kind == ArgumentApplicabilityKind.NoMatch);
        }
        [Theory]
        [InlineData("float g();\nint g();\nfloat use(){return f(g());}")]
        [InlineData("float g();\nfloat h();\nfloat use(){return f(g(h()));}")]
        [InlineData("float use(){return f(use());}")]
        [InlineData("float g();\nfloat use(){return f(g(1 + 2));}")]
        public void AmbiguousDeepRecursiveAndUnsupportedNestedCallsDegrade(string body)
        {
            var result = Run(Capture("float f(float x);\n" + body));
            Assert.Equal(ArgumentRelationCoverage.HasUnknown, result.Coverage);
            Assert.Equal(ArgumentApplicabilityKind.Unknown, Assert.Single(result.Facts).Kind);
        }
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ImpossibleNonCallableNestedAlternativeDoesNotPoisonKnownCall(bool reverse)
        {
            string declarations = reverse
                ? "#if defined(FEATURE)\nfloat g();\n#else\nint g;\n#endif\n"
                : "#if defined(FEATURE)\nint g;\n#else\nfloat g();\n#endif\n";
            string use = reverse ? "#if defined(FEATURE)\n" : "#if !defined(FEATURE)\n";
            var result = Run(Capture("float f(float x);\n" + declarations + use + "float use(){return f(g());}\n#endif\n"));
            Assert.Equal(ArgumentRelationExecution.Accepted, result.Execution);
            Assert.Equal(ArgumentRelationCoverage.Complete, result.Coverage);
            Assert.Equal(ArgumentApplicabilityKind.KnownApplicable, Assert.Single(result.Facts).Kind);
        }
        [Fact]
        public void DirectRecursiveTargetIsNotResolvedThroughItsDeclaredReturn()
        {
            var result = Run(Capture("float f(float x){return f(x);}"));
            Assert.Equal(ArgumentRelationExecution.Accepted, result.Execution);
            Assert.Equal(ArgumentRelationCoverage.HasUnknown, result.Coverage);
            Assert.Empty(result.Facts);
        }
        [Fact]
        public void ExplicitVeryDeepCallTreeDoesNotRecursivelyWalkArguments()
        {
            var source = "float f(float x);\nfloat g(float x);\nfloat use(){return f(" + string.Concat(Enumerable.Repeat("g(", 40)) + "1.0" + new string(')', 40) + ");}";
            var result = Run(Capture(source));
            Assert.Equal(ArgumentRelationCoverage.HasUnknown, result.Coverage);
            Assert.Equal(ArgumentApplicabilityKind.Unknown, Assert.Single(result.Facts).Kind);
        }
        [Fact]
        public void IrrelevantDeclarationDiscoveryCostIsSeparateFromStableAssociationCost()
        {
            var baseline = Run(Capture("float f(float x);\nfloat use(){return f(1.0);}"));
            foreach (int count in new[] { 8, 32 })
            {
                string irrelevant = string.Concat(Enumerable.Range(0, count).Select(i => "#if IRRELEVANT" + i + "\nfloat unused" + i + ";\n#endif\n"));
                var result = Run(Capture(irrelevant + "float f(float x);\nfloat use(){return f(1.0);}"));
                Assert.Equal(baseline.Associations, result.Associations);
                Assert.Equal(baseline.RelationWork, result.RelationWork);
                Assert.True(result.ExtractionWork > baseline.ExtractionWork);
            }
        }
        [Fact]
        public void ExtractionAndBothRelationsShareOneCumulativeBudgetWithAtomicFailure()
        {
            var route = Capture("float f(float x);\nfloat g(float x);\nfloat use(){return f(g(1.0));}");
            var baseline = Run(route);
            Assert.Equal(ArgumentRelationExecution.Accepted, Run(route, baseline.Work).Execution);
            var failure = Run(route, baseline.Work - 1);
            Assert.Equal(ArgumentRelationExecution.BudgetExceeded, failure.Execution);
            Assert.Equal(ArgumentRelationCoverage.Unproven, failure.Coverage);
            Assert.Empty(failure.Facts); Assert.Equal(baseline.Work - 1, failure.Work);
            var discovery = Run(route, 1);
            Assert.Equal(ArgumentRelationExecution.BudgetExceeded, discovery.Execution); Assert.Empty(discovery.Facts);
        }
        [Fact]
        public void CancellationIsCheckedBeforeAndDuringParsedDiscovery()
        {
            var route = Capture("float f(float x);\nfloat use(){return f(1.0);}");
            using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
            Assert.Throws<OperationCanceledException>(() => Run(route, cancellation: cancelled.Token));
            using var active = new CancellationTokenSource(); int visited = 0;
            Assert.Throws<OperationCanceledException>(() => Run(route, cancellation: active.Token, checkpoint: work =>
            { visited = work; if (work == 12) { active.Cancel(); } }));
            Assert.Equal(12, visited);
        }
        [Fact]
        public void ForeignRegionCallAndArenaAreRejected()
        {
            var route = Capture("float f(float x);\nfloat use(){return f(1.0);}");
            var other = Capture("float f(float x);\nfloat use(){return f(1.0);}");
            var site = Assert.Single(Sites(route)); var foreign = Assert.Single(Sites(other));
            Assert.Throws<ArgumentException>(() => ConditionalArgumentInputs.Evaluate(route.Analysis, route.Conditions, foreign.Region, foreign.Call));
            Assert.Throws<ArgumentException>(() => ConditionalArgumentInputs.Evaluate(route.Analysis, route.Conditions, site.Region, foreign.Call));
            Assert.Throws<ArgumentException>(() => ConditionalArgumentInputs.Evaluate(route.Analysis, new PresenceConditions(), site.Region, site.Call));
        }
    }
}
