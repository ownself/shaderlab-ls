using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.LanguageServer.Protocol;
using ShaderLab.Text;
using ShaderLab.Workspaces;

namespace ShaderLab.LanguageServer.Features
{
    public static class WorkspaceSymbolProvider
    {
        private const int MaximumResults = 128;
        private const int MaximumScannedFiles = 512;
        private const int MaximumFileBytes = 512 * 1024;
        private const long BudgetMilliseconds = 250;

        public static List<SymbolInformation> Search(
            string query,
            IEnumerable<DocumentAnalysis> openDocuments,
            IEnumerable<WorkspaceFile> indexedFiles,
            string? workspaceRoot,
            CancellationToken cancellation = default)
        {
            cancellation.ThrowIfCancellationRequested();
            string trimmed = (query ?? "").Trim();
            var results = new List<SymbolInformation>();
            var visitedUris = new HashSet<string>(StringComparer.Ordinal);
            var clock = Stopwatch.StartNew();

            // 1. Search open documents using full cached DocumentSymbol hierarchy.
            foreach (var analysis in openDocuments)
            {
                cancellation.ThrowIfCancellationRequested();
                visitedUris.Add(analysis.Document.Uri);
                var symbols = DocumentSymbolProvider.Build(analysis);
                CollectFromDocumentSymbols(analysis.Document.Uri, symbols, null, trimmed, results);
                if (results.Count >= MaximumResults) { return results; }
            }

            // 2. Search tracked workspace index files (already in memory, zero extra disk I/O).
            int scanned = 0;
            foreach (var file in indexedFiles)
            {
                cancellation.ThrowIfCancellationRequested();
                if (results.Count >= MaximumResults || scanned >= MaximumScannedFiles || clock.ElapsedMilliseconds >= BudgetMilliseconds) { return results; }
                if (!visitedUris.Add(file.Uri)) { continue; }
                scanned++;
                ScanSnapshotLexical(file.Uri, file.Snapshot, trimmed, results, cancellation);
            }

            // 3. Fallback bounded workspace scan when workspaceRoot is known and budget remains.
            if (!string.IsNullOrEmpty(workspaceRoot) && Directory.Exists(workspaceRoot) &&
                results.Count < MaximumResults && scanned < MaximumScannedFiles && clock.ElapsedMilliseconds < BudgetMilliseconds)
            {
                var pendingDirs = new Stack<string>();
                pendingDirs.Push(workspaceRoot);
                while (pendingDirs.Count > 0 && results.Count < MaximumResults && scanned < MaximumScannedFiles && clock.ElapsedMilliseconds < BudgetMilliseconds)
                {
                    cancellation.ThrowIfCancellationRequested();
                    string dir = pendingDirs.Pop();
                    IEnumerable<string> entries;
                    try { entries = Directory.EnumerateFileSystemEntries(dir); }
                    catch (IOException) { continue; }
                    catch (UnauthorizedAccessException) { continue; }

                    foreach (string entry in entries)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        if (results.Count >= MaximumResults || scanned >= MaximumScannedFiles || clock.ElapsedMilliseconds >= BudgetMilliseconds) { break; }
                        if (Directory.Exists(entry))
                        {
                            string name = Path.GetFileName(entry);
                            if (name.Equals(".git", StringComparison.OrdinalIgnoreCase) ||
                                name.Equals("Library", StringComparison.OrdinalIgnoreCase) ||
                                name.Equals("Temp", StringComparison.OrdinalIgnoreCase) ||
                                name.Equals("Obj", StringComparison.OrdinalIgnoreCase) ||
                                name.Equals("Logs", StringComparison.OrdinalIgnoreCase) ||
                                name.Equals("node_modules", StringComparison.OrdinalIgnoreCase))
                            { continue; }
                            pendingDirs.Push(entry);
                            continue;
                        }
                        if (!IsShaderExtension(Path.GetExtension(entry))) { continue; }
                        string uri = new Uri(entry).AbsoluteUri;
                        if (!visitedUris.Add(uri)) { continue; }
                        try
                        {
                            var info = new FileInfo(entry);
                            if (!info.Exists || info.Length > MaximumFileBytes) { continue; }
                            string text = File.ReadAllText(entry);
                            scanned++;
                            ScanSnapshotLexical(uri, new TextSnapshot(text, 0), trimmed, results, cancellation);
                        }
                        catch (IOException) { }
                        catch (UnauthorizedAccessException) { }
                    }
                }
            }

            return results;
        }

        private static void CollectFromDocumentSymbols(string uri, IReadOnlyList<DocumentSymbol> symbols, string? container, string query, List<SymbolInformation> results)
        {
            foreach (var sym in symbols)
            {
                if (results.Count >= MaximumResults) { return; }
                if (Matches(sym.Name, query))
                {
                    results.Add(new SymbolInformation
                    {
                        Name = sym.Name,
                        Kind = sym.Kind,
                        ContainerName = container,
                        Location = new Location { Uri = uri, Range = sym.SelectionRange }
                    });
                }
                if (sym.Children.Count > 0)
                {
                    CollectFromDocumentSymbols(uri, sym.Children, sym.Name, query, results);
                }
            }
        }

