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
    public sealed class HlslResourceMetadataTests
    {
        private static HlslSemanticResult Bind(string source)
        { return HlslBinder.Bind(HlslParser.Parse(new TextSnapshot(source, 1))); }

        private static IEnumerable<HlslNode> Nodes(HlslNode root)
        {
            yield return root;
            foreach (HlslNode child in root.Elements.OfType<HlslNode>())
            foreach (HlslNode descendant in Nodes(child)) { yield return descendant; }
        }

        private static HlslType Resource(HlslType type)
        {
            while (type.Kind == HlslTypeKind.Array) { type = type.ElementType!; }
            Assert.Equal(HlslTypeKind.Resource, type.Kind);
            Assert.Null(type.ElementType);
            return type;
        }

        private static HlslResourceTypeSyntax Metadata(HlslType type)
        { return Assert.IsType<HlslResourceTypeSyntax>(Resource(type).ResourceSyntax); }

        public static IEnumerable<object[]> CertifiedSpellings()
        {
            foreach (string family in new[] { "Texture2D", "Texture2DArray", "TextureCube" })
            foreach (string prefix in new[] { "float", "int" })
            for (int suffix = 0; suffix <= 4; suffix++)
            { yield return new object[] { family, prefix + (suffix == 0 ? "" : suffix.ToString()), prefix == "float" ? HlslNumericBase.Float : HlslNumericBase.Int, Math.Max(1, suffix) }; }
        }

        [Theory]
        [MemberData(nameof(CertifiedSpellings))]
        public void FiniteNumericSpellingsRetainActualTokens(string family, string spelling, HlslNumericBase numericBase, int components)
        {
            var result = Bind("const " + family + "< /* trivia */ " + spelling + "> value;");
            HlslType type = result.Symbols.Single().Type;
            var metadata = Metadata(type);
            HlslNode syntax = Nodes(result.Parse.Root).Single(n => n.Kind == HlslNodeKind.Type);
            Assert.Same(syntax, metadata.Syntax);
            Assert.Equal("const", ((HlslToken)syntax.Elements[0]).Text);
            Assert.Same(syntax.Elements[1], metadata.NameToken);
            Assert.Equal(family, type.Name);
            Assert.Equal(HlslResourceArgumentKind.CertifiedNumeric, metadata.ArgumentKind);
            var numeric = Assert.IsType<HlslResourceNumericArgument>(metadata.NumericArgument);
            Assert.Equal(0, numeric.Ordinal);
            Assert.Equal(spelling, numeric.Token.Text);
            Assert.Equal(numericBase, numeric.NumericBase);
            Assert.Equal(components, numeric.Components);
            Assert.Same(metadata.GenericTokens[1], numeric.Token);
            Assert.Equal(3, metadata.GenericTokens.Count);
            for (int i = 0; i < metadata.GenericTokens.Count; i++)
            { Assert.Same(syntax.Elements[i + 2], metadata.GenericTokens[i]); }
            Assert.True(((ICollection<HlslToken>)metadata.GenericTokens).IsReadOnly);
            Assert.Throws<NotSupportedException>(() => ((IList<HlslToken>)metadata.GenericTokens).Clear());
        }

        [Theory]
        [InlineData("Texture2D")]
        [InlineData("Texture2DArray")]
        [InlineData("TextureCube")]
        [InlineData("SamplerState")]
        public void OmittedIsExplicitAndDoesNotInventDefaults(string family)
        {
            var result = Bind(family + " value;");
            var metadata = Metadata(result.Symbols.Single().Type);
            Assert.Equal(HlslResourceArgumentKind.Omitted, metadata.ArgumentKind);
            Assert.Empty(metadata.GenericTokens);
            Assert.Null(metadata.NumericArgument);
        }

        [Theory]
        [InlineData("Texture2D<Alias>", HlslResourceArgumentKind.Unsupported)]
        [InlineData("Texture2D<vector<float,4>>", HlslResourceArgumentKind.Unsupported)]
        [InlineData("Texture2D<float4,int>", HlslResourceArgumentKind.Unsupported)]
        [InlineData("Texture2D<>", HlslResourceArgumentKind.Unsupported)]
        [InlineData("Texture2D< /* empty */ >", HlslResourceArgumentKind.Unsupported)]
        [InlineData("Texture2D<(float4)>", HlslResourceArgumentKind.Unsupported)]
        [InlineData("Texture2D<float4+int>", HlslResourceArgumentKind.Unsupported)]
        [InlineData("Texture2D<float5>", HlslResourceArgumentKind.Unsupported)]
        [InlineData("Texture2D<uint4>", HlslResourceArgumentKind.Unsupported)]
        [InlineData("Texture2D<half4>", HlslResourceArgumentKind.Unsupported)]
        [InlineData("Texture2D<FLOAT4>", HlslResourceArgumentKind.Unsupported)]
        [InlineData("SamplerState<float4>", HlslResourceArgumentKind.Unsupported)]
        [InlineData("SamplerState<>", HlslResourceArgumentKind.Unsupported)]
        [InlineData("Texture2D<float4>>", HlslResourceArgumentKind.Recovered)]
        [InlineData("Texture2D<float4@>", HlslResourceArgumentKind.Recovered)]
        [InlineData("Texture2D<float4(>", HlslResourceArgumentKind.Recovered)]
        [InlineData("Texture2D<float4)>", HlslResourceArgumentKind.Recovered)]
        [InlineData("SamplerState<float4>>", HlslResourceArgumentKind.Recovered)]
        public void WholeRetainedClauseTakesPrecedenceOverNumericPrefix(string spelling, HlslResourceArgumentKind kind)
        {
            var result = Bind(spelling + " value;");
            var metadata = Metadata(Assert.Single(result.Symbols, s => s.Name == "value").Type);
            Assert.Equal(kind, metadata.ArgumentKind);
            Assert.Null(metadata.NumericArgument);
            HlslToken[] actual = metadata.Syntax.Elements.OfType<HlslToken>().Skip(1).ToArray();
            Assert.Equal(actual.Length, metadata.GenericTokens.Count);
            for (int i = 0; i < actual.Length; i++) { Assert.Same(actual[i], metadata.GenericTokens[i]); }
            Assert.Equal(spelling, result.Parse.Lex.Source.Document.Text.Substring(metadata.Syntax.Span.Start, metadata.Syntax.Span.Length));
        }

        [Fact]
        public void NestedShiftCloseIsOneActualToken()
        {
            var result = Bind("Texture2D<vector<float,4>> value;");
            var metadata = Metadata(result.Symbols.Single().Type);
            HlslToken close = Assert.Single(metadata.GenericTokens, t => t.Text == ">>");
            Assert.Same(result.Parse.Lex.Tokens.Single(t => t.Text == ">>"), close);
            Assert.Equal(2, close.Span.Length);
            Assert.Equal(HlslResourceArgumentKind.Unsupported, metadata.ArgumentKind);
        }

        [Fact]
        public void MissingCloseInRetainedParameterIsRecovered()
        {
            var result = Bind("void f(Texture2D<float4;");
            var signature = Assert.Single(result.Symbols, s => s.Name == "f").FunctionSignature!;
            var metadata = Metadata(Assert.Single(signature.Parameters).Type);
            Assert.Equal(HlslResourceArgumentKind.Recovered, metadata.ArgumentKind);
            Assert.Null(metadata.NumericArgument);
            Assert.Contains(metadata.GenericTokens, t => t.IsMissing);
            Assert.False(signature.IsComplete);
        }

        [Fact]
        public void EveryDeclarationUsesActualTypeOwnerIncludingSharedCommaDeclarators()
        {
            var result = Bind("Texture2D<float1> global[2][3], secondary[4]; struct S { TextureCube<int2> field; }; " +
                "Texture2DArray<float4> f(in Texture2D<int> named, TextureCube<float2>) { SamplerState local; }");
            HlslNode[] nodes = Nodes(result.Parse.Root).ToArray();
            foreach (string name in new[] { "global", "field", "f", "named", "local" })
            {
                HlslSymbol symbol = Assert.Single(result.Symbols, s => s.Name == name);
                HlslNode owner = nodes.Single(n => (n.Kind == HlslNodeKind.Declaration || n.Kind == HlslNodeKind.Function ||
                    n.Kind == HlslNodeKind.Parameter) && n.Elements.OfType<HlslToken>().Any(t => t.Span.Equals(symbol.Declaration)));
                Assert.Same(owner.Elements.OfType<HlslNode>().Single(n => n.Kind == HlslNodeKind.Type), Metadata(symbol.Type).Syntax);
            }
            HlslType global = Assert.Single(result.Symbols, s => s.Name == "global").Type;
            HlslType secondary = Assert.Single(result.Symbols, s => s.Name == "secondary").Type;
            Assert.Equal("Texture2D[][]", global.Name);
            Assert.Equal(1, global.ArrayDimension!.Ordinal);
            Assert.Equal(3, global.ArrayDimension.ConstantExtent);
            Assert.Equal(0, global.ElementType!.ArrayDimension!.Ordinal);
            Assert.Equal(2, global.ElementType.ArrayDimension.ConstantExtent);
            Assert.Equal(4, secondary.ArrayDimension!.ConstantExtent);
            Assert.Null(global.ResourceSyntax);
            Assert.Same(Metadata(global).Syntax, Metadata(secondary).Syntax);
            Assert.NotSame(Resource(global), Resource(secondary));
            HlslSymbol function = Assert.Single(result.Symbols, s => s.Name == "f");
            var signature = function.FunctionSignature!;
            Assert.Same(function.Type, signature.ReturnType);
            Assert.False(signature.IsComplete);
            Assert.Equal(0, signature.Parameters[0].Ordinal);
            Assert.Same(signature.Parameters[0].Symbol!.Type, signature.Parameters[0].Type);
            Assert.Equal(new[] { "in" }, signature.Parameters[0].Modifiers);
            Assert.Equal(1, signature.Parameters[1].Ordinal);
            Assert.Null(signature.Parameters[1].Symbol);
            HlslNode unnamed = nodes.Single(n => n.Kind == HlslNodeKind.Parameter && !n.Elements.OfType<HlslToken>().Any());
            Assert.Same(unnamed.Elements.OfType<HlslNode>().Single(n => n.Kind == HlslNodeKind.Type), Metadata(signature.Parameters[1].Type).Syntax);
        }

        [Theory]
        [InlineData("Texture2D<float4> named")]
        [InlineData("Texture2D<float4>")]
        [InlineData("in Texture2D<float4> named")]
        [InlineData("in Texture2D<float4>")]
        public void ExplicitFloat4InputParameterAloneGainsCompleteness(string parameter)
        {
            var signature = Assert.Single(Bind("float f(" + parameter + ");").Symbols, s => s.Name == "f").FunctionSignature!;
            Assert.True(signature.IsComplete);
            Assert.NotNull(Metadata(Assert.Single(signature.Parameters).Type));
        }
        [Theory]
        [InlineData("float f(Texture2D<float3> x);")]
        [InlineData("float f(Texture2D<int4> x);")]
        [InlineData("float f(TextureCube<float4> x);")]
        [InlineData("float f(Texture2D<float4> x[2]);")]
        [InlineData("Texture2D<float4> f(Texture2D<float4> x);")]
        [InlineData("float f(out Texture2D<float4> x);")]
        [InlineData("float f(inout Texture2D<float4> x);")]
        [InlineData("float f(const Texture2D<float4> x);")]
        [InlineData("float f(uniform Texture2D<float4> x);")]
        [InlineData("float f(in in Texture2D<float4> x);")]
        [InlineData("float f(in out Texture2D<float4> x);")]
        [InlineData("float f(Texture2D<float4> x,);")]
        [InlineData("float f(Texture2D<float4> x = 0);")]
        [InlineData("float f(Texture2D<float4> x : register(t0));")]
        [InlineData("float f(Texture2D<float4> x")]
        [InlineData("float f(Texture2D<float4@> x);")]
        public void ResourceInputMigrationPreservesIndependentHeaderGuards(string source)
        { Assert.False(Assert.Single(Bind(source).Symbols, s => s.Name == "f").FunctionSignature!.IsComplete); }

        [Fact]
        public void ArrayParametersRemainIncompleteAndPlainSamplersRemainComplete()
        {
            var result = Bind("void arrays(Texture2D<float4> named[2], TextureCube [3]); void plain(SamplerState named, Texture2D);");
            var arrays = Assert.Single(result.Symbols, s => s.Name == "arrays").FunctionSignature!;
            Assert.False(arrays.IsComplete);
            Assert.All(arrays.Parameters, p => Assert.NotNull(Metadata(p.Type)));
            Assert.Null(arrays.Parameters[1].Symbol);
            Assert.True(Assert.Single(result.Symbols, s => s.Name == "plain").FunctionSignature!.IsComplete);
        }

        [Fact]
        public void MetadataDoesNotEnableResourceIndexOrMemberInferenceOrChangeTypeBindings()
        {
            var result = Bind("struct Alias { float x; }; Texture2D<Alias> aliases; Texture2D<float4> tex; void f() { tex[0]; tex.x; }");
            Assert.Equal(HlslResourceArgumentKind.Unsupported, Metadata(Assert.Single(result.Symbols, s => s.Name == "aliases").Type).ArgumentKind);
            Assert.All(result.ExpressionTypes.Where(e => e.Key.Kind == HlslNodeKind.IndexExpression || e.Key.Kind == HlslNodeKind.MemberExpression),
                e => Assert.Equal(HlslTypeKind.Unknown, e.Value.Kind));
            Assert.Single(Assert.Single(result.Bindings, b => b.Name == "Alias").Candidates);
            Assert.Empty(Assert.Single(result.Bindings, b => b.Name == "x").Candidates);
        }

        [Fact]
        public void ExistingCallAndArrayIndexPropagationRetainsResourceIdentityWithoutNumericElements()
        {
            var result = Bind("Texture2D<float4> make(); Texture2D<int2> values[2]; void f() { make(); values[0]; values[0][0]; }");
            HlslType returned = Assert.Single(result.Symbols, s => s.Name == "make").Type;
            Assert.Same(returned, result.ExpressionTypes.Single(e => e.Key.Kind == HlslNodeKind.CallExpression).Value);
            HlslType element = Resource(Assert.Single(result.Symbols, s => s.Name == "values").Type);
            Assert.Contains(result.ExpressionTypes, e => e.Key.Kind == HlslNodeKind.IndexExpression && ReferenceEquals(element, e.Value));
            Assert.Contains(result.ExpressionTypes, e => e.Key.Kind == HlslNodeKind.IndexExpression && e.Value.Kind == HlslTypeKind.Unknown);
            Assert.Null(element.ElementType);
        }

        [Theory]
        [InlineData("Texture1D")]
        [InlineData("Texture1DArray")]
        [InlineData("Texture2DMS")]
        [InlineData("Texture2DMSArray")]
        [InlineData("Texture3D")]
        [InlineData("TextureCubeArray")]
        [InlineData("RWTexture1D")]
        [InlineData("RWTexture1DArray")]
        [InlineData("RWTexture2D")]
        [InlineData("RWTexture2DArray")]
        [InlineData("RWTexture3D")]
        [InlineData("Buffer")]
        [InlineData("RWBuffer")]
        [InlineData("StructuredBuffer")]
        [InlineData("RWStructuredBuffer")]
        [InlineData("AppendStructuredBuffer")]
        [InlineData("ConsumeStructuredBuffer")]
        [InlineData("ByteAddressBuffer")]
        [InlineData("RWByteAddressBuffer")]
        [InlineData("SamplerComparisonState")]
        public void OtherRecognizedResourcesHaveNoMetadata(string family)
        {
            Assert.Null(Resource(Bind(family + "<float4> value;").Symbols.Single().Type).ResourceSyntax);
            Assert.Null(Resource(Bind(family + " value;").Symbols.Single().Type).ResourceSyntax);
        }

        [Fact]
        public void NoMetadataIsInventedForNonResourcesOrSourceFreeExpressionFallback()
        {
            var result = Bind("struct TextureCustom { float x; }; TextureCustom a; float b; void f() { Texture2D; }");
            Assert.All(result.Symbols, s => Assert.Null(s.Type.ResourceSyntax));
            var fallback = result.ExpressionTypes.Single(e => e.Key.Kind == HlslNodeKind.NameExpression).Value;
            Assert.Equal(HlslTypeKind.Resource, fallback.Kind);
            Assert.Null(fallback.ResourceSyntax);
            Assert.Null(fallback.ElementType);
        }

        [Fact]
        public void IndependentAnalysesAndSiblingOccurrencesDoNotShareSourceEvidence()
        {
            const string source = "Texture2D<float4> a; Texture2D<float4> b;";
            var first = Bind(source);
            var second = Bind(source);
            var a = Metadata(first.Symbols[0].Type);
            var b = Metadata(first.Symbols[1].Type);
            var other = Metadata(second.Symbols[0].Type);
            Assert.NotSame(a.Syntax, b.Syntax);
            Assert.NotSame(a.NameToken, b.NameToken);
            Assert.NotSame(a.NumericArgument!.Token, b.NumericArgument!.Token);
            Assert.NotSame(a.Syntax, other.Syntax);
            Assert.NotSame(a.NumericArgument.Token, other.NumericArgument!.Token);
            Assert.Equal(a.Syntax.Span, other.Syntax.Span);
        }

        [Fact]
        public void EmbeddedCoordinatesRemainAbsoluteUtf16InTheirOwningParse()
        {
            const string prefix = "// \U0001F600 host\nHLSLPROGRAM\n";
            const string content = "const Texture2D<float1> value;";
            var document = new TextSnapshot(prefix + content + "\nENDHLSL", 1);
            var source = new HlslSource(document, new TextSpan(prefix.Length, content.Length));
            var result = HlslBinder.Bind(HlslParser.Parse(source));
            var metadata = Metadata(result.Symbols.Single().Type);
            Assert.Same(document, result.Parse.Lex.Source.Document);
            Assert.Equal(prefix.Length, metadata.Syntax.Span.Start);
            Assert.Equal(prefix.Length + content.IndexOf("Texture2D", StringComparison.Ordinal), metadata.NameToken.Span.Start);
            Assert.Equal(prefix.Length + content.IndexOf("float1", StringComparison.Ordinal), metadata.NumericArgument!.Token.Span.Start);
            Assert.Equal("float1", document.Text.Substring(metadata.NumericArgument.Token.Span.Start, metadata.NumericArgument.Token.Span.Length));
            Assert.Same(Nodes(result.Parse.Root).Single(n => n.Kind == HlslNodeKind.Type), metadata.Syntax);
        }

        [Fact]
        public void LongRetainedClausesRemainUnsupportedAndCancellationIsHonored()
        {
            var parse = HlslParser.Parse(new TextSnapshot("Texture2D<" + string.Concat(Enumerable.Repeat("float4,", 10000)) + "int> value;", 1));
            Assert.Equal(HlslResourceArgumentKind.Unsupported, Metadata(HlslBinder.Bind(parse).Symbols.Single().Type).ArgumentKind);
            Assert.Throws<OperationCanceledException>(() => HlslBinder.Bind(parse, new CancellationToken(true)));
        }
    }
}
