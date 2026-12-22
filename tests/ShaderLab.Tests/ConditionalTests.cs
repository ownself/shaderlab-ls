using System.Linq;
using ShaderLab.Preprocessing;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Text;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class ConditionalTests
    {
        [Fact]
        public void CanonicalGuardRecognitionRejectsAlternatesAndOutsideCode()
        {
            Assert.Equal("GUARD", ConditionalProcessor.WholeFileGuard(HlslSource.FromDocument(new TextSnapshot("#ifndef GUARD\n#define GUARD\nfloat x;\n#endif", 1))));
            foreach (string text in new[] {
                "#ifndef GUARD\n#define GUARD\n#else\nfloat alternate;\n#endif",
                "#ifndef GUARD\n#define GUARD\n#endif\nfloat outside;",
                "float before;\n#ifndef GUARD\n#define GUARD\n#endif",
                "#ifndef GUARD\n#define OTHER\n#endif" })
            { Assert.Null(ConditionalProcessor.WholeFileGuard(HlslSource.FromDocument(new TextSnapshot(text, 1)))); }
        }
        [Fact]
        public void SplicedDirectiveNamesAndOperandsUseLogicalText()
        {
            string text = "#i\\\nf 1\nright\n#el\\\nse\nwrong\n#end\\\nif\n#if 1 && \\\r\n1\ncontinued\n#endif";
            var result = ConditionalProcessor.Process(HlslSource.FromDocument(new TextSnapshot(text, 1)), "main");
            Assert.Empty(result.Limitations);
            Assert.Equal(new[] { "right", "continued" }, Assert.Single(result.Candidates).Tokens.Select(t => t.Text));
            Assert.Equal(text.IndexOf("right", System.StringComparison.Ordinal), result.Candidates[0].Tokens[0].Span.Start);
        }
        [Fact]
        public void EmptyAndPastedMacroDependenciesInvalidateFacts()
        {
            string text = @"#define EMPTY
#define JOIN(a,b) a ## b
#if EMPTY FEATURE
#define EMPTY !
#if EMPTY FEATURE
changed
#endif
#endif
#if JOIN(FEAT,URE)
#undef FEATURE
#define FEATURE 0
#if JOIN(FEAT,URE)
wrong
#else
right
#endif
#endif";
            var result = ConditionalProcessor.Process(HlslSource.FromDocument(new TextSnapshot(text, 1)), "main");
            Assert.Empty(result.Limitations);
            Assert.DoesNotContain(result.Candidates.SelectMany(c => c.Tokens), t => t.Text == "wrong");
            Assert.Contains(result.Candidates, c => c.Tokens.Any(t => t.Text == "changed"));
            Assert.Contains(result.Candidates, c => c.Tokens.Any(t => t.Text == "right"));
        }
        [Fact]
        public void UnrelatedDefinitionsPreserveBooleanFactsButAliasesInvalidate()
        {
            string text = @"#define ALIAS FEATURE
#if ALIAS
#define UNRELATED 1
#if !FEATURE
wrong
#endif
#undef FEATURE
#define FEATURE 0
#if ALIAS
wrong
#else
right
#endif
#endif";
            var result = ConditionalProcessor.Process(HlslSource.FromDocument(new TextSnapshot(text, 1)), "main");
            Assert.Empty(result.Limitations);
            Assert.DoesNotContain(result.Candidates.SelectMany(c => c.Tokens), t => t.Text == "wrong");
            Assert.Contains(result.Candidates, c => c.Tokens.Any(t => t.Text == "right"));
        }
        [Fact]
        public void IndependentlyProcessedCommonSuffixCanCoalesceWithExactOrigins()
        {
            string text = @"#if FEATURE
#define TEMP 1
#else
#define TEMP 2
#endif
#undef TEMP
#define COMMON 1
float value;
#if ANOTHER
#else
#endif";
            var result = ConditionalProcessor.Process(HlslSource.FromDocument(new TextSnapshot(text, 1)), "main");
            Assert.Empty(result.Limitations); Assert.Single(result.Candidates);
        }
        [Fact]
        public void DefinedPlaceholderCannotCollideWithUserMacro()
        {
            foreach (string value in new[] { "0", "1" })
            {
                string text = "#define __unknown_condition " + value + "\n#if defined(UNCONFIGURED)\na\n#else\nb\n#endif";
                var result = ConditionalProcessor.Process(HlslSource.FromDocument(new TextSnapshot(text, 1)), "main");
                Assert.Empty(result.Limitations); Assert.Equal(2, result.Candidates.Count);
                Assert.Null(ConditionalExpression.Evaluate("defined(UNCONFIGURED)", new MacroEnvironment()));
            }
        }
        [Theory]
        [InlineData("!(A || B)", "A || B")]
        [InlineData("!!A", "!A")]
        [InlineData("defined(A) && !defined(B)", "!defined(A) || defined(B)")]
        public void BooleanConstraintsProveContradictions(string outer, string inner)
        {
            string text = "#if " + outer + "\nselected\n#if " + inner + "\nwrong\n#endif\n#endif";
            var result = ConditionalProcessor.Process(HlslSource.FromDocument(new TextSnapshot(text, 1)), "main");
            Assert.Empty(result.Limitations);
            Assert.DoesNotContain(result.Candidates.SelectMany(c => c.Tokens), t => t.Text == "wrong");
            Assert.Contains(result.Candidates, c => c.Tokens.Any(t => t.Text == "selected"));
        }
        [Fact]
        public void BooleanFallbackAndMergeRemainConservative()
        {
            string text = @"#if A
#else
#endif
#if A
first
#else
second
#endif";
            var result = ConditionalProcessor.Process(HlslSource.FromDocument(new TextSnapshot(text, 1)), "main");
            Assert.Empty(result.Limitations); Assert.Equal(2, result.Candidates.Count);
            string nine = "#if " + string.Join(" && ", Enumerable.Range(0, 9).Select(i => "A" + i)) + "\nouter\n#if EXTRA\nyes\n#else\nno\n#endif\n#endif";
            var fallback = ConditionalProcessor.Process(HlslSource.FromDocument(new TextSnapshot(nine, 1)), "main");
            Assert.Empty(fallback.Limitations);
            Assert.Contains(fallback.Candidates, c => c.Tokens.Any(t => t.Text == "yes"));
            Assert.Contains(fallback.Candidates, c => c.Tokens.Any(t => t.Text == "no"));
        }
        [Fact]
        public void BooleanImplicationAndDeMorganEliminateImpossibleBranches()
        {
            string text = @"#if A && B
both
#if !A || !B
wrong
#else
consistent
#endif
#else
notBoth
#if A && B
wrong
#endif
#endif";
            var result = ConditionalProcessor.Process(HlslSource.FromDocument(new TextSnapshot(text, 1)), "main");
            Assert.Empty(result.Limitations);
            Assert.Equal(new[] { "both consistent", "notBoth" }, result.Candidates.Select(c => string.Join(" ", c.Tokens.Select(t => t.Text))).OrderBy(t => t));
        }
        [Fact]
        public void CompositeMacroNegationPreservesPrecedence()
        {
            string prefix = @"#define EXPR A || B
#if EXPR
a
#else
b
#endif
";
            var result = ConditionalProcessor.Process(HlslSource.FromDocument(new TextSnapshot(prefix + @"#if !EXPR
c
#else
d
#endif", 1)), "main");
            Assert.Empty(result.Limitations);
            Assert.Contains(result.Candidates, c => string.Join(" ", c.Tokens.Select(t => t.Text)) == "a c");
            var elif = ConditionalProcessor.Process(HlslSource.FromDocument(new TextSnapshot(@"#define EXPR A || B
#if EXPR
a
#elif !EXPR
b
#else
c
#endif", 1)), "main");
            Assert.Empty(elif.Limitations);
            Assert.Contains(elif.Candidates, c => c.Tokens.Single().Text == "b");
        }
        [Fact]
        public void RepeatedConditionsRespectPriorChoices()
        {
            string text = @"#if FEATURE
a
#else
b
#endif
#if !FEATURE
c
#elif FEATURE
d
#else
impossible
#endif";
            var result = ConditionalProcessor.Process(HlslSource.FromDocument(new TextSnapshot(text, 1)), "main");
            Assert.Empty(result.Limitations);
            Assert.Equal(new[] { "a d", "b c" }, result.Candidates.Select(c => string.Join(" ", c.Tokens.Select(t => t.Text))).OrderBy(t => t));
        }
        [Fact]
        public void MacroMutationInvalidatesTransitiveFacts()
        {
            string text = @"#define ALIAS FEATURE
#if ALIAS
a
#else
b
#endif
#undef FEATURE
#define FEATURE 0
#if ALIAS
wrong
#else
right
#endif";
            var result = ConditionalProcessor.Process(HlslSource.FromDocument(new TextSnapshot(text, 1)), "main");
            Assert.Empty(result.Limitations); Assert.Equal(2, result.Candidates.Count);
            Assert.All(result.Candidates, c => Assert.Equal("right", c.Tokens.Last().Text));
        }
        [Fact]
        public void EmptyUnknownBranchesSafelyCoalesce()
        {
            string text = string.Concat(Enumerable.Range(0, 60).Select(i => "#if FEATURE" + i + @"
#else
#endif
")) + "right";
            var result = ConditionalProcessor.Process(HlslSource.FromDocument(new TextSnapshot(text, 1)), "main");
            Assert.Empty(result.Limitations); Assert.Single(result.Candidates);
        }
        [Theory]
        [InlineData("1 + 2 * 3 == 7", true)]
        [InlineData("0 && UNKNOWN", false)]
        [InlineData("1 || UNKNOWN", true)]
        [InlineData("UNKNOWN", null)]
        [InlineData("1 / 0", null)]
        [InlineData("(4 << 1) == 8", true)]
        public void IntegerConditionsRemainConservative(string expression, bool? expected)
        { Assert.Equal(expected, ConditionalExpression.Evaluate(expression, new MacroEnvironment())); }
        [Fact]
        public void SequentialClosedConditionsDoNotConsumeNestingDepth()
        {
            string text = string.Concat(Enumerable.Repeat("#if 0\nwrong\n#endif\n", 100)) + "right";
            var result = ConditionalProcessor.Process(HlslSource.FromDocument(new TextSnapshot(text, 1)), "main");
            Assert.Empty(result.Limitations);
            Assert.Equal("right", Assert.Single(Assert.Single(result.Candidates).Tokens).Text);
        }
        [Fact]
        public void KnownBranchesExecuteAndSiblingMacrosDoNotLeak()
        {
            string text = "#define X 1\n#if X\n#define VALUE 7\n#else\n#define VALUE 9\n#endif\nVALUE";
            var result = ConditionalProcessor.Process(HlslSource.FromDocument(new TextSnapshot(text, 1)), "main");
            Assert.Empty(result.Limitations); Assert.Equal("7", Assert.Single(Assert.Single(result.Candidates).Tokens).Text);
        }
        [Fact]
        public void UnknownBranchesKeepIndependentEnvironmentsThroughFollowingCode()
        {
            string text = "#if VARIANT\n#define VALUE 7\n#else\n#define VALUE 9\n#endif\nVALUE";
            var result = ConditionalProcessor.Process(HlslSource.FromDocument(new TextSnapshot(text, 1)), "main");
            Assert.Empty(result.Limitations);
            Assert.Equal(new[] { "7", "9" }, result.Candidates.Select(c => Assert.Single(c.Tokens).Text));
            Assert.All(result.Candidates, c => Assert.NotEmpty(c.Conditions));
        }
        [Fact]
        public void IncludeCallbackExecutesOnlySelectedBranchesWithBranchEnvironment()
        {
            string text = "#if 0\n#include \"wrong\"\n#else\n#define PATH \"right\"\n#include PATH\n#endif";
            int calls = 0;
            var result = ConditionalProcessor.Process(HlslSource.FromDocument(new TextSnapshot(text, 1)), "main", include: (environment, tokens) =>
            {
                calls++; Assert.Equal("\"right\"", Assert.Single(tokens).Text);
                Assert.True(environment.IsDefined("PATH"));
                return environment.Expand(MacroEnvironment.Tokenize("visible", "dependency"));
            });
            Assert.Empty(result.Limitations); Assert.Equal(1, calls);
            Assert.Equal("visible", Assert.Single(Assert.Single(result.Candidates).Tokens).Text);
        }
        [Theory]
        [InlineData("#define ALIAS ABSENT\n#undef ABSENT\n#if ALIAS\nwrong\n#else\nright\n#endif")]
        [InlineData("#define ALIAS(x) x\n#undef ABSENT\n#if ALIAS(ABSENT)\nwrong\n#else\nright\n#endif")]
        public void ExpandedExplicitUndefIsKnownZero(string text)
        {
            var result = ConditionalProcessor.Process(HlslSource.FromDocument(new TextSnapshot(text, 1)), "main");
            Assert.Empty(result.Limitations);
            Assert.Equal("right", Assert.Single(Assert.Single(result.Candidates).Tokens).Text);
        }
        [Fact]
        public void ExplicitUndefIsKnownAbsentWhileUnconfiguredMacrosRemainUnknown()
        {
            var environment = new MacroEnvironment(); environment.Undefine("ABSENT");
            Assert.False(ConditionalExpression.Evaluate("defined(ABSENT)", environment));
            Assert.False(ConditionalExpression.Evaluate("ABSENT", environment));
            Assert.Null(ConditionalExpression.Evaluate("defined(UNCONFIGURED)", environment));
            Assert.True(ConditionalExpression.Evaluate("010 == 8", environment));
        }
        [Fact]
        public void ExponentialBranchingStopsAtCandidateBudget()
        {
            string text = string.Concat(Enumerable.Range(0, 8).Select(i => "#if UNKNOWN" + i + "\na\n#else\nb\n#endif\n"));
            var result = ConditionalProcessor.Process(HlslSource.FromDocument(new TextSnapshot(text, 1)), "main");
            Assert.Single(result.Limitations); Assert.Contains("main:", result.Limitations[0]); Assert.Contains("candidates=", result.Limitations[0]); Assert.Empty(result.Candidates);
        }
        [Fact]
        public void NestedElifAndClosedWorldUndefinedRules()
        {
            string text = "#ifdef ABSENT\nwrong\n#elif 1\n#if 0\nwrong\n#else\nright\n#endif\n#endif";
            var result = ConditionalProcessor.Process(HlslSource.FromDocument(new TextSnapshot(text, 1)), "main", undefinedIsZero: true);
            Assert.Empty(result.Limitations); Assert.Equal("right", Assert.Single(Assert.Single(result.Candidates).Tokens).Text);
        }
    }
}
