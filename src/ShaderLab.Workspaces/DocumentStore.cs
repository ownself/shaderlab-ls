using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using ShaderLab.Text;

namespace ShaderLab.Workspaces
{
    public sealed class DocumentChange
    {
        public DocumentChange(string text, TextPosition? start = null, TextPosition? end = null)
        {
            Text = text ?? throw new ArgumentNullException(nameof(text));
            if (start.HasValue != end.HasValue)
            {
                throw new ArgumentException("Both range endpoints are required.");
            }

            Start = start;
            End = end;
        }

        public string Text { get; }
        public TextPosition? Start { get; }
        public TextPosition? End { get; }
    }

    /// <summary>Immutable analysis input; existence does not imply a client-open document.</summary>
    public class SourceDocument
    {
        internal SourceDocument(string uri, string languageId, TextSnapshot snapshot)
        {
            Uri = uri;
            LanguageId = languageId;
            Snapshot = snapshot;
        }

        public string Uri { get; }
        public string LanguageId { get; }
        public TextSnapshot Snapshot { get; }
    }

    public sealed class OpenDocument : SourceDocument
    {
        internal OpenDocument(string uri, string languageId, TextSnapshot snapshot) : base(uri, languageId, snapshot) { }
    }

    /// <summary>Serialized access by the protocol pump; captured documents are immutable.</summary>
    public sealed class DocumentStore
    {
        private readonly ConcurrentDictionary<string, OpenDocument> documents = new ConcurrentDictionary<string, OpenDocument>(StringComparer.Ordinal);
        public int Count { get { return documents.Count; } }

        public OpenDocument? Get(string uri)
        {
            return documents.TryGetValue(uri, out OpenDocument? document) ? document : null;
        }

        public void Open(string uri, string languageId, string text, int version)
        {
            ValidateUri(uri);
            ArgumentNullException.ThrowIfNull(languageId);
            if (documents.ContainsKey(uri))
            {
                throw new ArgumentException("Document is already open.");
            }

            if (!documents.TryAdd(uri, new OpenDocument(uri, languageId, new TextSnapshot(text, version))))
            {
                throw new ArgumentException("Document is already open.");
            }
        }

        public void Change(string uri, int version, IReadOnlyList<DocumentChange> changes)
        {
            OpenDocument document = Get(uri) ?? throw new ArgumentException("Document is not open.");
            if (version <= document.Snapshot.Version)
            {
                throw new ArgumentException("Document version must increase.");
            }

            ArgumentNullException.ThrowIfNull(changes);
            TextSnapshot snapshot = document.Snapshot;
            foreach (DocumentChange change in changes)
            {
                if (change.Start.HasValue)
                {
                    TextPosition start = Clamp(snapshot, change.Start.Value);
                    TextPosition end = Clamp(snapshot, change.End!.Value);
                    snapshot = snapshot.Replace(start, end, change.Text, version);
                }
                else
                {
                    snapshot = new TextSnapshot(change.Text, version);
                }
            }

            // Commit only after every change succeeds. Empty batches still advance the version.
            if (changes.Count == 0) { snapshot = new TextSnapshot(snapshot.Text, version); }
            documents[uri] = new OpenDocument(uri, document.LanguageId, snapshot);
        }

        public void Close(string uri)
        {
            if (!documents.TryRemove(uri, out _)) { throw new ArgumentException("Document is not open."); }
        }

        public bool IsCurrent(string uri, TextSnapshot snapshot)
        {
            return ReferenceEquals(Get(uri)?.Snapshot, snapshot);
        }

        public IReadOnlyList<OpenDocument> CaptureAll() { return new List<OpenDocument>(documents.Values); }

        public void Clear() { documents.Clear(); }

        private static TextPosition Clamp(TextSnapshot snapshot, TextPosition position)
        {
            // LSP characters beyond EOL resolve to EOL; invalid line numbers are rejected.
            return new TextPosition(position.Line, Math.Min(position.Character, snapshot.GetLineSpan(position.Line).Length));
        }

        private static void ValidateUri(string uri)
        {
            if (!System.Uri.TryCreate(uri, UriKind.Absolute, out _))
            {
                throw new ArgumentException("An absolute document URI is required.", nameof(uri));
            }
        }
    }
}
