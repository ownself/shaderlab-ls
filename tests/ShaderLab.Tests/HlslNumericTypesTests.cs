using System;
using ShaderLab.Semantics;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class HlslNumericTypesTests
    {
        [Theory]
        [InlineData(HlslNumericBase.Int, "int")]
        [InlineData(HlslNumericBase.Float, "float")]
        [InlineData(HlslNumericBase.Half, "half")]
        public void FiniteFactoryBuildsCanonicalScalarAndVectorShapes(HlslNumericBase numericBase, string name)
        {
            for (int count = 1; count <= 4; count++)
            {
                var type = HlslNumericTypes.Create(numericBase, count);
                Assert.Equal(count == 1 ? name : name + count, type.Name);
                Assert.Equal(count == 1 ? HlslTypeKind.Scalar : HlslTypeKind.Vector, type.Kind);
                if (count == 1) { Assert.Null(type.ElementType); }
                else { Assert.Equal(name, type.ElementType!.Name); Assert.Equal(HlslTypeKind.Scalar, type.ElementType.Kind); Assert.Null(type.ElementType.ElementType); }
                Assert.Empty(type.StructureCandidates);
            }
        }
        [Theory]
        [InlineData(-1, 1)]
        [InlineData(3, 1)]
        [InlineData(0, 0)]
        [InlineData(1, 5)]
        public void FiniteFactoryRejectsUnsupportedInputs(int numericBase, int count)
        { Assert.Throws<ArgumentOutOfRangeException>(() => HlslNumericTypes.Create((HlslNumericBase)numericBase, count)); }
    }
}
