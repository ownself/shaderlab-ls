using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using ShaderLab.Syntax;
using ShaderLab.Text;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class CorpusTests
    {
        [Theory]
        [InlineData("BuiltinStyle.shader", 1, 2)]
        [InlineData("UrpStyle.shader", 2, 3)]
        public void SyntheticFixturesHaveExpectedStructure(string file, int passes, int programs)
        {
            string text = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", file));
            ShaderLabParseResult result = Check(text);
            Assert.Empty(result.Diagnostics);
            Assert.Equal(passes, Branches(result.Root).Count(n => n.Kind == ShaderLabNodeKind.Pass));
            Assert.Equal(programs, Branches(result.Root).OfType<EmbeddedProgramNode>().Count());
        }

        [Fact]
        public void UnknownLegacyBlockDoesNotCloseParentPass()
        {
            ShaderLabParseResult result = Check("Shader \"T\" { SubShader { Pass { Fog { Color (0,0,0,0) } CGPROGRAM\nvoid f() {}\nENDCG } Pass {} } }");
            Assert.DoesNotContain(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
            Assert.Contains(result.Diagnostics, d => d.Code == DiagnosticCode.UnsupportedSyntax);
            Assert.Equal(2, Branches(result.Root).Count(n => n.Kind == ShaderLabNodeKind.Pass));
            Assert.Single(Branches(result.Root).OfType<EmbeddedProgramNode>());
        }

        [Fact]
        public void ParserRejectsInputBeyondItsDocumentedBudget()
        {
            TextSnapshot source = new TextSnapshot(new string(' ', ShaderLabParser.MaximumSourceLength + 1), 0);
            Assert.Throws<ArgumentException>(() => ShaderLabParser.Parse(source));
        }

        [Fact]
        public void DeepUnknownBlocksAndCommentsAreIterative()
        {
            string text = "Shader \"T\" { SubShader { Pass { Legacy " + new string('{', 10000) + new string('}', 10000) + " } } }";
            Check(text);
            Check("/*" + new string('*', 100000) + "/");
        }

        [Fact]
        public void FixtureTruncationsAndRandomEditsHaveBoundedRangesAndCoverage()
        {
            foreach (string file in new[] { "BuiltinStyle.shader", "UrpStyle.shader" })
            {
                string text = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", file));
                for (int length = 0; length <= text.Length; length++) { Check(text.Substring(0, length)); }
                Random random = new Random(2020);
                string edited = text;
                string[] insertions = { "{", "}", "/*", "\"", "ENDHLSL", "\r\n", "😀", "", "Pass" };
                for (int iteration = 0; iteration < 300; iteration++)
                {
                    int start = random.Next(edited.Length + 1);
                    int count = random.Next(Math.Min(edited.Length - start, 12) + 1);
                    edited = edited.Remove(start, count).Insert(start, insertions[random.Next(insertions.Length)]);
                    Check(edited);
                }
            }
        }

        private static ShaderLabParseResult Check(string text)
        {
            using CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            ShaderLabParseResult result = ShaderLabParser.Parse(new TextSnapshot(text, 1), timeout.Token);
            List<SyntaxToken> flattened = new List<SyntaxToken>();
            Stack<SyntaxNode> pending = new Stack<SyntaxNode>();
            pending.Push(result.Root);
            while (pending.Count > 0)
            {
                SyntaxNode node = pending.Pop();
                Assert.InRange(node.FullSpan.Start, 0, text.Length);
                Assert.InRange(node.FullSpan.End, node.FullSpan.Start, text.Length);
                Assert.InRange(node.Span.Start, node.FullSpan.Start, node.FullSpan.End);
                Assert.InRange(node.Span.End, node.Span.Start, node.FullSpan.End);
                if (node is SyntaxToken token)
                {
                    if (!token.IsMissing) { flattened.Add(token); }
                }
                else
                {
                    ShaderLabNode branch = (ShaderLabNode)node;
                    for (int index = branch.Elements.Count - 1; index >= 0; index--)
                    {
                        SyntaxNode child = branch.Elements[index];
                        // Missing tokens may anchor after the next token's leading trivia;
                        // parent full ranges must nevertheless contain all children.
                        Assert.InRange(child.FullSpan.Start, branch.FullSpan.Start, branch.FullSpan.End);
                        Assert.InRange(child.FullSpan.End, child.FullSpan.Start, branch.FullSpan.End);
                        pending.Push(child);
                    }
                }
            }
            Assert.Equal(result.Lex.Tokens, flattened);
            Assert.Equal(text, string.Concat(flattened.Select(t => string.Concat(t.LeadingTrivia.Select(v => v.Text)) + t.Text)));
            foreach (SyntaxDiagnostic diagnostic in result.Diagnostics)
            {
                Assert.InRange(diagnostic.Span.End, diagnostic.Span.Start, text.Length);
            }
            return result;
        }

        private static IEnumerable<ShaderLabNode> Branches(ShaderLabNode root)
        {
            yield return root;
            foreach (ShaderLabNode child in root.Elements.OfType<ShaderLabNode>())
            {
                foreach (ShaderLabNode descendant in Branches(child)) { yield return descendant; }
            }
        }
    }
}
