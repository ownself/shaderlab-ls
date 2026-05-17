using System.Collections.Concurrent;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Range = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;

namespace ShaderlabLS;

/// <summary>
/// Thread-safe document buffer manager using ConcurrentDictionary + CAS updates.
/// All open documents are stored here and accessed by LSP Handlers.
/// </summary>
public class BufferService
{
    private readonly ConcurrentDictionary<DocumentUri, Buffer> _buffers = new();

    /// <summary>
    /// Add a new document buffer.
    /// </summary>
    public void Add(DocumentUri key, string text)
    {
        _buffers.TryAdd(key, new Buffer(text));
    }

    /// <summary>
    /// Remove a document buffer.
    /// </summary>
    public void Remove(DocumentUri key)
    {
        _buffers.TryRemove(key, out _);
    }

    /// <summary>
    /// Replace the entire document content (Full sync).
    /// </summary>
    public void ApplyFullChange(DocumentUri key, string text)
    {
        var buffer = _buffers[key];
        _buffers.TryUpdate(key, new Buffer(text), buffer);
    }

    /// <summary>
    /// Apply an incremental text edit at the given range (Incremental sync).
    /// </summary>
    public void ApplyIncrementalChange(DocumentUri key, Range range, string text)
    {
        var buffer = _buffers[key];
        var newText = Splice(buffer.GetText(), range, text);
        _buffers.TryUpdate(key, new Buffer(newText), buffer);
    }

    /// <summary>
    /// Get the full text of a document.
    /// </summary>
    public string GetText(DocumentUri key) => _buffers[key].GetText();

    /// <summary>
    /// Get a specific line from a document.
    /// </summary>
    public string? GetLine(DocumentUri key, Position position) => _buffers[key].GetLine(position);

    /// <summary>
    /// Split a line at the cursor position into [before, after].
    /// </summary>
    public List<string>? GetLineSplit(DocumentUri key, Position position) => _buffers[key].GetLineSplit(position);

    /// <summary>
    /// Get the word at a cursor position.
    /// </summary>
    public string? GetWordAtPosition(DocumentUri key, Position position) => _buffers[key].GetWordAtPosition(position);

    /// <summary>
    /// Get all words in the document as a set.
    /// </summary>
    public HashSet<string> Tokens(DocumentUri key) => _buffers[key].Tokens();

    /// <summary>
    /// Try to get a buffer; returns true if the document is open.
    /// </summary>
    public bool TryGetValue(DocumentUri key, out Buffer? buffer) => _buffers.TryGetValue(key, out buffer);

    #region Internal helpers

    private static int GetIndex(string buffer, Position position)
    {
        int index = 0;
        for (int i = 0; i < position.Line; i++)
        {
            int next = buffer.IndexOf('\n', index);
            if (next < 0) break;
            index = next + 1;
        }
        return index + position.Character;
    }

    private static string Splice(string buffer, Range range, string text)
    {
        int start = GetIndex(buffer, range.Start);
        int end = GetIndex(buffer, range.End);
        return buffer[..start] + text + buffer[end..];
    }

    #endregion
}