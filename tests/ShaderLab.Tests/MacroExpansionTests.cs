using System;
using System.Linq;
using System.Threading;
using ShaderLab.Preprocessing;
using ShaderLab.Text;
using ShaderLab.Syntax.Hlsl;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class MacroExpansionTests
    {
        private static MacroDefinition Definition(string name, string body, params string[] parameters)
        { return new MacroDefinition(new MacroToken(name, "file:///macros.hlsl", new TextSpan(0, name.Length)), MacroEnvironment.Tokenize(body, "file:///macros.hlsl"), parameters); }
        private static string Expand(MacroEnvironment environment, string text)
        { return string.Join(" ", environment.Expand(MacroEnvironment.Tokenize(text, "file:///main.hlsl")).Tokens.Select(t => t.Text)); }
        [Fact]
        public void ObjectMacrosRescanAndUndefineWithoutLeakingBetweenEnvironments()
        {
            MacroEnvironment environment = new MacroEnvironment();
            environment.Define(new MacroDefinition(new MacroToken("A", "def", new TextSpan(0, 1)), MacroEnvironment.Tokenize("B", "def")));
            environment.Define(new MacroDefinition(new MacroToken("B", "def", new TextSpan(0, 1)), MacroEnvironment.Tokenize("42", "def")));
            Assert.Equal("42 42", Expand(environment, "A A"));
            environment.Undefine("B"); Assert.Equal("B", Expand(environment, "A"));
            Assert.Equal("A", Expand(new MacroEnvironment(), "A"));
        }
        [Fact]
        public void FunctionMacrosHandleNestedCallsRepeatedParametersAndEmptyArguments()
        {
            MacroEnvironment environment = new MacroEnvironment();
            environment.Define(Definition("TWICE", "x + x", "x"));
            environment.Define(Definition("ZERO", "0"));
            Assert.Equal("f ( 1 , 2 ) + f ( 1 , 2 )", Expand(environment, "TWICE(f(1,2))"));
            Assert.Equal("1 + 1 + 1 + 1", Expand(environment, "TWICE(TWICE(1))"));
            Assert.Equal("0 TWICE", Expand(environment, "ZERO() TWICE"));
            Assert.Equal("+", Expand(environment, "TWICE()"));
        }
        [Fact]
        public void SourcesKeepParameterLocationsAndExpansionChain()
        {
            MacroEnvironment environment = new MacroEnvironment(); environment.Define(Definition("ID", "x", "x"));
            var result = environment.Expand(MacroEnvironment.Tokenize("ID(value)", "file:///main.hlsl"));
            MacroToken value = Assert.Single(result.Tokens);
            Assert.Equal("file:///main.hlsl", value.Uri); Assert.Equal(3, value.Span.Start);
            Assert.Equal("ID", Assert.Single(value.Origins).Definition.Text);
            Assert.Equal(0, value.Origins[0].Call.Span.Start);
        }
        [Fact]
        public void ArgumentPasteTokensAreNotReplacementOperators()
        {
            string text = "#define ID(x) x\n#define CAT(a,b) a ## b\nID(a ## b) CAT(x ## y,z)";
            var result = new MacroEnvironment().Process(HlslSource.FromDocument(new TextSnapshot(text, 1)), "main");
            Assert.Empty(result.Limitations);
            Assert.Equal("a ## b x ## yz", string.Join(" ", result.Tokens.Select(t => t.Text)));
        }
        [Theory]
        [InlineData(". . .", false)]
        [InlineData("./*comment*/..", false)]
        [InlineData("...", true)]
        [InlineData(".\\\n..", true)]
        public void VariadicEllipsisRequiresLogicalAdjacency(string ellipsis, bool valid)
        {
            string text = "#define F(" + ellipsis + ") __VA_ARGS__\nF(1)";
            var result = new MacroEnvironment().Process(HlslSource.FromDocument(new TextSnapshot(text, 1)), "main");
            Assert.Equal(valid, result.Limitations.Count == 0);
            if (valid) { Assert.Equal("1", Assert.Single(result.Tokens).Text); }
        }
        [Fact]
        public void LargeArgumentUseAnalysisIsBudgeted()
        {
            int count = 10000;
            string[] parameters = Enumerable.Range(0, count).Select(i => "p" + i).ToArray();
            MacroEnvironment environment = new MacroEnvironment();
            environment.Define(Definition("F", string.Join(" ", Enumerable.Repeat("0", count)), parameters));
            var input = MacroEnvironment.Tokenize("F(" + new string(',', count - 1) + ")", "main");
            // Enough to collect arguments, insufficient for the single replacement-use traversal.
            var limited = environment.Expand(input, maximumSteps: count + 10);
            Assert.NotEmpty(limited.Limitations); Assert.Empty(limited.Tokens);
            // Sufficient analysis budget gives the ordinary replacement without quadratic scans.
            var complete = environment.Expand(input, maximumSteps: 100000);
            Assert.Empty(complete.Limitations); Assert.Equal(count, complete.Tokens.Count);
        }
        [Fact]
        public void ReplacementBoundaryRescansWithoutReenablingRecursiveNames()
        {
            MacroEnvironment environment = new MacroEnvironment();
            environment.Define(new MacroDefinition(new MacroToken("ALIAS", "def", new TextSpan(0, 5)), MacroEnvironment.Tokenize("F", "def")));
            environment.Define(Definition("F", "x + x", "x"));
            Assert.Equal("2 + 2 3 + 3", Expand(environment, "ALIAS(2) F(3)"));
            environment.Define(new MacroDefinition(new MacroToken("A", "def", new TextSpan(0, 1)), MacroEnvironment.Tokenize("B", "def")));
            environment.Define(new MacroDefinition(new MacroToken("B", "def", new TextSpan(0, 1)), MacroEnvironment.Tokenize("A", "def")));
            Assert.Equal("A A", Expand(environment, "A A"));
        }
        [Fact]
        public void PasteUsesRawArgumentsAndStringificationPreservesTokenSpacing()
        {
            MacroEnvironment environment = new MacroEnvironment();
            environment.Define(Definition("CAT", "a ## b", "a", "b"));
            environment.Define(Definition("STR", "# x", "x"));
            Assert.Equal("float4", Expand(environment, "CAT(float,4)"));
            environment.Define(new MacroDefinition(new MacroToken("A", "def", new TextSpan(0, 1)), MacroEnvironment.Tokenize("99", "def")));
            environment.Define(new MacroDefinition(new MacroToken("AB", "def", new TextSpan(0, 2)), MacroEnvironment.Tokenize("7", "def")));
            Assert.Equal("7", Expand(environment, "CAT(A,B)"));
            Assert.Equal("\"A\"", Expand(environment, "STR(A)"));
            Assert.Equal("name name", Expand(environment, "CAT(,name) CAT(name,)"));
            Assert.Equal("\"a+b\" \"a + b\"", Expand(environment, "STR(a+b) STR(a + b)"));
            Assert.NotEmpty(environment.Expand(MacroEnvironment.Tokenize("CAT(+,*)", "main")).Limitations);
        }
        [Fact]
        public void DirectivesExecuteInOrderWithAbsoluteSourcesAndStopAtUnknownControl()
        {
            string text = "#define F(x) x + x\nF(2)\n#undef F\nF(3)\n#define CAT(a,b) a ## b\nCAT(float,4)\n#if UNKNOWN\n#define WRONG 1\n#endif\n";
            MacroEnvironment environment = new MacroEnvironment();
            var result = environment.Process(HlslSource.FromDocument(new TextSnapshot(text, 1)), "file:///main.hlsl");
            Assert.Equal("2 + 2 F ( 3 ) float4", string.Join(" ", result.Tokens.Select(t => t.Text)));
            Assert.Contains(result.Limitations, s => s.Contains("#if"));
            Assert.Equal("WRONG", Expand(environment, "WRONG"));
            Assert.Equal(text.IndexOf("2)", StringComparison.Ordinal), result.Tokens[0].Span.Start);
            Assert.Equal("F", result.Tokens[0].Origins.Last().Definition.Text);
        }
        [Theory]
        [InlineData("\n")]
        [InlineData("\r\n")]
        [InlineData("\r")]
        public void SplicingJoinsTokensAndMapsDiscontinuousOriginalParts(string newline)
        {
            string body = "#def\\" + newline + "ine NA\\" + newline + "ME(x) x\nNA\\" + newline + "ME(va\\" + newline + "lue)";
            string host = "prefix:" + body;
            var result = new MacroEnvironment().Process(new HlslSource(new TextSnapshot(host, 1), new TextSpan(7, body.Length)), "host");
            Assert.Empty(result.Limitations);
            MacroToken value = Assert.Single(result.Tokens);
            Assert.Equal("value", value.Text); Assert.Equal(2, value.SourceParts.Count);
            Assert.Equal("value", string.Concat(value.SourceParts.Select(p => host.Substring(p.Start, p.Length))));
            Assert.Equal(host.IndexOf("va\\", StringComparison.Ordinal), value.Span.Start);
            MacroToken definition = Assert.Single(value.Origins).Definition;
            Assert.Equal("NAME", definition.Text); Assert.Equal(2, definition.SourceParts.Count);
            Assert.Equal("NAME", string.Concat(definition.SourceParts.Select(p => host.Substring(p.Start, p.Length))));
        }
        [Fact]
        public void SplicingHappensBeforeCommentsStringsAndStringification()
        {
            string text = "#define STR(x) #x\nSTR(a\\\n+b)\n// continued\\\nignored\n\"ab\\\ncd\"";
            var result = new MacroEnvironment().Process(HlslSource.FromDocument(new TextSnapshot(text, 1)), "main");
            Assert.Empty(result.Limitations);
            Assert.Equal(new[] { "\"a+b\"", "\"abcd\"" }, result.Tokens.Select(t => t.Text));
            Assert.Equal(2, result.Tokens[1].SourceParts.Count);
        }
        [Fact]
        public void VariadicForwardingPreservesCommasNestedCallsEmptyAndSources()
        {
            string text = "#define FORWARD(fn, ...) fn(__VA_ARGS__)\n#define ALL(...) __VA_ARGS__\n#define S(...) #__VA_ARGS__\nFORWARD(float4, 1, f(2,3), 4) ALL() ALL(5,6) S(a,b)";
            var result = new MacroEnvironment().Process(HlslSource.FromDocument(new TextSnapshot(text, 1)), "main");
            Assert.Empty(result.Limitations);
            Assert.Equal("float4 ( 1 , f ( 2 , 3 ) , 4 ) 5 , 6 \"a,b\"", string.Join(" ", result.Tokens.Select(t => t.Text)));
            MacroToken argument = result.Tokens.First(t => t.Text == "1");
            Assert.Equal(text.IndexOf("1, f", StringComparison.Ordinal), argument.Span.Start);
            Assert.Equal("FORWARD", argument.Origins.Last().Definition.Text);
            string omitted = "#define F(x,...) x __VA_ARGS__\nF(1) F(2,)";
            var empty = new MacroEnvironment().Process(HlslSource.FromDocument(new TextSnapshot(omitted, 1)), "main");
            Assert.Empty(empty.Limitations); Assert.Equal(new[] { "1", "2" }, empty.Tokens.Select(t => t.Text));
        }
        [Fact]
        public void UnsupportedVariadicExtensionsAndMalformedEllipsisAreReported()
        {
            foreach (string text in new[] { "#define F(args...) args", "#define F(...,x) x", "#define F(...) __VA_OPT__(x)" })
            {
                Assert.NotEmpty(new MacroEnvironment().Process(HlslSource.FromDocument(new TextSnapshot(text, 1)), "main").Limitations);
            }
            string gnu = "#define F(x,...) x , ## __VA_ARGS__\nF(1)";
            Assert.NotEmpty(new MacroEnvironment().Process(HlslSource.FromDocument(new TextSnapshot(gnu, 1)), "main").Limitations);
        }
        [Fact]
        public void EmbeddedDirectiveSourcesAndMalformedDefinitionsAreConservative()
        {
            string body = "#define ID(x) x\nID(value)";
            string host = "prefix\n" + body + "\nsuffix";
            var result = new MacroEnvironment().Process(new HlslSource(new TextSnapshot(host, 1), new TextSpan(7, body.Length)), "host");
            Assert.Empty(result.Limitations);
            Assert.Equal(host.IndexOf("value", StringComparison.Ordinal), Assert.Single(result.Tokens).Span.Start);
            var invalid = new MacroEnvironment().Process(HlslSource.FromDocument(new TextSnapshot("#define F(a,) a\nF(1)", 1)), "host");
            Assert.NotEmpty(invalid.Limitations); Assert.Empty(invalid.Tokens);
            Assert.Throws<ArgumentException>(() => Definition("F", "a ## ## b", "a", "b"));
            Assert.Throws<ArgumentException>(() => Definition("F", "# other", "a"));
            var budget = new MacroEnvironment().Process(HlslSource.FromDocument(new TextSnapshot("#define X 1\nX X X", 1)), "host", maximumSteps: 1);
            Assert.NotEmpty(budget.Limitations);
        }
        [Fact]
        public void DirectiveContinuationsCommentsAndObjectFunctionDistinction()
        {
            string text = "#define A(x) x + \\\n1\n#define B (9)\n#define C /* comment */ 4\nA(2) B C";
            var result = new MacroEnvironment().Process(HlslSource.FromDocument(new TextSnapshot(text, 1)), "main");
            Assert.Empty(result.Limitations);
            Assert.Equal("2 + 1 ( 9 ) 4", string.Join(" ", result.Tokens.Select(t => t.Text)));
        }
        [Fact]
        public void RecursionBudgetsCancellationAndUnsupportedOperatorsAreExplicit()
        {
            MacroEnvironment environment = new MacroEnvironment();
            environment.Define(new MacroDefinition(new MacroToken("A", "def", new TextSpan(0, 1)), MacroEnvironment.Tokenize("A", "def")));
            Assert.Equal("A A", Expand(environment, "A A"));
            Assert.NotEmpty(environment.Expand(MacroEnvironment.Tokenize("A A A", "main"), maximumSteps: 1).Limitations);
            Assert.Throws<OperationCanceledException>(() => environment.Expand(MacroEnvironment.Tokenize("A", "main"), new CancellationToken(true)));
            Assert.Throws<ArgumentException>(() => Definition("PASTE", "## b", "b"));
            environment.Define(Definition("F", "x", "x"));
            Assert.NotEmpty(environment.Expand(MacroEnvironment.Tokenize("F(1,2)", "main")).Limitations);
            Assert.NotEmpty(environment.Expand(MacroEnvironment.Tokenize("F(", "main")).Limitations);
        }
    }
}
