using System.Linq;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Text;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class IncompleteSignatureParserTests
    {
        [Theory]
        [InlineData("", 1)]
        [InlineData("1", 0)]
        public void BalancedTrailingEmptySlotRetainsOriginalLayout(string prefix, int diagnostics)
        {
            var parse = HlslParser.Parse(new TextSnapshot("float use(){return f(" + prefix + ",);}", 1));
            var call = Find(parse.Root);
            Assert.Equal(5, call.Elements.Count);
            Assert.Equal(HlslNodeKind.NameExpression, ((HlslNode)call.Elements[0]).Kind);
            Assert.Equal("(", ((HlslToken)call.Elements[1]).Text);
            var argument = (HlslNode)call.Elements[2];
            Assert.Equal(prefix.Length == 0 ? HlslNodeKind.Unknown : HlslNodeKind.LiteralExpression, argument.Kind);
            if (prefix.Length == 0) { Assert.Empty(argument.Elements); }
            var comma = (HlslToken)call.Elements[3];
            Assert.Equal(",", comma.Text); Assert.Equal(")", ((HlslToken)call.Elements[4]).Text);
            Assert.Empty(parse.Lex.Diagnostics); Assert.Equal(diagnostics, parse.Diagnostics.Count);
            if (diagnostics != 0)
            {
                Assert.Equal(HlslDiagnosticCode.ExpectedToken, parse.Diagnostics[0].Code);
                Assert.Equal("Expected expression.", parse.Diagnostics[0].Message);
                Assert.Equal(comma.Span, parse.Diagnostics[0].Span);
            }
        }
        private static HlslNode Find(HlslNode node)
        {
            if (node.Kind == HlslNodeKind.CallExpression) { return node; }
            foreach (var child in node.Elements.OfType<HlslNode>()) { var result = FindOrNull(child); if (result != null) { return result; } }
            throw new System.InvalidOperationException();
        }
        private static HlslNode? FindOrNull(HlslNode node)
        {
            if (node.Kind == HlslNodeKind.CallExpression) { return node; }
            foreach (var child in node.Elements.OfType<HlslNode>()) { var result = FindOrNull(child); if (result != null) { return result; } }
            return null;
        }
    }
}
