using System;
using System.Linq;
using ShaderLab.Preprocessing;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class PresenceConditionTests
    {
        [Fact]
        public void QueryWorkChargesEncodingSolvingAndRepeatedChecksWithoutChangingResults()
        {
            var arena = new PresenceConditions();
            var condition = arena.And(arena.Atom("A"), arena.Or(arena.Atom("B"), arena.Atom("C")));
            int work = 0;
            Assert.Equal(arena.IsSatisfiable(condition), arena.IsSatisfiable(condition, queryWork: () => work++));
            int oneCheck = work;
            Assert.True(oneCheck > 50);
            Assert.True(arena.IsSatisfiable(condition, queryWork: () => work++));
            Assert.Equal(oneCheck * 2, work);
            int limited = 0;
            void Tick() { if (++limited > oneCheck + 5) { throw new InvalidOperationException("shared budget"); } }
            Assert.True(arena.IsSatisfiable(condition, queryWork: Tick));
            Assert.Throws<InvalidOperationException>(() => arena.IsSatisfiable(condition, queryWork: Tick));
        }
        [Fact]
        public void QueryWorkExceptionsEscapeDuringEncodingAndSolving()
        {
            var arena = new PresenceConditions();
            var condition = arena.And(arena.Atom("A"), arena.Atom("B"));
            int total = 0;
            Assert.True(arena.IsSatisfiable(condition, queryWork: () => total++));
            foreach (int stop in new[] { 1, total - 1 })
            {
                int work = 0;
                Assert.Throws<OperationCanceledException>(() => arena.IsSatisfiable(condition, queryWork: () =>
                { if (++work == stop) { throw new OperationCanceledException(); } }));
            }
        }
        [Fact]
        public void ConditionsShareNodesAndSimplifyWithoutEnumeratingVariants()
        {
            var arena = new PresenceConditions(); var condition = arena.True;
            for (int i = 0; i < 1000; i++) { condition = arena.And(condition, arena.Atom("FEATURE" + i)); }
            Assert.True(arena.Count < 2100);
            Assert.True(arena.Evaluate(condition, name => true));
            Assert.Null(arena.Evaluate(condition, name => null));
            var atom = arena.Atom("FEATURE0");
            Assert.Same(arena.False, arena.And(atom, arena.Not(atom)));
            Assert.Same(arena.True, arena.Or(atom, arena.Not(atom)));
            Assert.Same(arena.And(atom, condition), arena.And(condition, atom));
        }
        [Fact]
        public void GuardedFragmentsKeepHistoricalMacrosAndDoNotFoldUnexpandedOperators()
        {
            string text = "#define T float\nT first;\n#undef T\n#define T int\nT second;\n#define A 1 || 1\n#if A && 0\nfloat present;\n#endif";
            var result = GuardedPreprocessor.Process(ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(new ShaderLab.Text.TextSnapshot(text, 1)), "main");
            Assert.Empty(result.Limitations);
            Assert.Contains(result.Output.Fragments.SelectMany(f => f.Tokens), t => t.Text == "present");
            var first = result.Output.Fragments.First(f => f.Tokens.Any(t => t.Text == "first"));
            var second = result.Output.Fragments.First(f => f.Tokens.Any(t => t.Text == "second"));
            Assert.Equal("float", Assert.Single(result.Macros.AtVersion("T", first.MacroVersion)).Definition!.Replacement.Single().Text);
            Assert.Equal("int", Assert.Single(result.Macros.AtVersion("T", second.MacroVersion)).Definition!.Replacement.Single().Text);
        }
        [Fact]
        public void GuardedTraversalGrowsWithDeclarationsNotCompleteVariants()
        {
            string text = string.Concat(System.Linq.Enumerable.Range(0, 100).Select(i => "#if FEATURE" + i + "\n#define MACRO" + i + " 1\nfloat value" + i + ";\n#else\n#undef MACRO" + i + "\n#endif\n"));
            var result = GuardedPreprocessor.Process(ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(new ShaderLab.Text.TextSnapshot(text, 1)), "main");
            Assert.Empty(result.Limitations); Assert.Equal(100, result.Output.Fragments.Count);
            Assert.True(result.Conditions.Count < 1000);
            Assert.Equal(2, result.Macros.Get("MACRO50").Count);
        }
        [Fact]
        public void LocalExpansionRejectsRawFailureBeforeTryingSiblingAlternatives()
        {
            string text = "#define BAD(a,b) a ## b\n#if FEATURE\n#define VALUE " + string.Join(" + ", Enumerable.Range(0, 70).Select(i => "NAME" + i)) + "\n#else\n#define VALUE BAD(+,*)\n#endif\nfloat result = VALUE;";
            var input = GuardedPreprocessor.Process(ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(new ShaderLab.Text.TextSnapshot(text, 1)), "main");
            Assert.Empty(input.Limitations);
            // Historical lookup visits the newest (BAD) definition first.
            var fragment = Assert.Single(input.Output.Fragments);
            var result = GuardedExpansion.Expand(fragment, input.Macros, input.Conditions);
            Assert.Equal(GuardedAnalysisStatus.Unsupported, result.Status); Assert.Empty(result.Alternatives);
            Assert.DoesNotContain(result.Limitations, message => message.Contains("budget exceeded", StringComparison.OrdinalIgnoreCase));
        }
        [Fact]
        public void TypedFailuresSurvivePreprocessingStructureAndCollection()
        {
            string names = string.Join(" + ", Enumerable.Range(0, 6000).Select(i => "NAME" + i));
            foreach (string text in new[] { "#if " + names + "\nfloat value;\n#endif", "#include " + names, "float " + string.Join(",", Enumerable.Range(0, 4000).Select(i => "value" + i)) + ";" })
            {
                var source = new ShaderLab.Text.TextSnapshot(text, 1);
                var input = GuardedPreprocessor.Process(ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(source), "file:///main.hlsl", include: (uri, tokens) => throw new System.IO.IOException("not reached"));
                var structure = GuardedStructure.Build(input);
                Assert.Equal(GuardedAnalysisStatus.BudgetExceeded, structure.Status);
                var snapshot = new ShaderLab.Workspaces.DependencySnapshot(new ShaderLab.Workspaces.WorkspaceFileProvider(new ShaderLab.Workspaces.DocumentStore()));
                var declarations = ShaderLab.LanguageServer.Analysis.GuardedDeclarations.BuildStructural(input, snapshot, "file:///main.hlsl", source);
                Assert.Equal(GuardedAnalysisStatus.BudgetExceeded, declarations.Status);
            }
            foreach (string text in new[] { "#if 1\nfloat value;", "void f(){", "cbuffer B {float value;" })
            {
                var source = new ShaderLab.Text.TextSnapshot(text, 1);
                var input = GuardedPreprocessor.Process(ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(source), "main");
                Assert.Equal(GuardedAnalysisStatus.Incomplete, GuardedStructure.Build(input).Status);
            }
            string deep = string.Concat(Enumerable.Repeat("#if 1\n", 33)) + string.Concat(Enumerable.Repeat("#endif\n", 33));
            var childBudget = GuardedPreprocessor.Process(ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(new ShaderLab.Text.TextSnapshot("#include \"child\"\n#pragma unknown", 1)), "main", include: (uri, tokens) =>
                new GuardedIncludeSource(ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(new ShaderLab.Text.TextSnapshot(deep, 1)), "child"));
            Assert.Equal(GuardedAnalysisStatus.BudgetExceeded, childBudget.Status);
            Assert.DoesNotContain(childBudget.Limitations, message => message.Contains("#pragma", StringComparison.Ordinal));
            int includes = 0;
            var rejectedHost = GuardedPreprocessor.Process(ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(new ShaderLab.Text.TextSnapshot("@\n#include \"child.hlsl\"", 1)), "main", include: (uri, tokens) =>
            {
                includes++;
                return new GuardedIncludeSource(ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(new ShaderLab.Text.TextSnapshot("#if 1\nfloat value;", 1)), "child");
            });
            Assert.Equal(GuardedAnalysisStatus.Unsupported, rejectedHost.Status); Assert.Equal(0, includes);
            var unsupported = GuardedPreprocessor.Process(ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(new ShaderLab.Text.TextSnapshot("#if 1\n#pragma unknown\n#endif", 1)), "main");
            Assert.Equal(GuardedAnalysisStatus.Unsupported, unsupported.Status);
            var failure = GuardedPreprocessor.Process(ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(new ShaderLab.Text.TextSnapshot("#include \"missing\"", 1)), "main", include: (uri, tokens) => throw new System.IO.IOException("missing"));
            Assert.Equal(GuardedAnalysisStatus.DependencyFailure, failure.Status);
        }
        [Fact]
        public void EntrySegmentsShareMacrosWithoutApplyingFileOnceToLaterHostSegments()
        {
            string text = "#pragma once\n#define T float\nT value;";
            var document = new ShaderLab.Text.TextSnapshot(text, 1); int split = text.IndexOf("T value", StringComparison.Ordinal);
            var segments = new[] { new ShaderLab.Syntax.Hlsl.HlslSource(document, new ShaderLab.Text.TextSpan(0, split)), new ShaderLab.Syntax.Hlsl.HlslSource(document, new ShaderLab.Text.TextSpan(split, text.Length - split)) };
            var result = GuardedPreprocessor.ProcessSegments(segments, "main");
            Assert.Empty(result.Limitations);
            var fragment = Assert.Single(result.Output.Fragments);
            Assert.Equal(split, fragment.Tokens[0].Span.Start);
            var expanded = GuardedExpansion.Expand(fragment, result.Macros, result.Conditions);
            Assert.Empty(expanded.Limitations); Assert.Equal("float", Assert.Single(expanded.Alternatives).Tokens[0].Text);
        }
        [Fact]
        public void BoundedSolverMatchesExhaustiveSmallBooleanDags()
        {
            var random = new Random(321);
            for (int sample = 0; sample < 100; sample++)
            {
                var arena = new PresenceConditions(); var nodes = Enumerable.Range(0, 4).Select(i => arena.Atom("A" + i)).ToList();
                for (int i = 0; i < 30; i++)
                {
                    var left = nodes[random.Next(nodes.Count)]; var right = nodes[random.Next(nodes.Count)];
                    nodes.Add(i % 3 == 0 ? arena.Not(left) : i % 3 == 1 ? arena.And(left, right) : arena.Or(left, right));
                }
                var condition = nodes.Last(); bool expected = false;
                for (int bits = 0; bits < 16; bits++)
                {
                    int assignment = bits;
                    if (arena.Evaluate(condition, name => (assignment & (1 << int.Parse(name.Substring(1)))) != 0) == true) { expected = true; }
                }
                Assert.Equal(expected, arena.IsSatisfiable(condition));
            }
        }
        [Fact]
        public void DefinedBooleanRelationsRetainGuardedCoverage()
        {
            string text = "#if defined(A) || defined(B)\nfloat either;\n#if !defined(A) && !defined(B)\nfloat wrong;\n#endif\n#endif";
            var result = GuardedPreprocessor.Process(ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(new ShaderLab.Text.TextSnapshot(text, 1)), "main");
            Assert.Empty(result.Limitations);
            var wrong = result.Output.Fragments.Single(f => f.Tokens.Any(t => t.Text == "wrong"));
            Assert.False(result.Conditions.IsSatisfiable(wrong.Condition));
        }
        [Fact]
        public void ExtendedSolverKeepsUnknownDistinctFromFalse()
        {
            var arena = new PresenceConditions(); var all = arena.True;
            for (int i = 0; i < 12; i++) { all = arena.And(all, arena.Atom("A" + i)); }
            Assert.True(arena.IsSatisfiable(all, maximumAtoms: 32));
            Assert.False(arena.IsSatisfiable(arena.And(all, arena.Not(arena.Atom("A0"))), maximumAtoms: 32));
            Assert.Throws<ArgumentOutOfRangeException>(() => arena.IsSatisfiable(arena.True, maximumAtoms: 0));
            Assert.Throws<ArgumentOutOfRangeException>(() => arena.IsSatisfiable(all, maximumAtoms: 65));
            Assert.Throws<OperationCanceledException>(() => arena.IsSatisfiable(all, new System.Threading.CancellationToken(true), 32));
        }
        [Fact]
        public void StructuralContinuationComparisonsConsumeWorkBudgetWithoutTimingAssumptions()
        {
            foreach (int fragments in new[] { 100, 600 })
            {
                string text = "#define EMPTY\nfloat before;\nfloat value = " + string.Concat(Enumerable.Repeat("1 + ", 1000))
                    + "\n#if defined(FEATURE)\n1\n#else\n2\n#endif\n"
                    + string.Concat(Enumerable.Repeat("#if defined(FEATURE)\nEMPTY\n#endif\n", fragments)) + ";";
                var input = GuardedPreprocessor.Process(ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(new ShaderLab.Text.TextSnapshot(text, 1)), "main");
                Assert.Equal(GuardedAnalysisStatus.Accepted, input.Status); Assert.Empty(input.Limitations);
                var result = GuardedStructure.Build(input);
                if (fragments == 100)
                { Assert.Equal(GuardedAnalysisStatus.Accepted, result.Status); Assert.Empty(result.Limitations); Assert.Equal(3, result.Declarations.Count); }
                else
                {
                    Assert.Equal(GuardedAnalysisStatus.BudgetExceeded, result.Status); Assert.Empty(result.Declarations);
                    Assert.Contains(result.Limitations, l => l.StartsWith("Guarded structural total work budget exceeded", StringComparison.Ordinal));
                }
            }
        }
        [Fact]
        public void DeterministicStructuralContinuationAvoidsCopiesAcrossEmptyFragments()
        {
            foreach (int fragments in new[] { 100, 600 })
            {
                string text = "#define EMPTY\nfloat before;\nfloat value = " + string.Concat(Enumerable.Repeat("1 + ", 1000)) + "1\n"
                    + string.Concat(Enumerable.Repeat("#if 1\nEMPTY\n#endif\n", fragments)) + ";";
                var input = GuardedPreprocessor.Process(ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(new ShaderLab.Text.TextSnapshot(text, 1)), "main");
                Assert.Equal(GuardedAnalysisStatus.Accepted, input.Status); Assert.Empty(input.Limitations);
                var result = GuardedStructure.Build(input);
                Assert.Equal(GuardedAnalysisStatus.Accepted, result.Status); Assert.Equal(2, result.Declarations.Count);
                Assert.Equal(0, result.StateCopies);
            }
        }
        [Fact]
        public void ManyIndependentConditionalFieldsDoNotMultiplyStructureHistories()
        {
            string text = "cbuffer Values {\n" + string.Concat(Enumerable.Range(0, 40).Select(i => "#if FEATURE" + i + "\nfloat value" + i + ";\n#endif\n")) + "}\nfloat after;";
            var input = GuardedPreprocessor.Process(ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(new ShaderLab.Text.TextSnapshot(text, 1)), "main");
            var result = GuardedStructure.Build(input);
            Assert.Empty(result.Limitations); Assert.Single(result.Scopes);
            Assert.Equal(41, result.Declarations.Count);
        }
        [Fact]
        public void StructuralClosuresRequireStructSemicolonsButAllowBareBufferClose()
        {
            foreach (string text in new[] { "struct S {float x;} instance;", "struct {float x;} instance;", "struct S {float x;}", "struct S {float x;} float next;" })
            {
                var input = GuardedPreprocessor.Process(ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(new ShaderLab.Text.TextSnapshot(text, 1)), "main");
                var result = GuardedStructure.Build(input);
                Assert.NotEmpty(result.Limitations); Assert.Empty(result.Declarations);
            }
            foreach (string text in new[] { "cbuffer B {float x;}", "cbuffer B {float x;};", "struct S {float x;};" })
            {
                var input = GuardedPreprocessor.Process(ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(new ShaderLab.Text.TextSnapshot(text, 1)), "main");
                var result = GuardedStructure.Build(input);
                Assert.Empty(result.Limitations); Assert.Single(result.Declarations);
                Assert.Equal("main:entry:0", result.Declarations[0].IncludeInstance);
            }
        }
        [Fact]
        public void StructuralStreamHandlesConditionalAggregateWrappersWithoutBodyProducts()
        {
            string text = "#if FEATURE\n#define BEGIN(name) cbuffer name {\n#define END };\n#else\n#define BEGIN(name)\n#define END\n#endif\nBEGIN(Values)\nfloat common;\n#if EXTRA\nfloat optional;\n#endif\nEND\nfloat after;";
            var input = GuardedPreprocessor.Process(ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(new ShaderLab.Text.TextSnapshot(text, 1)), "main");
            var structure = GuardedStructure.Build(input);
            Assert.Empty(structure.Limitations); Assert.Single(structure.Scopes);
            Assert.Contains(structure.Declarations, d => d.Scope == 0 && d.Tokens.Any(t => t.Text == "common"));
            Assert.Contains(structure.Declarations, d => d.Scope == -1 && d.Tokens.Any(t => t.Text == "common"));
            Assert.Contains(structure.Declarations, d => d.Scope == -1 && d.Tokens.Any(t => t.Text == "after"));
            Assert.True(structure.Declarations.Count < 12);
        }
        [Fact]
        public void ExplicitUndefIsZeroButUncoveredRegionStaysUnknown()
        {
            string text = "#undef X\n#if X\nfloat wrong;\n#else\nfloat right;\n#endif\n#if FEATURE\n#undef Y\n#endif\n#if Y\nfloat maybe;\n#endif";
            var result = GuardedPreprocessor.Process(ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(new ShaderLab.Text.TextSnapshot(text, 1)), "main");
            Assert.Empty(result.Limitations);
            Assert.DoesNotContain(result.Output.Fragments.SelectMany(f => f.Tokens), t => t.Text == "wrong");
            Assert.Contains(result.Output.Fragments.SelectMany(f => f.Tokens), t => t.Text == "right");
            Assert.Contains(result.Output.Fragments.SelectMany(f => f.Tokens), t => t.Text == "maybe");
        }
        [Fact]
        public void PresenceSatisfiabilityFiltersCorrelatedBindingChoices()
        {
            var arena = new PresenceConditions(); var a = arena.Atom("A"); var b = arena.Atom("B");
            Assert.False(arena.IsSatisfiable(arena.And(arena.And(a, b), arena.Not(a))));
            Assert.True(arena.IsSatisfiable(arena.And(a, arena.Not(b))));
            var many = a;
            for (int i = 0; i < 9; i++) { many = arena.And(many, arena.Atom("OTHER" + i)); }
            Assert.Null(arena.IsSatisfiable(many));
        }
        [Fact]
        public void GuardedClosedPolicyHonorsDefinedAndOrdinaryExpressions()
        {
            string text = "#ifdef MISSING\nfloat wrong;\n#endif\n#ifndef MISSING\nfloat right;\n#endif\n#if UNKNOWN\nfloat wrongAgain;\n#endif";
            var result = GuardedPreprocessor.Process(ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(new ShaderLab.Text.TextSnapshot(text, 1)), "main", undefinedMacrosAreZero: true);
            Assert.Empty(result.Limitations);
            Assert.Equal(new[] { "float", "right", ";" }, Assert.Single(result.Output.Fragments).Tokens.Select(t => t.Text));
        }
        [Fact]
        public void ConditionsReadHistoricalConditionalMacroValues()
        {
            string text = "#define A 1 || 1\n#if A && 0\nfloat present;\n#endif\n#undef A\n#define A 0\n#if A\nfloat wrong;\n#endif";
            var result = GuardedPreprocessor.Process(ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(new ShaderLab.Text.TextSnapshot(text, 1)), "main");
            Assert.Empty(result.Limitations);
            Assert.Contains(result.Output.Fragments.SelectMany(f => f.Tokens), t => t.Text == "present");
            Assert.DoesNotContain(result.Output.Fragments.SelectMany(f => f.Tokens), t => t.Text == "wrong");
        }
        [Fact]
        public void ConditionalOnceDoesNotSuppressOtherEntryCoverage()
        {
            string text = "#if FEATURE\n#include \"once.hlsl\"\n#endif\n#include \"once.hlsl\"";
            var result = GuardedPreprocessor.Process(ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(new ShaderLab.Text.TextSnapshot(text, 1)), "file:///main.hlsl", include: (uri, tokens) =>
                new GuardedIncludeSource(ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(new ShaderLab.Text.TextSnapshot("#pragma once\n#include \"once.hlsl\"\nfloat shared;", 1)), "file:///once.hlsl"));
            Assert.Empty(result.Limitations);
            var fragments = result.Output.Fragments.Where(f => f.Tokens.Any(t => t.Text == "shared")).ToList();
            Assert.Equal(2, fragments.Count);
            Assert.True(result.Conditions.Evaluate(fragments[0].Condition, name => true));
            Assert.False(result.Conditions.Evaluate(fragments[1].Condition, name => true));
            Assert.False(result.Conditions.Evaluate(fragments[0].Condition, name => false));
            Assert.True(result.Conditions.Evaluate(fragments[1].Condition, name => false));
        }
        [Fact]
        public void GuardedCanonicalSelfIncludeTerminatesInSharedMacroContext()
        {
            string text = "#include \"guard.hlsl\"\n#include \"guard.hlsl\"";
            var result = GuardedPreprocessor.Process(ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(new ShaderLab.Text.TextSnapshot(text, 1)), "file:///main.hlsl", include: (uri, tokens) =>
                new GuardedIncludeSource(ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(new ShaderLab.Text.TextSnapshot("#ifndef LOCAL_GUARD\n#define LOCAL_GUARD\n#include \"guard.hlsl\"\nfloat guarded;\n#endif", 1)), "file:///guard.hlsl"));
            Assert.Empty(result.Limitations);
            Assert.Single(result.Output.Fragments, f => f.Tokens.Any(t => t.Text == "guarded"));
        }
        [Fact]
        public void GuardedIncludesShareHistoryAndOnceWithoutGlobalVariantEnumeration()
        {
            string text = "#define HEADER \"header.hlsl\"\n#include HEADER\n#include HEADER\nT value;";
            var result = GuardedPreprocessor.Process(ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(new ShaderLab.Text.TextSnapshot(text, 1)), "file:///main.hlsl", include: (uri, tokens) =>
            {
                Assert.Equal("\"header.hlsl\"", Assert.Single(tokens).Text);
                return new GuardedIncludeSource(ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(new ShaderLab.Text.TextSnapshot("#pragma once\n#define T float\nfloat headerValue;", 1)), "file:///header.hlsl");
            });
            Assert.Empty(result.Limitations);
            Assert.Single(result.Output.Fragments, f => f.Tokens.Any(t => t.Text == "headerValue"));
            var value = result.Output.Fragments.Single(f => f.Tokens.Any(t => t.Text == "value"));
            var expanded = GuardedExpansion.Expand(value, result.Macros, result.Conditions);
            Assert.Empty(expanded.Limitations); Assert.Equal("float", Assert.Single(expanded.Alternatives).Tokens[0].Text);
        }
        [Fact]
        public void ExpansionFailureStopsLaterDeclarationPromotion()
        {
            string text = "#define OPEN {\nvoid f() OPEN float " + string.Join(",", Enumerable.Range(0, 70).Select(i => "name" + i)) + "; float local;";
            var source = new ShaderLab.Text.TextSnapshot(text, 1);
            var preprocessed = GuardedPreprocessor.Process(ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(source), "file:///main.hlsl");
            var snapshot = new ShaderLab.Workspaces.DependencySnapshot(new ShaderLab.Workspaces.WorkspaceFileProvider(new ShaderLab.Workspaces.DocumentStore()));
            var result = ShaderLab.LanguageServer.Analysis.GuardedDeclarations.Build(preprocessed, snapshot, "file:///main.hlsl", source);
            Assert.NotEmpty(result.Limitations); Assert.Empty(result.Declarations);
        }
        [Fact]
        public void CompleteFunctionPrototypeDoesNotBlockFollowingDeclaration()
        {
            string text = "float helper(float x); float common;";
            var source = new ShaderLab.Text.TextSnapshot(text, 1);
            var preprocessed = GuardedPreprocessor.Process(ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(source), "file:///main.hlsl");
            var snapshot = new ShaderLab.Workspaces.DependencySnapshot(new ShaderLab.Workspaces.WorkspaceFileProvider(new ShaderLab.Workspaces.DocumentStore()));
            var result = ShaderLab.LanguageServer.Analysis.GuardedDeclarations.Build(preprocessed, snapshot, "file:///main.hlsl", source);
            Assert.Empty(result.Limitations);
            Assert.Contains(result.Declarations, d => d.Symbol.Name == "helper");
            Assert.Contains(result.Declarations, d => d.Symbol.Name == "common");
        }
        [Fact]
        public void MacroGeneratedScopeBoundariesDoNotPublishRecoveredGlobals()
        {
            string text = "#define OPEN {\n#define CLOSE }\nvoid f() OPEN\nfloat local;\nCLOSE\nfloat after;";
            var source = new ShaderLab.Text.TextSnapshot(text, 1);
            var preprocessed = GuardedPreprocessor.Process(ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(source), "file:///main.hlsl");
            var snapshot = new ShaderLab.Workspaces.DependencySnapshot(new ShaderLab.Workspaces.WorkspaceFileProvider(new ShaderLab.Workspaces.DocumentStore()));
            var result = ShaderLab.LanguageServer.Analysis.GuardedDeclarations.Build(preprocessed, snapshot, "file:///main.hlsl", source);
            Assert.NotEmpty(result.Limitations); Assert.Empty(result.Declarations);
        }
        [Fact]
        public void LocalDeclarationsRetainEqualNameConditionalAlternatives()
        {
            string text = "#if FEATURE\n#define T float\n#else\n#define T int\n#endif\nT value; float common;";
            var source = new ShaderLab.Text.TextSnapshot(text, 1);
            var preprocessed = GuardedPreprocessor.Process(ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(source), "file:///main.hlsl");
            var snapshot = new ShaderLab.Workspaces.DependencySnapshot(new ShaderLab.Workspaces.WorkspaceFileProvider(new ShaderLab.Workspaces.DocumentStore()));
            var result = ShaderLab.LanguageServer.Analysis.GuardedDeclarations.Build(preprocessed, snapshot, "file:///main.hlsl", source);
            Assert.Empty(result.Limitations);
            Assert.Equal(2, result.Declarations.Count(d => d.Symbol.Name == "value"));
            Assert.Single(result.Declarations, d => d.Symbol.Name == "common");
            Assert.Equal(new[] { "float", "int" }, result.Declarations.Where(d => d.Symbol.Name == "value").Select(d => d.Symbol.Type.Name).OrderBy(t => t));
            Assert.All(result.Declarations, d => Assert.NotNull(d.Composition.Original(d.Symbol.Declaration)));
        }
        [Fact]
        public void DeclarationRegionsExpandOnlyRelevantLocalDifferences()
        {
            string text = "#if FEATURE\n#define T float\n#else\n#define T int\n#endif\nT first; float common;";
            var result = GuardedPreprocessor.Process(ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(new ShaderLab.Text.TextSnapshot(text, 1)), "main");
            var regions = GuardedDeclarationRegions.Build(result.Output);
            Assert.Empty(regions.Limitations); Assert.Equal(2, regions.Regions.Count);
            var first = GuardedExpansion.Expand(regions.Regions[0], result.Macros, result.Conditions);
            var common = GuardedExpansion.Expand(regions.Regions[1], result.Macros, result.Conditions);
            Assert.Empty(first.Limitations); Assert.Empty(common.Limitations);
            Assert.Equal(2, first.Alternatives.Count); Assert.Single(common.Alternatives);
            Assert.Equal(new[] { "float", "int" }, first.Alternatives.Select(a => a.Tokens[0].Text).OrderBy(t => t));
        }
        [Fact]
        public void ForeignExpansionInputsAndUnboundNameBudgetsAreChecked()
        {
            var arena = new PresenceConditions(); var output = new ConditionalOutput(arena);
            var names = Enumerable.Range(0, 4000).Select(i => new MacroToken("value" + i, "main", new ShaderLab.Text.TextSpan(i, 1)));
            output.Append(arena.True, names, "entry");
            var fragment = output.Fragments[0];
            var expanded = GuardedExpansion.Expand(fragment, new ConditionalMacroBindings(arena), arena);
            Assert.NotEmpty(expanded.Limitations); Assert.Empty(expanded.Alternatives);
            var other = new PresenceConditions();
            Assert.Throws<ArgumentException>(() => GuardedExpansion.Expand(fragment, new ConditionalMacroBindings(other), other));
            Assert.Throws<ArgumentException>(() => GuardedExpansion.Expand(fragment, new ConditionalMacroBindings(other), arena));
        }
        [Fact]
        public void LocalExpansionUsesHistoricalBindingsAndIgnoresUnrelatedVariants()
        {
            string text = string.Concat(Enumerable.Range(0, 50).Select(i => "#if F" + i + "\n#define UNUSED" + i + " 1\n#endif\n"))
                + "#define T float\nT first;\n#undef T\n#define T int\nT second;";
            var result = GuardedPreprocessor.Process(ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(new ShaderLab.Text.TextSnapshot(text, 1)), "main");
            Assert.Empty(result.Limitations);
            var first = GuardedExpansion.Expand(result.Output.Fragments.First(f => f.Tokens.Any(t => t.Text == "first")), result.Macros, result.Conditions);
            var second = GuardedExpansion.Expand(result.Output.Fragments.First(f => f.Tokens.Any(t => t.Text == "second")), result.Macros, result.Conditions);
            Assert.Empty(first.Limitations); Assert.Empty(second.Limitations);
            Assert.Equal("float", Assert.Single(first.Alternatives).Tokens[0].Text);
            Assert.Equal("int", Assert.Single(second.Alternatives).Tokens[0].Text);
        }
        [Fact]
        public void CanceledInitialMacroWriteDoesNotCommit()
        {
            var arena = new PresenceConditions(); var macros = new ConditionalMacroBindings(arena);
            var cancellation = new System.Threading.CancellationToken(true);
            Assert.Throws<OperationCanceledException>(() => macros.Undefine("VALUE", arena.True, cancellation));
            Assert.Empty(macros.Get("VALUE"));
        }
        [Fact]
        public void ConditionalWritesDoNotCopyOtherMacroCombinations()
        {
            var arena = new PresenceConditions(); var macros = new ConditionalMacroBindings(arena);
            for (int i = 0; i < 100; i++)
            {
                var active = arena.Atom("FEATURE" + i);
                macros.Undefine("MACRO" + i, active);
                Assert.Single(macros.Get("MACRO" + i));
                Assert.False(arena.Evaluate(macros.UnknownRegion("MACRO" + i), name => true));
                Assert.True(arena.Evaluate(macros.UnknownRegion("MACRO" + i), name => false));
            }
            Assert.True(arena.Count < 500);
            macros.Undefine("MACRO0", arena.True);
            Assert.Single(macros.Get("MACRO0"));
            Assert.Same(arena.False, macros.UnknownRegion("MACRO0"));
        }
        [Fact]
        public void ForeignNodesAndBudgetExhaustionAreExplicit()
        {
            var first = new PresenceConditions(3); var second = new PresenceConditions();
            Assert.Throws<ArgumentException>(() => first.Not(second.True));
            first.Atom("A"); Assert.Equal(GuardedAnalysisStatus.BudgetExceeded, Assert.Throws<GuardedAnalysisException>(() => first.Atom("B")).Status);
        }
    }
}