        // Fast line-oriented scan for Shader "...", struct Name, cbuffer Name, and top-level function definitions.
        private static void ScanSnapshotLexical(string uri, TextSnapshot snapshot, string query, List<SymbolInformation> results, CancellationToken cancellation)
        {
            string text = snapshot.Text;
            int lineStart = 0;
            int lineNumber = 0;
            while (lineStart < text.Length && results.Count < MaximumResults)
            {
                cancellation.ThrowIfCancellationRequested();
                int nl = text.IndexOf('\n', lineStart);
                int lineEnd = nl < 0 ? text.Length : nl;
                int trimmedStart = lineStart;
                while (trimmedStart < lineEnd && (text[trimmedStart] == ' ' || text[trimmedStart] == '\t' || text[trimmedStart] == '\r')) { trimmedStart++; }
                int trimmedEnd = lineEnd;
                while (trimmedEnd > trimmedStart && (text[trimmedEnd - 1] == ' ' || text[trimmedEnd - 1] == '\t' || text[trimmedEnd - 1] == '\r')) { trimmedEnd--; }

                if (trimmedEnd > trimmedStart && text[trimmedStart] != '/' && text[trimmedStart] != '#')
                {
                    ReadOnlySpan<char> line = text.AsSpan(trimmedStart, trimmedEnd - trimmedStart);
                    if (line.StartsWith("Shader \"", StringComparison.Ordinal))
                    {
                        int closeQuote = line.Slice(8).IndexOf('"');
                        if (closeQuote > 0)
                        {
                            string shaderName = "Shader \"" + line.Slice(8, closeQuote).ToString() + "\"";
                            if (Matches(shaderName, query))
                            {
                                int col = trimmedStart - lineStart + 7;
                                results.Add(MakeInfo(shaderName, 5, uri, lineNumber, col, closeQuote + 2));
                            }
                        }
                    }
                    else if (line.StartsWith("struct ", StringComparison.Ordinal))
                    {
                        TryAddKeywordNamed(line, 7, 23, uri, lineNumber, trimmedStart - lineStart, query, results);
                    }
                    else if (line.StartsWith("cbuffer ", StringComparison.Ordinal))
                    {
                        TryAddKeywordNamed(line, 8, 3, uri, lineNumber, trimmedStart - lineStart, query, results);
                    }
                    else if (line.StartsWith("tbuffer ", StringComparison.Ordinal))
                    {
                        TryAddKeywordNamed(line, 8, 3, uri, lineNumber, trimmedStart - lineStart, query, results);
                    }
                    else if (trimmedStart == lineStart)
                    {
                        // Top-level unindented function definition candidate: "<type> <name>("
                        int paren = line.IndexOf('(');
                        if (paren > 2)
                        {
                            int nameEnd = paren;
                            while (nameEnd > 0 && char.IsWhiteSpace(line[nameEnd - 1])) { nameEnd--; }
                            int nameStart = nameEnd;
                            while (nameStart > 0 && IsIdentChar(line[nameStart - 1])) { nameStart--; }
                            if (nameStart > 0 && nameEnd > nameStart && char.IsWhiteSpace(line[nameStart - 1]) && !char.IsDigit(line[nameStart]))
                            {
                                string fnName = line.Slice(nameStart, nameEnd - nameStart).ToString();
                                if (fnName is not ("if" or "for" or "while" or "switch" or "return" or "else") && Matches(fnName, query))
                                {
                                    results.Add(MakeInfo(fnName, 12, uri, lineNumber, nameStart, nameEnd - nameStart));
                                }
                            }
                        }
                    }
                }
                if (nl < 0) { break; }
                lineStart = nl + 1;
                lineNumber++;
            }
        }

        private static void TryAddKeywordNamed(ReadOnlySpan<char> line, int offset, int kind, string uri, int lineNumber, int indent, string query, List<SymbolInformation> results)
        {
            while (offset < line.Length && char.IsWhiteSpace(line[offset])) { offset++; }
            int start = offset;
            while (offset < line.Length && IsIdentChar(line[offset])) { offset++; }
            if (offset <= start) { return; }
            string name = line.Slice(start, offset - start).ToString();
            if (Matches(name, query))
            {
                results.Add(MakeInfo(name, kind, uri, lineNumber, indent + start, offset - start));
            }
        }

        private static SymbolInformation MakeInfo(string name, int kind, string uri, int line, int col, int len) =>
            new SymbolInformation
            {
                Name = name,
                Kind = kind,
                Location = new Location
                {
                    Uri = uri,
                    Range = new LspRange
                    {
                        Start = new LspPosition { Line = line, Character = col },
                        End = new LspPosition { Line = line, Character = col + len }
                    }
                }
            };

        private static bool Matches(string candidate, string query)
        {
            if (query.Length == 0) { return true; }
            if (candidate.Contains(query, StringComparison.OrdinalIgnoreCase)) { return true; }
            // Fuzzy subsequence match (case-insensitive)
            int qi = 0;
            for (int ci = 0; ci < candidate.Length && qi < query.Length; ci++)
            {
                if (char.ToLowerInvariant(candidate[ci]) == char.ToLowerInvariant(query[qi])) { qi++; }
            }
            return qi == query.Length;
        }

        private static bool IsIdentChar(char c) => char.IsLetterOrDigit(c) || c == '_';

        private static bool IsShaderExtension(string ext) =>
            ext.Equals(".shader", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".hlsl", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".hlsli", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".cginc", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".cg", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".compute", StringComparison.OrdinalIgnoreCase);
    }
}
