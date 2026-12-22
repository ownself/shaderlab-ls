using System;

namespace ShaderLab.Text
{
    /// <summary>A zero-based line and UTF-16 character position, independent of LSP DTOs.</summary>
    public readonly struct TextPosition : IEquatable<TextPosition>
    {
        public TextPosition(int line, int character)
        {
            if (line < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(line));
            }

            if (character < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(character));
            }

            Line = line;
            Character = character;
        }

        public int Line { get; }
        public int Character { get; }

        public bool Equals(TextPosition other)
        {
            return Line == other.Line && Character == other.Character;
        }

        public override bool Equals(object? obj)
        {
            return obj is TextPosition && Equals((TextPosition)obj);
        }

        public override int GetHashCode()
        {
            return HashCode.Combine(Line, Character);
        }

        public override string ToString()
        {
            return "(" + Line + ", " + Character + ")";
        }
    }
}
