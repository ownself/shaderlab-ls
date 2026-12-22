using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.Preprocessing;
using ShaderLab.Semantics;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Text;
using Xunit;

namespace ShaderLab.Tests
{
    // Isolated relation verification: these tests do not enable argument calls in any provider.
    public sealed class ConditionalArgumentApplicabilityTests
    {
        private static HlslSemanticResult Bind(string source) => HlslBinder.Bind(HlslParser.Parse(new TextSnapshot(source, 1)));
        private sealed class Fixture
        {
            internal readonly PresenceConditions Conditions = new PresenceConditions();
            internal readonly HlslSemanticResult Owner = Bind("float f(float2 a, int2 b); int f(int2 a, float2 b); float f(float2 a, float2 b);");
            internal readonly PresenceCondition A;
            internal readonly HlslType FloatVector, IntVector;
            internal readonly ConditionalOverload[] Overloads;
            internal readonly IReadOnlyList<ConditionalArgumentType>[] Arguments;
            internal Fixture(int irrelevant = 0)
            {
                A = Conditions.Atom("A");
                for (int i = 0; i < irrelevant; i++) { Conditions.Atom("irrelevant" + i); }
                var functions = Owner.Symbols.Where(s => s.Kind == HlslSymbolKind.Function).ToArray();
                FloatVector = functions[0].FunctionSignature!.Parameters[0].Type;
                IntVector = functions[0].FunctionSignature!.Parameters[1].Type;
                Overloads = functions.Select(s => new ConditionalOverload(Owner, s, Conditions.True)).ToArray();
                Arguments = new IReadOnlyList<ConditionalArgumentType>[] {
                    new[] { new ConditionalArgumentType(A, FloatVector), new ConditionalArgumentType(Conditions.Not(A), IntVector) },
                    new[] { new ConditionalArgumentType(A, IntVector), new ConditionalArgumentType(Conditions.Not(A), FloatVector) }
                };
            }
            internal ArgumentApplicabilityResult Run(int limit = 100000) => ConditionalArgumentApplicability.Evaluate(Conditions, Conditions.True, Overloads, Arguments, limit);
        }
        [Fact]
        public void StandaloneStructureMetadataWithoutEntryProvenanceIsUnknown()
        {
            var owner = Bind("struct S {float x;}; float f(S a); S v;");
            var conditions = new PresenceConditions();
            var function = owner.Symbols.Single(s => s.Name == "f");
            var variable = owner.Symbols.Single(s => s.Name == "v");
            var result = ConditionalArgumentApplicability.Evaluate(conditions, conditions.True,
                new[] { new ConditionalOverload(owner, function, conditions.True) },
                new IReadOnlyList<ConditionalArgumentType>[] { new[] { new ConditionalArgumentType(conditions.True, variable.Type) } });
            Assert.Equal(ArgumentApplicabilityKind.Unknown, Assert.Single(result.Facts).Kind);
            Assert.True(result.Work > 0);
        }
        [Fact]
        public void CorrelatedPairRejectsImpossibleDecoyAndAgreesWithBooleanOracle()
        {
            var f = new Fixture(); var result = f.Run();
            Assert.Equal(ArgumentRelationExecution.Accepted, result.Execution);
            Assert.Equal(ArgumentRelationCoverage.Complete, result.Coverage);
            Assert.DoesNotContain(result.Facts, x => ReferenceEquals(x.Overload, f.Overloads[2]) && x.Kind == ArgumentApplicabilityKind.KnownApplicable);
            foreach (bool a in new[] { false, true })
            {
                for (int i = 0; i < 3; i++)
                {
                    var active = result.Facts.Where(x => ReferenceEquals(x.Overload, f.Overloads[i]) && f.Conditions.Evaluate(x.Condition, _ => a) == true).ToArray();
                    var fact = Assert.Single(active);
                    Assert.Equal(i == (a ? 0 : 1) ? ArgumentApplicabilityKind.KnownApplicable : ArgumentApplicabilityKind.NoMatch, fact.Kind);
                }
            }
        }
        [Fact]
        public void OrdinaryAndConditionalDefinitionsRetainAnalysisAndSymbolIdentity()
        {
            var f = new Fixture();
            var left = Bind("float f(float2 a, int2 b);"); var right = Bind("float f(float2 a, int2 b);");
            var overloads = new[] { f.Overloads[0], new ConditionalOverload(left, left.Symbols.First(), f.A), new ConditionalOverload(right, right.Symbols.First(), f.Conditions.Not(f.A)) };
            var arguments = new IReadOnlyList<ConditionalArgumentType>[] { new[] { new ConditionalArgumentType(f.Conditions.True, f.FloatVector) }, new[] { new ConditionalArgumentType(f.Conditions.True, f.IntVector) } };
            var result = ConditionalArgumentApplicability.Evaluate(f.Conditions, f.Conditions.True, overloads, arguments);
            Assert.Equal(3, result.Facts.Count);
            Assert.All(result.Facts, x => Assert.Equal(ArgumentApplicabilityKind.KnownApplicable, x.Kind));
            Assert.Equal(overloads, result.Facts.Select(x => x.Overload));
            Assert.NotSame(overloads[1].Owner, overloads[2].Owner);
            Assert.NotSame(overloads[1].Symbol, overloads[2].Symbol);
            Assert.Throws<ArgumentException>(() => new ConditionalOverload(left, right.Symbols.First(), f.A));
        }
        [Fact]
        public void FeasibleUnknownAndAbsentArgumentCoverageAreNotNoMatch()
        {
            var f = new Fixture();
            f.Arguments[1] = new[] { new ConditionalArgumentType(f.A, null), new ConditionalArgumentType(f.Conditions.Not(f.A), f.FloatVector) };
            var result = f.Run();
            Assert.Equal(ArgumentRelationCoverage.HasUnknown, result.Coverage);
            Assert.Contains(result.Facts, x => ReferenceEquals(x.Overload, f.Overloads[0]) && x.Kind == ArgumentApplicabilityKind.Unknown && f.Conditions.Evaluate(x.Condition, _ => true) == true);
            Assert.DoesNotContain(result.Facts, x => ReferenceEquals(x.Overload, f.Overloads[0]) && x.Kind == ArgumentApplicabilityKind.NoMatch && f.Conditions.Evaluate(x.Condition, _ => true) == true);
            f.Arguments[1] = Array.Empty<ConditionalArgumentType>();
            Assert.Equal(ArgumentRelationCoverage.HasUnknown, f.Run().Coverage);
        }
        [Theory]
        [InlineData("bool2")]
        [InlineData("uint4")]
        [InlineData("half3")]
        [InlineData("double2")]
        [InlineData("float1")]
        [InlineData("int2x2")]
        [InlineData("half2x3")]
        [InlineData("double3x2")]
        [InlineData("float1x2")]
        [InlineData("float2x1")]
        [InlineData("Texture2D")]
        [InlineData("float5")]
        [InlineData("Missing")]
        public void UnsupportedTypesRemainUnknownEvenWhenNamesAreEqual(string type)
        {
            var owner = Bind(type + " f(" + type + " a);"); var function = owner.Symbols.First(s => s.Kind == HlslSymbolKind.Function);
            var c = new PresenceConditions();
            var result = ConditionalArgumentApplicability.Evaluate(c, c.True, new[] { new ConditionalOverload(owner, function, c.True) },
                new IReadOnlyList<ConditionalArgumentType>[] { new[] { new ConditionalArgumentType(c.True, function.FunctionSignature!.Parameters[0].Type) } });
            Assert.Equal(ArgumentApplicabilityKind.Unknown, Assert.Single(result.Facts).Kind);
        }
        [Theory]
        [InlineData("float", "int", "", "KnownApplicable")]
        [InlineData("float", "int", "in", "KnownApplicable")]
        [InlineData("float", "int", "out", "Unknown")]
        [InlineData("float", "int", "inout", "Unknown")]
        [InlineData("int", "float", "", "NoMatch")]
        [InlineData("int", "float", "in", "NoMatch")]
        [InlineData("int", "float", "out", "NoMatch")]
        [InlineData("int", "float", "inout", "NoMatch")]
        [InlineData("float", "float", "out", "KnownApplicable")]
        [InlineData("int", "int", "inout", "KnownApplicable")]
        public void FiniteScalarInputConversionTruthTable(string target, string source, string modifier, string expected)
        {
            var owner = Bind("float f(" + modifier + " " + target + " a); " + source + " value;");
            var parameter = owner.Symbols.First(s => s.Kind == HlslSymbolKind.Function).FunctionSignature!.Parameters[0];
            var value = owner.Symbols.Single(s => s.Name == "value").Type;
            Assert.Equal(expected, SupportedArgumentRules.Match(parameter, value, () => { }).ToString());
        }
        [Fact]
        public void ScalarConvertedDecoyIsApplicableInBothCorrelatedRegions()
        {
            var owner = Bind("float f(float a,int b); int f(int a,float b); float f(float a,float b);");
            var functions = owner.Symbols.Where(s => s.Kind == HlslSymbolKind.Function).ToArray();
            var c = new PresenceConditions(); var a = c.Atom("A");
            var v = functions[0].FunctionSignature!.Parameters[0].Type;
            var w = functions[0].FunctionSignature!.Parameters[1].Type;
            var overloads = functions.Select(f => new ConditionalOverload(owner, f, c.True)).ToArray();
            var result = ConditionalArgumentApplicability.Evaluate(c, c.True, overloads,
                new IReadOnlyList<ConditionalArgumentType>[] {
                    new[] { new ConditionalArgumentType(a, v), new ConditionalArgumentType(c.Not(a), w) },
                    new[] { new ConditionalArgumentType(a, w), new ConditionalArgumentType(c.Not(a), v) }
                });
            Assert.Equal(ArgumentRelationCoverage.Complete, result.Coverage);
            foreach (bool enabled in new[] { false, true })
            for (int i = 0; i < overloads.Length; i++)
            {
                var fact = Assert.Single(result.Facts, f => ReferenceEquals(f.Overload, overloads[i]) && c.Evaluate(f.Condition, _ => enabled) == true);
                Assert.Equal(i == 2 || i == (enabled ? 0 : 1) ? ArgumentApplicabilityKind.KnownApplicable : ArgumentApplicabilityKind.NoMatch, fact.Kind);
            }
        }
        [Theory]
        [InlineData("float2", "float2", "", "KnownApplicable")]
        [InlineData("float3", "float3", "in", "KnownApplicable")]
        [InlineData("float4", "float4", "", "KnownApplicable")]
        [InlineData("int2", "int2", "", "KnownApplicable")]
        [InlineData("int3", "int3", "in", "KnownApplicable")]
        [InlineData("int4", "int4", "", "KnownApplicable")]
        [InlineData("float2", "float3", "", "NoMatch")]
        [InlineData("float2", "int2", "", "NoMatch")]
        [InlineData("float2", "float", "", "NoMatch")]
        [InlineData("int", "int4", "", "NoMatch")]
        [InlineData("float2", "float2", "out", "Unknown")]
        [InlineData("float2", "int3", "out", "Unknown")]
        [InlineData("int4", "float", "inout", "Unknown")]
        public void ExactVectorTruthTable(string target, string source, string modifier, string expected)
        {
            var owner = Bind("float f(" + modifier + " " + target + " a); " + source + " value;");
            var function = owner.Symbols.First(s => s.Kind == HlslSymbolKind.Function);
            var value = owner.Symbols.First(s => s.Name == "value").Type;
            var c = new PresenceConditions();
            var result = ConditionalArgumentApplicability.Evaluate(c, c.True,
                new[] { new ConditionalOverload(owner, function, c.True) },
                new IReadOnlyList<ConditionalArgumentType>[] { new[] { new ConditionalArgumentType(c.True, value) } });
            Assert.Equal(expected, Assert.Single(result.Facts).Kind.ToString());
        }
        [Theory]
        [InlineData("float2x3", "float2x3", "", "KnownApplicable")]
        [InlineData("float2x3", "float2x3", "in", "KnownApplicable")]
        [InlineData("float2x3", "float3x2", "", "NoMatch")]
        [InlineData("float2x3", "float", "", "NoMatch")]
        [InlineData("float", "float2x3", "", "NoMatch")]
        [InlineData("float2", "float2x3", "", "NoMatch")]
        [InlineData("float2x3", "float2", "", "NoMatch")]
        [InlineData("float2x3", "float2x3", "row_major", "KnownApplicable")]
        [InlineData("float2x3", "float2x3", "column_major", "KnownApplicable")]
        [InlineData("float2x2", "float", "out", "Unknown")]
        [InlineData("float", "float2x2", "out", "Unknown")]
        [InlineData("float2", "float2x2", "out", "Unknown")]
        [InlineData("float2x2", "float2", "out", "Unknown")]
        [InlineData("float2x3", "float3x2", "out", "Unknown")]
        [InlineData("float2x3", "float2x3", "out", "Unknown")]
        [InlineData("float2x2", "float", "inout", "Unknown")]
        [InlineData("float", "float2x2", "inout", "Unknown")]
        [InlineData("float2", "float2x2", "inout", "Unknown")]
        [InlineData("float2x2", "float2", "inout", "Unknown")]
        [InlineData("float2x3", "float3x2", "inout", "Unknown")]
        [InlineData("float2x3", "float2x3", "inout", "Unknown")]
        public void ExactMatrixDirectionLayoutAndCrossKindTruthTable(string target, string source, string modifier, string expected)
        {
            var owner = Bind("float f(" + modifier + " " + target + " a); " + source + " value;");
            var function = owner.Symbols.First(s => s.Kind == HlslSymbolKind.Function);
            var value = owner.Symbols.First(s => s.Name == "value").Type;
            var c = new PresenceConditions();
            var result = ConditionalArgumentApplicability.Evaluate(c, c.True,
                new[] { new ConditionalOverload(owner, function, c.True) },
                new IReadOnlyList<ConditionalArgumentType>[] { new[] { new ConditionalArgumentType(c.True, value) } });
            Assert.Equal(expected, Assert.Single(result.Facts).Kind.ToString());
        }
        [Theory]
        [InlineData("float2", "float")]
        [InlineData("float3", "float")]
        [InlineData("float4", "float")]
        [InlineData("int2", "int")]
        [InlineData("int3", "int")]
        [InlineData("int4", "int")]
        public void FiniteClassifierChecksBinderVectorShape(string name, string element)
        {
            var type = Bind(name + " value;").Symbols.Single().Type;
            Assert.Equal(HlslTypeKind.Vector, type.Kind);
            Assert.Equal(HlslTypeKind.Scalar, type.ElementType!.Kind);
            Assert.Equal(element, type.ElementType.Name);
            int work = 0;
            Assert.Equal(name, SupportedArgumentRules.ClassifyExactIdentity(type, () => work++));
            Assert.Equal(2, work);
        }
        [Theory]
        [InlineData("bool2 value;")]
        [InlineData("uint4 value;")]
        [InlineData("half3 value;")]
        [InlineData("float1 value;")]
        [InlineData("int2x2 value;")]
        [InlineData("half2x3 value;")]
        [InlineData("double3x2 value;")]
        [InlineData("float1x2 value;")]
        [InlineData("float2x1 value;")]
        [InlineData("float5 value;")]
        [InlineData("Missing value;")]
        [InlineData("float2 value[2];")]
        public void FiniteClassifierDoesNotAuthorizeUnsupportedBinderShapes(string source)
        {
            var type = Bind(source).Symbols.Single(s => s.Name == "value").Type;
            Assert.Null(SupportedArgumentRules.ClassifyExactIdentity(type, () => { }));
        }
        [Fact]
        public void VectorCorrelationCoverageIdentityAndBoundariesStayEntryLocal()
        {
            var owner = Bind("float f(float2 a,int3 b); int f(int3 a,float2 b); float f(float2 a,float2 b);");
            var functions = owner.Symbols.Where(s => s.Kind == HlslSymbolKind.Function).ToArray();
            var c = new PresenceConditions(); var a = c.Atom("A");
            var v = functions[0].FunctionSignature!.Parameters[0].Type;
            var w = functions[0].FunctionSignature!.Parameters[1].Type;
            var overloads = functions.Select(s => new ConditionalOverload(owner, s, c.True)).ToArray();
            var arguments = new IReadOnlyList<ConditionalArgumentType>[] {
                new[] { new ConditionalArgumentType(a, v), new ConditionalArgumentType(c.Not(a), w) },
                new[] { new ConditionalArgumentType(a, w), new ConditionalArgumentType(c.Not(a), v) }
            };
            ArgumentApplicabilityResult Run(int limit = 100000) => ConditionalArgumentApplicability.Evaluate(c, c.True, overloads, arguments, limit);
            var result = Run();
            Assert.Equal(ArgumentRelationCoverage.Complete, result.Coverage);
            Assert.Equal(2, result.Facts.Count(f => f.Kind == ArgumentApplicabilityKind.KnownApplicable));
            Assert.DoesNotContain(result.Facts, f => ReferenceEquals(f.Overload, overloads[2]) && f.Kind == ArgumentApplicabilityKind.KnownApplicable);
            Assert.Equal(ArgumentRelationExecution.Accepted, Run(result.Work).Execution);
            Assert.Empty(Run(result.Work - 1).Facts);
            Assert.Equal(ArgumentRelationExecution.BudgetExceeded, Run(result.Work - 1).Execution);
            arguments[0] = new[] { new ConditionalArgumentType(a, v), new ConditionalArgumentType(c.Not(a), null) };
            Assert.Equal(ArgumentRelationCoverage.HasUnknown, Run().Coverage);
            arguments[0] = new[] { new ConditionalArgumentType(a, v) };
            Assert.Equal(ArgumentRelationCoverage.HasUnknown, Run().Coverage);
            var other = Bind("float f(float2 a,int3 b);");
            var duplicate = new ConditionalOverload(other, other.Symbols.First(), c.True);
            var same = ConditionalArgumentApplicability.Evaluate(c, a, new[] { overloads[0], duplicate }, arguments);
            Assert.Equal(2, same.Facts.Count(f => f.Kind == ArgumentApplicabilityKind.KnownApplicable));
            Assert.NotSame(same.Facts[0].Overload.Owner, same.Facts[1].Overload.Owner);
            arguments[0] = new[] { new ConditionalArgumentType(new PresenceConditions().False, v) };
            Assert.Throws<ArgumentException>(() => Run());
        }
        [Fact]
        public void MatrixCorrelationCoverageIdentityAndBoundariesStayEntryLocal()
        {
            var owner = Bind("float f(float2x3 a,float3x2 b); int f(float3x2 a,float2x3 b); float f(float2x3 a,float2x3 b);");
            var functions = owner.Symbols.Where(s => s.Kind == HlslSymbolKind.Function).ToArray();
            var c = new PresenceConditions(); var a = c.Atom("A");
            var v = functions[0].FunctionSignature!.Parameters[0].Type;
            var w = functions[0].FunctionSignature!.Parameters[1].Type;
            var overloads = functions.Select(s => new ConditionalOverload(owner, s, c.True)).ToArray();
            var arguments = new IReadOnlyList<ConditionalArgumentType>[] {
                new[] { new ConditionalArgumentType(a, v), new ConditionalArgumentType(c.Not(a), w) },
                new[] { new ConditionalArgumentType(a, w), new ConditionalArgumentType(c.Not(a), v) }
            };
            ArgumentApplicabilityResult Run(int limit = 100000) => ConditionalArgumentApplicability.Evaluate(c, c.True, overloads, arguments, limit);
            var result = Run();
            Assert.Equal(ArgumentRelationCoverage.Complete, result.Coverage);
            Assert.Equal(2, result.Facts.Count(f => f.Kind == ArgumentApplicabilityKind.KnownApplicable));
            Assert.DoesNotContain(result.Facts, f => ReferenceEquals(f.Overload, overloads[2]) && f.Kind == ArgumentApplicabilityKind.KnownApplicable);
            Assert.Equal(ArgumentRelationExecution.Accepted, Run(result.Work).Execution);
            Assert.Empty(Run(result.Work - 1).Facts);
            Assert.Equal(ArgumentRelationExecution.BudgetExceeded, Run(result.Work - 1).Execution);
            arguments[0] = new[] { new ConditionalArgumentType(a, v), new ConditionalArgumentType(c.Not(a), null) };
            Assert.Equal(ArgumentRelationCoverage.HasUnknown, Run().Coverage);
            arguments[0] = new[] { new ConditionalArgumentType(a, v) };
            Assert.Equal(ArgumentRelationCoverage.HasUnknown, Run().Coverage);
            var other = Bind("float f(float2x3 a,float3x2 b);");
            var duplicate = new ConditionalOverload(other, other.Symbols.First(), c.True);
            var same = ConditionalArgumentApplicability.Evaluate(c, a, new[] { overloads[0], duplicate }, arguments);
            Assert.Equal(2, same.Facts.Count(f => f.Kind == ArgumentApplicabilityKind.KnownApplicable));
            Assert.NotSame(same.Facts[0].Overload.Owner, same.Facts[1].Overload.Owner);
            arguments[0] = new[] { new ConditionalArgumentType(a, v), new ConditionalArgumentType(c.Not(a), Bind("int2x3 value;").Symbols.Single().Type) };
            var unsupported = Run();
            Assert.Equal(ArgumentRelationCoverage.HasUnknown, unsupported.Coverage);
            Assert.Contains(unsupported.Facts, f => f.Kind == ArgumentApplicabilityKind.KnownApplicable);
            Assert.Contains(unsupported.Facts, f => f.Kind == ArgumentApplicabilityKind.Unknown);
            using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
            Assert.Throws<OperationCanceledException>(() => ConditionalArgumentApplicability.Evaluate(c, c.True, overloads, arguments, cancellation: cancelled.Token));
            arguments[0] = new[] { new ConditionalArgumentType(new PresenceConditions().False, v) };
            Assert.Throws<ArgumentException>(() => Run());
        }
        [Fact]
        public void EveryCanonicalFloatMatrixPairUsesOrderedExactShapeIdentity()
        {
            for (int rows = 2; rows <= 4; rows++)
            for (int columns = 2; columns <= 4; columns++)
            {
                string name = "float" + rows + "x" + columns;
                var type = Bind(name + " value;").Symbols.Single().Type;
                Assert.Equal(HlslTypeKind.Matrix, type.Kind);
                Assert.Equal(HlslTypeKind.Scalar, type.ElementType!.Kind);
                Assert.Equal("float", type.ElementType.Name);
                int work = 0;
                Assert.Equal(name, SupportedArgumentRules.ClassifyExactIdentity(type, () => work++));
                Assert.Equal(2, work);
                for (int otherRows = 2; otherRows <= 4; otherRows++)
                for (int otherColumns = 2; otherColumns <= 4; otherColumns++)
                {
                    string other = "float" + otherRows + "x" + otherColumns;
                    var parameter = Bind("float f(" + other + " a);").Symbols.First().FunctionSignature!.Parameters[0];
                    Assert.Equal(name == other ? ArgumentApplicabilityKind.KnownApplicable : ArgumentApplicabilityKind.NoMatch,
                        SupportedArgumentRules.Match(parameter, type, () => { }));
                }
            }
        }
        [Fact]
        public void IrrelevantConditionsDoNotGrowAssociationWork()
        {
            var baseline = new Fixture().Run();
            Assert.Equal(12, baseline.Associations);
            foreach (int n in new[] { 8, 32 })
            {
                var result = new Fixture(n).Run();
                Assert.Equal(baseline.Work, result.Work); Assert.Equal(baseline.Associations, result.Associations);
            }
        }
        [Fact]
        public void ExactBudgetBoundaryAndMidAssociationExhaustionAreAtomic()
        {
            var f = new Fixture(); var baseline = f.Run();
            Assert.Equal(ArgumentRelationExecution.Accepted, f.Run(baseline.Work).Execution);
            var exhausted = f.Run(baseline.Work - 1);
            Assert.Equal(ArgumentRelationExecution.BudgetExceeded, exhausted.Execution);
            Assert.Equal(ArgumentRelationCoverage.Unproven, exhausted.Coverage); Assert.Empty(exhausted.Facts);
            Assert.Equal(baseline.Work - 1, exhausted.Work);
            var during = Enumerable.Range(0, baseline.Work).Select(n => f.Run(n)).First(r => r.Associations > 0 && r.Associations < baseline.Associations);
            Assert.Equal(ArgumentRelationExecution.BudgetExceeded, during.Execution); Assert.Empty(during.Facts);
        }
        [Fact]
        public void RejectsForeignArenaEvenForInactiveAlternative()
        {
            var f = new Fixture(); var foreign = new PresenceConditions();
            f.Arguments[0] = new[] { new ConditionalArgumentType(foreign.False, f.FloatVector) };
            Assert.Throws<ArgumentException>(() => f.Run());
        }
        [Fact]
        public void CancellationPropagatesBeforeAndDuringAssociationWithoutResult()
        {
            var f = new Fixture(); using var source = new CancellationTokenSource(); source.Cancel();
            Assert.Throws<OperationCanceledException>(() => ConditionalArgumentApplicability.Evaluate(f.Conditions, f.Conditions.True, f.Overloads, f.Arguments, cancellation: source.Token));
            using var active = new CancellationTokenSource();
            var cancelling = new CancelDuringSecondEnumeration(f.Arguments[0], active);
            f.Arguments[0] = cancelling;
            Assert.Throws<OperationCanceledException>(() => ConditionalArgumentApplicability.Evaluate(f.Conditions, f.Conditions.True, f.Overloads, f.Arguments, cancellation: active.Token));
            Assert.True(cancelling.AssociationAlternativeVisited);
        }
        private sealed class CancelDuringSecondEnumeration : IReadOnlyList<ConditionalArgumentType>
        {
            private readonly IReadOnlyList<ConditionalArgumentType> source;
            private readonly CancellationTokenSource cancellation;
            private int enumerations;
            internal bool AssociationAlternativeVisited { get; private set; }
            internal CancelDuringSecondEnumeration(IReadOnlyList<ConditionalArgumentType> source, CancellationTokenSource cancellation)
            { this.source = source; this.cancellation = cancellation; }
            public int Count => source.Count;
            public ConditionalArgumentType this[int index] => source[index];
            public IEnumerator<ConditionalArgumentType> GetEnumerator()
            {
                int pass = ++enumerations;
                for (int i = 0; i < source.Count; i++)
                {
                    yield return source[i];
                    if (pass == 2) { AssociationAlternativeVisited = true; cancellation.Cancel(); }
                }
            }
            IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        }
    }
}
