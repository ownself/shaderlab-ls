using System;
using System.Collections.Generic;

namespace ShaderLab.Text
{
    /// <summary>
    /// Immutable source text with a version and an eagerly built line index.
    /// Offsets and characters count UTF-16 code units, not Unicode scalar values.
    /// </summary>
    public sealed class TextSnapshot
    {
        private readonly int[] lineStarts;

        public TextSnapshot(string text, int version)
        {
            if (text == null)
            {
                throw new ArgumentNullException(nameof(text));
            }

            Text = text;
            Version = version;
            lineStarts = BuildLineStarts(text);
        }

        public string Text { get; }
        public int Version { get; }
        public int Length { get { return Text.Length; } }
        public int LineCount { get { return lineStarts.Length; } }

        public int GetLineStart(int line)
        {
            ValidateLine(line);
            return lineStarts[line];
        }

        /// <summary>Gets the line content, excluding its CRLF, LF or CR terminator.</summary>
        public TextSpan GetLineSpan(int line)
        {
            ValidateLine(line);
            int start = lineStarts[line];
            int end = line + 1 < LineCount ? lineStarts[line + 1] : Length;

            if (end > start && Text[end - 1] == '\n')
            {
                end--;
                if (end > start && Text[end - 1] == '\r')
                {
                    end--;
                }
            }
            else if (end > start && Text[end - 1] == '\r')
            {
                end--;
            }

            return new TextSpan(start, end - start);
        }

        /// <summary>
        /// Converts a position to an offset. Characters beyond the line content are rejected;
        /// any protocol-specific clamping must be performed by the protocol adapter.
        /// </summary>
        public int GetOffset(TextPosition position)
        {
            TextSpan line = GetLineSpan(position.Line);
            if (position.Character > line.Length)
            {
                throw new ArgumentOutOfRangeException(nameof(position));
            }

            return line.Start + position.Character;
        }

        /// <summary>
        /// Converts an offset, including EOF, to a position. An offset between CR and LF
        /// is normalized to the preceding line's content end; this case is not bijective.
        /// </summary>
        public TextPosition GetPosition(int offset)
        {
            if (offset < 0 || offset > Length)
            {
                throw new ArgumentOutOfRangeException(nameof(offset));
            }

            int index = Array.BinarySearch(lineStarts, offset);
            int line = index >= 0 ? index : ~index - 1;
            int character = Math.Min(offset - lineStarts[line], GetLineSpan(line).Length);
            return new TextPosition(line, character);
        }

        public string GetText(TextSpan span)
        {
            ValidateSpan(span);
            return Text.Substring(span.Start, span.Length);
        }

        /// <summary>
        /// Replaces a half-open UTF-16 range. The original snapshot is unchanged.
        /// Versions are caller supplied: workspace synchronization owns version ordering.
        /// </summary>
        public TextSnapshot Replace(TextSpan span, string replacement, int version)
        {
            ValidateSpan(span);
            if (replacement == null)
            {
                throw new ArgumentNullException(nameof(replacement));
            }

            string updated = string.Concat(Text.AsSpan(0, span.Start), replacement.AsSpan(), Text.AsSpan(span.End));
            return new TextSnapshot(updated, version);
        }

        public TextSnapshot Replace(TextPosition start, TextPosition end, string replacement, int version)
        {
            int startOffset = GetOffset(start);
            int endOffset = GetOffset(end);
            if (endOffset < startOffset)
            {
                throw new ArgumentException("The end position must not precede the start position.", nameof(end));
            }

            return Replace(new TextSpan(startOffset, endOffset - startOffset), replacement, version);
        }

        private void ValidateLine(int line)
        {
            if (line < 0 || line >= LineCount)
            {
                throw new ArgumentOutOfRangeException(nameof(line));
            }
        }

        private void ValidateSpan(TextSpan span)
        {
            if (span.End > Length)
            {
                throw new ArgumentOutOfRangeException(nameof(span));
            }
        }

        private static int[] BuildLineStarts(string text)
        {
            List<int> starts = new List<int>();
            starts.Add(0);
            for (int index = 0; index < text.Length; index++)
            {
                if (text[index] == '\r')
                {
                    if (index + 1 < text.Length && text[index + 1] == '\n')
                    {
                        index++;
                    }

                    starts.Add(index + 1);
                }
                else if (text[index] == '\n')
                {
                    starts.Add(index + 1);
                }
            }

            return starts.ToArray();
        }
    }
}
