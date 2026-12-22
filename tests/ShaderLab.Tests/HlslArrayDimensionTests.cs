using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using ShaderLab.Semantics;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Text;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class HlslArrayDimensionTests
    {
        private static HlslSemanticResult Bind(string source)
        { return HlslBinder.Bind(HlslParser.Parse(new TextSnapshot(source, 1))); }

        private static IEnumerable<HlslNode> Nodes(HlslNode root)
        {
            yield return root;
            foreach (HlslNode child in root.Elements.OfType<HlslNode>())
            foreach (HlslNode descendant in Nodes(child)) { yield return descendant; }
        }

        private static HlslNode[] Brackets(HlslNode owner)
        {
            return owner.Elements.OfType<HlslNode>().Where(n => n.Kind == HlslNodeKind.Annotation &&
                n.Elements.FirstOrDefault() is HlslToken token && token.Text == "[").ToArray();
        }

        [Theory]
        [InlineData("2", HlslArrayExtentKind.KnownConstant, 2)]
        [InlineData("0002", HlslArrayExtentKind.KnownConstant, 2)]
        [InlineData("2147483647", HlslArrayExtentKind.KnownConstant, int.MaxValue)]
        [InlineData("0002147483647", HlslArrayExtentKind.KnownConstant, int.MaxValue)]
        [InlineData("", HlslArrayExtentKind.Unsized, null)]
        [InlineData(" /* trivia */ \n ", HlslArrayExtentKind.Unsized, null)]
        [InlineData("0", HlslArrayExtentKind.Unsupported, null)]
        [InlineData("000", HlslArrayExtentKind.Unsupported, null)]
        [InlineData("2147483648", HlslArrayExtentKind.Unsupported, null)]
        [InlineData("99999999999999999999999999999999", HlslArrayExtentKind.Unsupported, null)]
        [InlineData("0x2", HlslArrayExtentKind.Unsupported, null)]
        [InlineData("2u", HlslArrayExtentKind.Unsupported, null)]
        [InlineData("2.0", HlslArrayExtentKind.Unsupported, null)]
        [InlineData("2e1", HlslArrayExtentKind.Unsupported, null)]
        [InlineData("N", HlslArrayExtentKind.NonConstant, null)]
        [InlineData("N+1", HlslArrayExtentKind.NonConstant, null)]
        [InlineData("1+2", HlslArrayExtentKind.NonConstant, null)]
        [InlineData("-2", HlslArrayExtentKind.NonConstant, null)]
        [InlineData("(2)", HlslArrayExtentKind.NonConstant, null)]
        [InlineData("call(2)", HlslArrayExtentKind.NonConstant, null)]
        [InlineData("\"2\"", HlslArrayExtentKind.Unsupported, null)]
        [InlineData("2@", HlslArrayExtentKind.Recovered, null)]
        [InlineData("(2", HlslArrayExtentKind.Recovered, null)]
        [InlineData("2)", HlslArrayExtentKind.Recovered, null)]
        [InlineData("([2)]", HlslArrayExtentKind.Recovered, null)]
        public void ExtentClassificationRetainsActualSyntaxAndSpelling(string interior, HlslArrayExtentKind kind, int? extent)
        {
            string source = "float a[" + interior + "];";
            HlslSemanticResult result = Bind(source);
            HlslType type = result.Symbols.Single().Type;
            HlslArrayDimension dimension = Assert.IsType<HlslArrayDimension>(type.ArrayDimension);
            Assert.Equal(kind, dimension.ExtentKind);
            Assert.Equal(extent, dimension.ConstantExtent);
            Assert.Equal(0, dimension.Ordinal);
            Assert.Equal("float[]", type.Name);
            Assert.Same(Brackets(result.Parse.Root.Elements.OfType<HlslNode>().Single()).Single(), dimension.Syntax);
            Assert.Equal("[" + interior + "]", source.Substring(dimension.Syntax.Span.Start, dimension.Syntax.Span.Length));
            Assert.Null(type.ElementType!.ArrayDimension);
        }

        [Theory]
        [InlineData("float a[2;", "a")]
        [InlineData("float a[2][3;", "a")]
        [InlineData("float f(float a[2);", "a")]
        public void MissingClosingBracketNeverCertifiesKnownPrefix(string source, string name)
        {
            HlslSemanticResult result = Bind(source);
            var dimension = result.Symbols.Single(s => s.Name == name).Type.ArrayDimension!;
            Assert.Equal(HlslArrayExtentKind.Recovered, dimension.ExtentKind);
            Assert.Null(dimension.ConstantExtent);
            Assert.Contains(dimension.Syntax.Elements.OfType<HlslToken>(), t => t.IsMissing);
        }

        [Fact]
        public void EveryDeclaratorOwnerRetainsItsOwnAnnotationsAndOrdinals()
        {
            HlslSemanticResult result = Bind("float global[2], secondary[3]; struct S { float field[4]; }; " +
                "cbuffer C { float member[5]; }; float f(float named[6], float [7]) { float local[8], other[9]; }");
            var expected = new Dictionary<string, int> { ["global"] = 2, ["secondary"] = 3, ["field"] = 4,
                ["member"] = 5, ["named"] = 6, ["local"] = 8, ["other"] = 9 };
            HlslNode[] nodes = Nodes(result.Parse.Root).ToArray();
            foreach (var entry in expected)
            {
                HlslSymbol symbol = result.Symbols.Single(s => s.Name == entry.Key);
                HlslNode owner = nodes.Single(n => (n.Kind == HlslNodeKind.Declaration || n.Kind == HlslNodeKind.Declarator ||
                    n.Kind == HlslNodeKind.Parameter) && n.Elements.OfType<HlslToken>().Any(t => t.Span.Equals(symbol.Declaration)));
                Assert.Same(Brackets(owner).Single(), symbol.Type.ArrayDimension!.Syntax);
                Assert.Equal(0, symbol.Type.ArrayDimension.Ordinal);
                Assert.Equal(entry.Value, symbol.Type.ArrayDimension.ConstantExtent);
            }
            var signature = result.Symbols.Single(s => s.Name == "f").FunctionSignature!;
            Assert.True(signature.IsComplete);
            Assert.Same(signature.Parameters[0].Symbol!.Type, signature.Parameters[0].Type);
            Assert.Null(signature.Parameters[1].Symbol);
            HlslNode unnamed = nodes.Single(n => n.Kind == HlslNodeKind.Parameter && !n.Elements.OfType<HlslToken>().Any());
            Assert.Same(Brackets(unnamed).Single(), signature.Parameters[1].Type.ArrayDimension!.Syntax);
            Assert.Equal(7, signature.Parameters[1].Type.ArrayDimension!.ConstantExtent);
        }

        [Theory]
        [InlineData("float", "[6]", true)]
        [InlineData("int", "[6]", true)]
        [InlineData("float", "[]", false)]
        [InlineData("float", "[6][3]", false)]
        [InlineData("float2", "[6]", false)]
        public void ParameterAnnotationIdentityIsIndependentOfFiniteSignatureCompleteness(string element, string suffix, bool complete)
        {
            HlslSemanticResult result = Bind("float f(" + element + " named" + suffix + ", " + element + " " + suffix + ");");
            var signature = result.Symbols.Single(s => s.Name == "f").FunctionSignature!;
            Assert.Equal(complete, signature.IsComplete);
            HlslNode[] owners = Nodes(result.Parse.Root).Where(n => n.Kind == HlslNodeKind.Parameter).ToArray();
            Assert.Equal(2, owners.Length);
            Assert.Same(signature.Parameters[0].Symbol!.Type, signature.Parameters[0].Type);
            Assert.Null(signature.Parameters[1].Symbol);
            for (int i = 0; i < owners.Length; i++)
            {
                HlslNode[] brackets = Brackets(owners[i]);
                HlslType type = signature.Parameters[i].Type;
                for (int ordinal = brackets.Length - 1; ordinal >= 0; ordinal--)
                {
                    Assert.Same(brackets[ordinal], type.ArrayDimension!.Syntax);
                    Assert.Equal(ordinal, type.ArrayDimension.Ordinal);
                    type = type.ElementType!;
                }
                Assert.Equal(element, type.Name);
            }
        }

        [Theory]
        [InlineData("2", HlslArrayExtentKind.KnownConstant, 2, 3)]
        [InlineData("", HlslArrayExtentKind.Unsized, null, 4)]
        public void StructureResolutionAndIndexingPreserveExistingWrapperOrder(string first, HlslArrayExtentKind kind, int? extent, int second)
        {
            HlslSemanticResult result = Bind("struct S { float x; }; S a[" + first + "][" + second + "]; void f() { a[0][0].x; }");
            HlslType outer = result.Symbols.Single(s => s.Name == "a").Type;
            HlslType inner = outer.ElementType!;
            Assert.Equal("S[][]", outer.Name);
            Assert.Equal(1, outer.ArrayDimension!.Ordinal);
            Assert.Equal(second, outer.ArrayDimension.ConstantExtent);
            Assert.Equal(0, inner.ArrayDimension!.Ordinal);
            Assert.Equal(kind, inner.ArrayDimension.ExtentKind);
            Assert.Equal(extent, inner.ArrayDimension.ConstantExtent);
            Assert.Equal(HlslTypeKind.Structure, inner.ElementType!.Kind);
            Assert.Null(inner.ElementType.ArrayDimension);
            HlslNode owner = Nodes(result.Parse.Root).Single(n => n.Kind == HlslNodeKind.Declaration && Brackets(n).Length == 2);
            Assert.Same(Brackets(owner)[0], inner.ArrayDimension.Syntax);
            Assert.Same(Brackets(owner)[1], outer.ArrayDimension.Syntax);
            HlslType indexedArray = result.ExpressionTypes.Single(e => e.Key.Kind == HlslNodeKind.IndexExpression && e.Value.Kind == HlslTypeKind.Array).Value;
            Assert.Same(inner, indexedArray);
            Assert.Same(inner.ArrayDimension, indexedArray.ArrayDimension);
            Assert.Single(result.Bindings.Single(b => b.Name == "x").Candidates);
        }

        [Theory]
        [InlineData("Texture2D<float4>", "Texture2D")]
        [InlineData("StructuredBuffer<vector<float,4>>", "StructuredBuffer")]
        public void KnownDimensionsDoNotCertifyGenericElementSyntax(string syntax, string name)
        {
            HlslSemanticResult result = Bind(syntax + " a[2]; void f(" + syntax + " p[2]);");
            HlslType array = result.Symbols.Single(s => s.Name == "a").Type;
            Assert.Equal(name + "[]", array.Name);
            Assert.Equal(HlslArrayExtentKind.KnownConstant, array.ArrayDimension!.ExtentKind);
            Assert.Equal(HlslTypeKind.Resource, array.ElementType!.Kind);
            Assert.Null(array.ElementType.ElementType);
            Assert.Null(array.ElementType.ArrayDimension);
            Assert.False(result.Symbols.Single(s => s.Name == "f").FunctionSignature!.IsComplete);
        }

        [Fact]
        public void EmbeddedOffsetsAreAbsoluteUtf16AndOwnedByTheParsedDocument()
        {
            const string prefix = "// \U0001F600 host\nHLSLPROGRAM\n";
            const string content = "float a[0002];";
            var document = new TextSnapshot(prefix + content + "\nENDHLSL", 1);
            var source = new HlslSource(document, new TextSpan(prefix.Length, content.Length));
            HlslSemanticResult result = HlslBinder.Bind(HlslParser.Parse(source));
            var dimension = result.Symbols.Single().Type.ArrayDimension!;
            Assert.Same(document, result.Parse.Lex.Source.Document);
            Assert.Equal(prefix.Length + content.IndexOf('['), dimension.Syntax.Span.Start);
            Assert.Same(Brackets(result.Parse.Root.Elements.OfType<HlslNode>().Single()).Single(), dimension.Syntax);
            Assert.Equal("[0002]", document.Text.Substring(dimension.Syntax.Span.Start, dimension.Syntax.Span.Length));
        }

        [Fact]
        public void LongDecimalSpellingIsBoundedAndCancellationIsHonored()
        {
            string source = "float a[" + new string('0', 100000) + "2];";
            HlslParseResult parse = HlslParser.Parse(new TextSnapshot(source, 1));
            Assert.Equal(2, HlslBinder.Bind(parse).Symbols.Single().Type.ArrayDimension!.ConstantExtent);
            Assert.Throws<OperationCanceledException>(() => HlslBinder.Bind(parse, new CancellationToken(true)));
            var overflow = Bind("float a[" + new string('9', 100000) + "];");
            Assert.Equal(HlslArrayExtentKind.Unsupported, overflow.Symbols.Single().Type.ArrayDimension!.ExtentKind);
        }

        [Fact]
        public void NonArrayTypesHaveNoDimension()
        {
            HlslSemanticResult result = Bind("struct S { float field; }; float scalar; float2 vector; float2x3 matrix; Texture2D resource; S value; void f();");
            Assert.All(result.Symbols, s => Assert.Null(s.Type.ArrayDimension));
        }
    }
}
