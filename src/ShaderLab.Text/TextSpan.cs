using System;

namespace ShaderLab.Text
{
    /// <summary>A half-open range of UTF-16 code units in a source document.</summary>
    public readonly struct TextSpan : IEquatable<TextSpan>
    {
        public TextSpan(int start, int length)
        {
            if (start < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(start));
            }

            if (length < 0 || length > int.MaxValue - start)
            {
                throw new ArgumentOutOfRangeException(nameof(length));
            }

            Start = start;
            Length = length;
        }

        public int Start { get; }
        public int Length { get; }
        public int End { get { return Start + Length; } }

        public bool Contains(int position)
        {
            return position >= Start && position < End;
        }

        public bool Equals(TextSpan other)
        {
            return Start == other.Start && Length == other.Length;
        }

        public override bool Equals(object? obj)
        {
            return obj is TextSpan && Equals((TextSpan)obj);
        }

        public override int GetHashCode()
        {
            return HashCode.Combine(Start, Length);
        }

        public override string ToString()
        {
            return "[" + Start + ", " + End + ")";
        }
    }
}
