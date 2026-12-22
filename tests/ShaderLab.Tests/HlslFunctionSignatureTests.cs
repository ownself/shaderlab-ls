using System.Linq;
using System.Text;
using ShaderLab.Semantics;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Text;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class HlslFunctionSignatureTests
    {

        [Theory]
        [InlineData("float f(float values[2]);")]
        [InlineData("float f(in int values[2]) { return 1; }")]
        [InlineData("float f(float [2], in int [3]);")]
        public void PlainPositiveFixedInputArraysAreComplete(string source)
        {
            var function = Bind(source).Symbols.First(s => s.Kind == HlslSymbolKind.Function);
            Assert.True(function.FunctionSignature!.IsComplete);
            Assert.All(function.FunctionSignature.Parameters, p => Assert.Equal(HlslTypeKind.Array, p.Type.Kind));
            Assert.Contains("[2]", function.Signature);
        }
        [Theory]
        [InlineData("float f(out float x[2]);")]
        [InlineData("float f(inout int x[2]);")]
        [InlineData("float f(const float x[2]);")]
        [InlineData("float f(uniform float x[2]);")]
        [InlineData("float f(float<int> x[2]);")]
        [InlineData("float f(float x[2] = 1);")]
        [InlineData("float f(float x[2], int y = 1);")]
        [InlineData("float f(float x[2],);")]
        [InlineData("float<int> f(float x[2]);")]
        public void FixedArrayCompletenessPreservesIndependentHeaderChecks(string source)
        { Assert.False(Bind(source).Symbols.First(s => s.Kind == HlslSymbolKind.Function).FunctionSignature!.IsComplete); }
        private static HlslSemanticResult Bind(string source)
        { return HlslBinder.Bind(HlslParser.Parse(new TextSnapshot(source, 1))); }

        [Theory]
        [InlineData("float f();")]
        [InlineData("float f() { return 1; }")]
        public void PrototypesAndDefinitionsHaveEmptyStructuredSignatures(string source)
        {
            HlslSymbol function = Bind(source).Symbols.Single();
            HlslFunctionSignature signature = Assert.IsType<HlslFunctionSignature>(function.FunctionSignature);
            Assert.True(signature.IsComplete);
            Assert.Empty(signature.Parameters);
            Assert.Same(function.Type, signature.ReturnType);
            Assert.Equal("float f()", function.Signature);
        }

        [Theory]
        [InlineData("row_major", "column_major")]
        [InlineData("column_major", "row_major")]
        public void AllMatrixShapesRetainDeclaredReturnUnnamedInputAndLayout(string returnLayout, string parameterLayout)
        {
            for (int rows = 2; rows <= 4; rows++)
            for (int columns = 2; columns <= 4; columns++)
            {
                string name = "float" + rows + "x" + columns;
                var function = Bind(returnLayout + " " + name + " f(in " + parameterLayout + " " + name + ");").Symbols.Single();
                var signature = function.FunctionSignature!;
                Assert.True(signature.IsComplete);
                Assert.Equal(new[] { returnLayout }, signature.ReturnModifiers);
                Assert.Same(function.Type, signature.ReturnType);
                Assert.Equal(HlslTypeKind.Matrix, signature.ReturnType.Kind);
                Assert.Equal(name, signature.ReturnType.Name);
                var parameter = Assert.Single(signature.Parameters);
                Assert.Null(parameter.Symbol);
                Assert.Equal(new[] { "in", parameterLayout }, parameter.Modifiers);
                Assert.Equal(name, parameter.Type.Name);
                Assert.Equal("float", parameter.Type.ElementType!.Name);
            }
        }

        [Theory]
        [InlineData("float f(row_major column_major float2x3 x);")]
        [InlineData("float f(row_major row_major float2x3 x);")]
        [InlineData("row_major column_major float2x3 f();")]
        public void MatrixLayoutConflictsRemainIncomplete(string source)
        { Assert.False(Bind(source).Symbols.First().FunctionSignature!.IsComplete); }

        [Fact]
        public void ParametersRetainOrderIdentityResolvedTypesAndExplicitModifiers()
        {
            HlslSemanticResult result = Bind("struct S { float x; }; inline S f(in const S first, out float2 second, row_major float4x4 third) { return first; }");
            HlslSymbol function = result.Symbols.Single(s => s.Kind == HlslSymbolKind.Function);
            HlslFunctionSignature signature = function.FunctionSignature!;
            Assert.True(signature.IsComplete);
            Assert.Equal(new[] { "inline" }, signature.ReturnModifiers);
            Assert.Same(function.Type, signature.ReturnType);
            Assert.Equal(HlslTypeKind.Structure, signature.ReturnType.Kind);
            Assert.Equal(new[] { 0, 1, 2 }, signature.Parameters.Select(p => p.Ordinal));
            Assert.Equal(new[] { "first", "second", "third" }, signature.Parameters.Select(p => p.Symbol!.Name));
            Assert.Equal(new[] { "in", "const" }, signature.Parameters[0].Modifiers);
            Assert.Equal(new[] { "out" }, signature.Parameters[1].Modifiers);
            Assert.Equal(new[] { "row_major" }, signature.Parameters[2].Modifiers);
            foreach (HlslFunctionParameter parameter in signature.Parameters)
            {
                Assert.Same(result.Symbols.Single(s => s.Name == parameter.Symbol!.Name), parameter.Symbol);
                Assert.Same(parameter.Symbol!.Type, parameter.Type);
                Assert.Null(parameter.Symbol.FunctionSignature);
            }
            Assert.Equal(HlslTypeKind.Structure, signature.Parameters[0].Type.Kind);
        }

        [Fact]
        public void UnnamedPrototypeParametersDoNotInventSymbols()
        {
            HlslSemanticResult result = Bind("Missing f(float, out int named, Missing);");
            HlslFunctionSignature signature = result.Symbols.First().FunctionSignature!;
            Assert.True(signature.IsComplete);
            Assert.Equal(3, signature.Parameters.Count);
            Assert.Null(signature.Parameters[0].Symbol);
            Assert.Null(signature.Parameters[2].Symbol);
            Assert.Equal(HlslTypeKind.Unknown, signature.ReturnType.Kind);
            Assert.Equal(HlslTypeKind.Unknown, signature.Parameters[2].Type.Kind);
            Assert.Equal(2, result.Symbols.Count);
        }

        [Theory]
        [InlineData("float f(float values[]);")]
        [InlineData("float f(float values[2][3]);")]
        public void UnsupportedArraysRetainPartialRankButAreNeverComplete(string source)
        {
            HlslFunctionSignature signature = Bind(source).Symbols.First().FunctionSignature!;
            Assert.False(signature.IsComplete);
            Assert.Equal(HlslTypeKind.Array, signature.Parameters.Single().Type.Kind);
            Assert.Same(signature.Parameters[0].Symbol!.Type, signature.Parameters[0].Type);
            Assert.Equal(source.Contains("[3]") ? "float[][]" : "float[]", signature.Parameters[0].Type.Name);
        }

        [Theory]
        [InlineData("[2]", HlslArrayExtentKind.KnownConstant)]
        [InlineData("[]", HlslArrayExtentKind.Unsized)]
        [InlineData("[N+1]", HlslArrayExtentKind.NonConstant)]
        [InlineData("[0]", HlslArrayExtentKind.Unsupported)]
        [InlineData("[2@]", HlslArrayExtentKind.Recovered)]
        [InlineData("[2", HlslArrayExtentKind.Recovered)]
        public void EveryArrayExtentKindRetainsIdentityAndDisplayWithFiniteCompleteness(string suffix, HlslArrayExtentKind kind)
        {
            foreach (bool named in new[] { true, false })
            {
                string source = "float f(float " + (named ? "values" : "") + suffix + ");";
                HlslSymbol function = Bind(source).Symbols.First(s => s.Kind == HlslSymbolKind.Function);
                HlslFunctionSignature signature = function.FunctionSignature!;
                HlslFunctionParameter parameter = Assert.Single(signature.Parameters);
                Assert.Equal(kind == HlslArrayExtentKind.KnownConstant, signature.IsComplete);
                Assert.Equal("float[]", parameter.Type.Name);
                Assert.Equal(kind, parameter.Type.ArrayDimension!.ExtentKind);
                Assert.Equal(0, parameter.Type.ArrayDimension.Ordinal);
                if (named) { Assert.Same(parameter.Symbol!.Type, parameter.Type); }
                else { Assert.Null(parameter.Symbol); }
                Assert.Equal(source.Substring(0, source.Length - 1), function.Signature);
            }
        }

        [Theory]
        [InlineData("float f(float x,);")]
        [InlineData("float f(float x")]
        [InlineData("float f(,);")]
        [InlineData("float f(float x[2);")]
        [InlineData("float f(float x = 1);")]
        [InlineData("float f(Texture2D<float3> x);")]
        [InlineData("Texture2D<float4> f();")]
        [InlineData("float f(in out float x);")]
        [InlineData("float f(const const float x);")]
        [InlineData("float f(float x : register(c0));")]
        public void UnsupportedOrRecoveredHeadersNeverClaimComplete(string source)
        {
            HlslFunctionSignature signature = Bind(source).Symbols.First(s => s.Kind == HlslSymbolKind.Function).FunctionSignature!;
            Assert.False(signature.IsComplete);
        }

        [Fact]
        public void SemanticsRemainDisplayOnlyAndBodyRecoveryDoesNotInvalidateHeader()
        {
            HlslSymbol function = Bind("float4 f(float2 uv : TEXCOORD0) : SV_Target { return ; missing( ; }")
                .Symbols.First(s => s.Kind == HlslSymbolKind.Function);
            Assert.True(function.FunctionSignature!.IsComplete);
            Assert.Equal("float4 f(float2 uv : TEXCOORD0) : SV_Target", function.Signature);
        }

        [Fact]
        public void ManyPrototypesIgnoreManyOutsideHeaderDiagnosticsRegardlessOfDiagnosticOrder()
        {
            const int count = 2048;
            StringBuilder source = new StringBuilder();
            // Parser errors precede lexer errors in source, but lexer diagnostics are collected first.
            source.Append("float broken(float x = );\n");
            for (int i = 0; i < count; i++) { source.Append("float valid").Append(i).Append("(float x);\n"); }
            source.Append("float body() { return ; missing( ; }\n");
            for (int i = 0; i < count; i++) { source.Append("@;\n"); }
            HlslSemanticResult result = Bind(source.ToString());
            Assert.True(result.Parse.Diagnostics.Count >= count);
            Assert.Contains(result.Parse.Diagnostics.Zip(result.Parse.Diagnostics.Skip(1),
                (left, right) => left.Span.Start > right.Span.Start), descending => descending);
            HlslSymbol[] valid = result.Symbols.Where(s => s.Kind == HlslSymbolKind.Function && s.Name.StartsWith("valid")).ToArray();
            Assert.Equal(count, valid.Length);
            Assert.All(valid, function => Assert.True(function.FunctionSignature!.IsComplete));
            Assert.False(result.Symbols.Single(s => s.Name == "broken").FunctionSignature!.IsComplete);
            Assert.True(result.Symbols.Single(s => s.Name == "body").FunctionSignature!.IsComplete);
        }

        [Fact]
        public void MetadataDoesNotSelectOverloadsOrChangeCallTypes()
        {
            HlslSemanticResult result = Bind("float f(float x); int f(int x); float v; float g() { f(1); }");
            Assert.Equal(2, result.Bindings.Single(b => b.Name == "f").Candidates.Count);
            Assert.Null(result.Symbols.Single(s => s.Name == "v").FunctionSignature);
            HlslNode call = result.ExpressionTypes.Keys.Single(n => n.Kind == HlslNodeKind.CallExpression);
            Assert.Equal(HlslTypeKind.Unknown, result.ExpressionTypes[call].Kind);
        }
    }
}
