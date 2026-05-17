namespace ShaderlabVS;

/// <summary>
/// ShaderLab-specific utility methods: comment detection, whitespace handling, file type checks.
/// </summary>
internal static class Utilities
{
    /// <summary>
    /// Check if a line is a comment line (starts with // or /*, or ends with */).
    /// </summary>
    public static bool IsCommentLine(string lineText)
    {
        string checkText = lineText.Trim();
        return checkText.StartsWith("//")
            || checkText.StartsWith("/*")
            || checkText.EndsWith("*/");
    }

    /// <summary>
    /// Get the index of the first non-whitespace character, or -1 if all whitespace.
    /// </summary>
    public static int IndexOfNonWhitespaceCharacter(string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            if (!char.IsWhiteSpace(text[i]))
                return i;
        }
        return -1;
    }

    /// <summary>
    /// Check if a file is a CG or HLSL file (as opposed to a .shader wrapper).
    /// </summary>
    public static bool IsInCGOrHLSLFile(string filePath)
    {
        var lower = filePath.ToLower();
        return lower.EndsWith(".cg") || lower.EndsWith(".hlsl");
    }

    /// <summary>
    /// Replace all comment regions with spaces, preserving character positions.
    /// Single-line comments (//) → spaces from // to end of line.
    /// Block comments (/* */) → spaces for the entire block.
    /// </summary>
    public static string MaskCommentsPreserveLayout(string text)
    {
        var chars = text.ToCharArray();
        int i = 0;
        while (i < chars.Length)
        {
            // Block comments
            if (i + 1 < chars.Length && chars[i] == '/' && chars[i + 1] == '*')
            {
                int start = i;
                chars[i] = ' ';
                chars[i + 1] = ' ';
                i += 2;
                while (i + 1 < chars.Length && !(chars[i] == '*' && chars[i + 1] == '/'))
                {
                    if (chars[i] != '\n' && chars[i] != '\r')
                        chars[i] = ' ';
                    i++;
                }
                if (i + 1 < chars.Length)
                {
                    chars[i] = ' ';
                    chars[i + 1] = ' ';
                    i += 2;
                }
                continue;
            }
            // Single-line comments
            if (i + 1 < chars.Length && chars[i] == '/' && chars[i + 1] == '/')
            {
                chars[i] = ' ';
                chars[i + 1] = ' ';
                i += 2;
                while (i < chars.Length && chars[i] != '\n')
                {
                    if (chars[i] != '\r')
                        chars[i] = ' ';
                    i++;
                }
                continue;
            }
            i++;
        }
        return new string(chars);
    }

    /// <summary>
    /// Check if a given position in text is inside a block comment (/* */).
    /// </summary>
    public static bool IsInBlockComment(string text, int position)
    {
        bool inBlockComment = false;
        for (int i = 0; i < text.Length && i <= position; i++)
        {
            if (i + 1 < text.Length && text[i] == '/' && text[i + 1] == '*')
            {
                inBlockComment = true;
                i++;
            }
            else if (i + 1 < text.Length && text[i] == '*' && text[i + 1] == '/')
            {
                inBlockComment = false;
                i++;
            }
        }
        return inBlockComment;
    }
}