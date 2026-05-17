using OmniSharp.Extensions.LanguageServer.Protocol.Models;

namespace ShaderlabLS;

/// <summary>
/// In-memory representation of a single document buffer.
/// Stores full text and pre-parsed word tokens for fast lookup.
/// </summary>
public class Buffer
{
    private readonly string _text;
    private readonly HashSet<string> _tokens = new(StringComparer.Ordinal);

    public string GetText() => _text;
    public HashSet<string> Tokens() => _tokens;

    public Buffer(string text)
    {
        _text = text;
        SetWordsInDocuments(text);
    }

    /// <summary>
    /// Get the full line at the given position.
    /// </summary>
    public string? GetLine(Position position)
    {
        string[] lines = _text.Split('\n');
        if (position.Line < 0 || position.Line >= lines.Length)
            return null;
        return lines[position.Line];
    }

    /// <summary>
    /// Split the line at the cursor position into [before, after].
    /// Used by SignatureHelp to extract function name before the cursor.
    /// </summary>
    public List<string>? GetLineSplit(Position position)
    {
        string? line = GetLine(position);
        if (line == null) return null;

        int col = Math.Min(position.Character, line.Length);
        string front = line[..col];
        string back = line[col..];

        return new List<string> { front, back };
    }

    /// <summary>
    /// Get the word at the given cursor position.
    /// </summary>
    public string? GetWordAtPosition(Position position)
    {
        string[] lines = _text.Split('\n');

        int line = position.Line;
        int column = position.Character;

        if (line < 0 || line >= lines.Length)
            return null;

        string lineStr = lines[line];
        string[] words = Helpers.GetWords(lineStr);

        if (words.Length == 0)
            return null;

        int currentColumn = 0;
        string on = words[0];

        foreach (var word in words)
        {
            if (column <= currentColumn)
                break;

            currentColumn = lineStr.IndexOf(word, currentColumn, StringComparison.Ordinal);
            if (currentColumn < 0) break;
            currentColumn += word.Length;
            on = word;
        }

        return on.Trim();
    }

    /// <summary>
    /// Parse all non-comment words from the document and store in the token set.
    /// </summary>
    private void SetWordsInDocuments(string text)
    {
        using var reader = new StringReader(text);
        string? line;
        while ((line = reader.ReadLine()) != null)
        {
            if (ShaderlabVS.Utilities.IsCommentLine(line))
                continue;

            string[] words = Helpers.GetWords(line);
            foreach (var word in words)
            {
                _tokens.Add(word);
            }
        }
    }
}