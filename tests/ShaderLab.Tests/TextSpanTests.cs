using System;
using ShaderLab.Text;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class TextSpanTests
    {
        [Fact]
        public void ContainsUsesHalfOpenBounds()
        {
            TextSpan span = new TextSpan(2, 3);
            Assert.Equal(5, span.End);
            Assert.False(span.Contains(1));
            Assert.True(span.Contains(2));
            Assert.True(span.Contains(4));
            Assert.False(span.Contains(5));
        }

        [Fact]
        public void EmptySpanContainsNoPositions()
        {
            Assert.False(new TextSpan(2, 0).Contains(2));
            Assert.Equal(new TextSpan(0, 0), default(TextSpan));
        }

        [Theory]
        [InlineData(-1, 0)]
        [InlineData(0, -1)]
        [InlineData(int.MaxValue, 1)]
        public void InvalidBoundsAreRejected(int start, int length)
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new TextSpan(start, length));
        }

        [Fact]
        public void EqualSpansHaveValueEquality()
        {
            TextSpan first = new TextSpan(1, 2);
            TextSpan second = new TextSpan(1, 2);
            Assert.True(first.Equals((object)second));
            Assert.Equal(first.GetHashCode(), second.GetHashCode());
            Assert.NotEqual(first, new TextSpan(1, 3));
        }
    }
}
