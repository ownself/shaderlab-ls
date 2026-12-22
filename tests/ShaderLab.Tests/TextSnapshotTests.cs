using System;
using ShaderLab.Text;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class TextSnapshotTests
    {
        [Theory]
        [InlineData("", 1)]
        [InlineData("abc", 1)]
        [InlineData("a\n", 2)]
        [InlineData("a\r\n", 2)]
        [InlineData("a\r", 2)]
        [InlineData("\r\n\n\r", 4)]
        public void CountsLinesIncludingEmptyFinalLine(string text, int expected)
        {
            TextSnapshot snapshot = new TextSnapshot(text, 3);
            Assert.Equal(expected, snapshot.LineCount);
            Assert.Equal(text.Length, snapshot.Length);
            Assert.Equal(3, snapshot.Version);
        }

        [Fact]
        public void MixedTerminatorsHaveCorrectStartsAndContent()
        {
            TextSnapshot snapshot = new TextSnapshot("ab\r\n中\nc\rd", 1);
            int[] starts = { 0, 4, 6, 8 };
            string[] lines = { "ab", "中", "c", "d" };
            for (int line = 0; line < starts.Length; line++)
            {
                Assert.Equal(starts[line], snapshot.GetLineStart(line));
                Assert.Equal(lines[line], snapshot.GetText(snapshot.GetLineSpan(line)));
            }
        }

        [Theory]
        [InlineData(0, 0, 0)]
        [InlineData(1, 0, 1)]
        [InlineData(2, 0, 1)]
        [InlineData(3, 1, 0)]
        [InlineData(4, 1, 1)]
        public void CrLfOffsetsNormalizeAtContentEnd(int offset, int line, int character)
        {
            TextSnapshot snapshot = new TextSnapshot("a\r\nb", 1);
            Assert.Equal(new TextPosition(line, character), snapshot.GetPosition(offset));
        }

        [Theory]
        [InlineData("")]
        [InlineData("中文😀x")]
        [InlineData("\n\r\n\r")]
        [InlineData("ab\r\n中文😀\nend\r")]
        public void EveryValidPositionRoundTrips(string text)
        {
            TextSnapshot snapshot = new TextSnapshot(text, 0);
            for (int line = 0; line < snapshot.LineCount; line++)
            {
                for (int character = 0; character <= snapshot.GetLineSpan(line).Length; character++)
                {
                    TextPosition position = new TextPosition(line, character);
                    Assert.Equal(position, snapshot.GetPosition(snapshot.GetOffset(position)));
                }
            }
        }

        [Fact]
        public void CharactersCountUtf16CodeUnitsIncludingSurrogateInterior()
        {
            TextSnapshot snapshot = new TextSnapshot("中😀x", 0);
            Assert.Equal(4, snapshot.Length);
            Assert.Equal(3, snapshot.GetOffset(new TextPosition(0, 3)));
            Assert.Equal(new TextPosition(0, 2), snapshot.GetPosition(2));
            Assert.Equal("x", snapshot.GetText(new TextSpan(3, 1)));
        }

        [Fact]
        public void EmptyDocumentHasAnAddressableEof()
        {
            TextSnapshot snapshot = new TextSnapshot("", 0);
            Assert.Equal(new TextSpan(0, 0), snapshot.GetLineSpan(0));
            Assert.Equal(new TextPosition(0, 0), snapshot.GetPosition(0));
            Assert.Equal(0, snapshot.GetOffset(new TextPosition(0, 0)));
        }

        [Fact]
        public void InvalidInputsAreRejected()
        {
            Assert.Throws<ArgumentNullException>(() => new TextSnapshot(null!, 0));
            TextSnapshot snapshot = new TextSnapshot("ab\r\n", 0);
            Assert.Throws<ArgumentOutOfRangeException>(() => snapshot.GetLineStart(-1));
            Assert.Throws<ArgumentOutOfRangeException>(() => snapshot.GetLineSpan(2));
            Assert.Throws<ArgumentOutOfRangeException>(() => snapshot.GetPosition(-1));
            Assert.Throws<ArgumentOutOfRangeException>(() => snapshot.GetPosition(5));
            Assert.Throws<ArgumentOutOfRangeException>(() => snapshot.GetOffset(new TextPosition(0, 3)));
            Assert.Throws<ArgumentOutOfRangeException>(() => snapshot.GetOffset(new TextPosition(1, 1)));
            Assert.Throws<ArgumentOutOfRangeException>(() => snapshot.GetOffset(new TextPosition(2, 0)));
            Assert.Throws<ArgumentOutOfRangeException>(() => snapshot.GetText(new TextSpan(4, 1)));
            Assert.Throws<ArgumentOutOfRangeException>(() => snapshot.Replace(new TextSpan(5, 0), "", 1));
            Assert.Throws<ArgumentNullException>(() => snapshot.Replace(new TextSpan(0, 0), null!, 1));
            Assert.Throws<ArgumentException>(() => snapshot.Replace(new TextPosition(1, 0), new TextPosition(0, 0), "", 1));
        }

        [Theory]
        [InlineData("abc", 1, 1, "中文😀", "a中文😀c")]
        [InlineData("", 0, 0, "new", "new")]
        [InlineData("abc", 3, 0, "!", "abc!")]
        [InlineData("abc", 0, 3, "", "")]
        [InlineData("a\r\nb", 1, 1, "", "a\nb")]
        [InlineData("a\r\nb", 2, 1, "", "a\rb")]
        public void ReplacementCreatesANewSnapshot(string text, int start, int length, string replacement, string expected)
        {
            TextSnapshot original = new TextSnapshot(text, 10);
            TextSnapshot updated = original.Replace(new TextSpan(start, length), replacement, 11);
            Assert.Equal(text, original.Text);
            Assert.Equal(10, original.Version);
            Assert.Equal(expected, updated.Text);
            Assert.Equal(11, updated.Version);
            Assert.NotSame(original, updated);
        }

        [Fact]
        public void SequentialEditsUseTheUpdatedCoordinateSpace()
        {
            TextSnapshot original = new TextSnapshot("ab\r\n中文😀\nend", 1);
            TextSnapshot first = original.Replace(new TextPosition(0, 1), new TextPosition(1, 1), "X\nY", 2);
            Assert.Equal("aX\nY文😀\nend", first.Text);
            TextSnapshot second = first.Replace(new TextPosition(1, 1), new TextPosition(1, 4), "!\r\n", 2);
            Assert.Equal("aX\nY!\r\n\nend", second.Text);
            Assert.Equal(4, second.LineCount);
            Assert.Equal("end", second.GetText(second.GetLineSpan(3)));
            Assert.Equal("ab\r\n中文😀\nend", original.Text);
        }

        [Fact]
        public void DeterministicRandomEditsMatchStringOperationsAndRebuiltLines()
        {
            Random random = new Random(12345);
            string[] inserts = { "", "x", "\r", "\n", "\r\n", "中文", "😀" };
            string expected = "start\r\n😀";
            TextSnapshot snapshot = new TextSnapshot(expected, 0);
            for (int version = 1; version <= 300; version++)
            {
                int start = random.Next(expected.Length + 1);
                int length = random.Next(expected.Length - start + 1);
                string insert = inserts[random.Next(inserts.Length)];
                expected = expected.Remove(start, length).Insert(start, insert);
                snapshot = snapshot.Replace(new TextSpan(start, length), insert, version);
                Assert.Equal(expected, snapshot.Text);
                string[] lines = expected.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
                Assert.Equal(lines.Length, snapshot.LineCount);
                for (int line = 0; line < lines.Length; line++)
                {
                    Assert.Equal(lines[line], snapshot.GetText(snapshot.GetLineSpan(line)));
                }
            }
        }
    }
}
