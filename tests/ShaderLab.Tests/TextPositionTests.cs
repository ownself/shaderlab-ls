using System;
using ShaderLab.Text;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class TextPositionTests
    {
        [Fact]
        public void PositionsHaveValueEquality()
        {
            TextPosition position = new TextPosition(1, 2);
            Assert.True(position.Equals((object)new TextPosition(1, 2)));
            Assert.Equal(position.GetHashCode(), new TextPosition(1, 2).GetHashCode());
            Assert.NotEqual(position, new TextPosition(2, 1));
            Assert.False(position.Equals(null));
            Assert.Equal(new TextPosition(0, 0), default(TextPosition));
        }

        [Theory]
        [InlineData(-1, 0)]
        [InlineData(0, -1)]
        public void NegativeCoordinatesAreRejected(int line, int character)
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new TextPosition(line, character));
        }
    }
}
