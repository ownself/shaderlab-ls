using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using ShaderLab.Syntax;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Text;

namespace ShaderLab.Corpus
{
    internal static class Program
    {
        private static int Main(string[] args)
        {
            if (args.Contains("--structure", StringComparer.Ordinal)) { return StructureScan.Run(args); }
            bool strict = args.Contains("--strict", StringComparer.Ordinal);
            bool hlsl = args.Contains("--hlsl", StringComparer.Ordinal);
            string[] roots = args.Where(arg => arg != "--strict" && arg != "--hlsl").ToArray();
            if (roots.Length == 0)
            {
                Console.Error.WriteLine("Usage: ShaderLab.Corpus [--strict] [--hlsl] <source-directory> [...]");
                return 2;
            }
            int failures = 0;
            foreach (string root in roots)
            {
                if (!Directory.Exists(root))
                {
                    Console.Error.WriteLine("Missing corpus directory: " + root);
                    return 2;
                }
                string[] files = hlsl ? Directory.GetFiles(root, "*", SearchOption.AllDirectories).Where(f => new[] { ".hlsl", ".cginc", ".cg", ".compute" }.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase)).ToArray() : Directory.GetFiles(root, "*.shader", SearchOption.AllDirectories);
                Array.Sort(files, StringComparer.Ordinal);
                int errors = 0;
                int warnings = 0;
                int clean = 0;
                foreach (string file in files)
                {
                    using CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                    if (hlsl)
                    {
                        HlslParseResult parsed = HlslParser.Parse(new TextSnapshot(File.ReadAllText(file), 0), timeout.Token);
                        ValidateHlsl(parsed);
                        if (parsed.Diagnostics.Count == 0) { clean++; }
                        else { Console.WriteLine(Path.GetRelativePath(root, file).Replace('\\', '/') + ": " + string.Join(", ", parsed.Diagnostics.GroupBy(d => d.Code).Select(g => g.Key + "=" + g.Count()))); }
                        errors += parsed.Diagnostics.Count;
                        continue;
                    }
                    ShaderLabParseResult result = ShaderLabParser.Parse(new TextSnapshot(File.ReadAllText(file), 0), timeout.Token);
                    Validate(result);
                    if (result.Diagnostics.Count == 0) { clean++; }
                    else
                    {
                        string summary = string.Join(", ", result.Diagnostics.GroupBy(d => d.Code).Select(group => group.Key + "=" + group.Count()));
                        Console.WriteLine(Path.GetRelativePath(root, file).Replace('\\', '/') + ": " + summary);
                    }
                    errors += result.Diagnostics.Count(d => d.Severity == DiagnosticSeverity.Error);
                    warnings += result.Diagnostics.Count(d => d.Severity == DiagnosticSeverity.Warning);
                }
                Console.WriteLine("SUMMARY files=" + files.Length + " clean=" + clean + " errors=" + errors + " warnings=" + warnings);
                if (files.Length == 0 || strict && (errors > 0 || warnings > 0)) { failures++; }
            }
            // Discovery mode reports unsupported grammar without claiming compilation validity.
            return failures == 0 ? 0 : 1;
        }

        private static void ValidateHlsl(HlslParseResult result)
        {
            List<HlslToken> tokens = new List<HlslToken>();
            Stack<SyntaxNode> stack = new Stack<SyntaxNode>(); stack.Push(result.Root);
            while (stack.Count > 0)
            {
                SyntaxNode node = stack.Pop();
                if (node.FullSpan.Start < 0 || node.FullSpan.End > result.Lex.Source.ContentSpan.End) { throw new InvalidDataException("Invalid HLSL range."); }
                if (node is HlslToken token) { if (!token.IsMissing) { tokens.Add(token); } }
                else { foreach (SyntaxNode child in ((HlslNode)node).Elements.Reverse()) { stack.Push(child); } }
            }
            if (!tokens.SequenceEqual(result.Lex.Tokens)) { throw new InvalidDataException("HLSL tree lost source tokens."); }
            string reconstructed = string.Concat(tokens.Select(t => string.Concat(t.LeadingTrivia.Select(v => v.Text)) + t.Text));
            if (reconstructed != result.Lex.Source.Document.GetText(result.Lex.Source.ContentSpan)) { throw new InvalidDataException("HLSL source coverage mismatch."); }
        }

        private static void Validate(ShaderLabParseResult result)
        {
            List<SyntaxToken> tokens = new List<SyntaxToken>();
            Stack<SyntaxNode> stack = new Stack<SyntaxNode>();
            stack.Push(result.Root);
            while (stack.Count > 0)
            {
                SyntaxNode node = stack.Pop();
                if (node.FullSpan.End > result.Lex.Source.Length) { throw new InvalidDataException("Invalid node range."); }
                if (node is SyntaxToken token)
                {
                    if (!token.IsMissing) { tokens.Add(token); }
                }
                else
                {
                    ShaderLabNode branch = (ShaderLabNode)node;
                    for (int index = branch.Elements.Count - 1; index >= 0; index--) { stack.Push(branch.Elements[index]); }
                }
            }
            if (!tokens.SequenceEqual(result.Lex.Tokens)) { throw new InvalidDataException("Tree lost or duplicated source tokens."); }
            int offset = 0;
            foreach (SyntaxToken token in tokens)
            {
                if (token.FullSpan.Start != offset) { throw new InvalidDataException("Non-contiguous source coverage."); }
                foreach (SyntaxTrivia trivia in token.LeadingTrivia)
                {
                    if (trivia.Span.Start != offset || result.Lex.Source.GetText(trivia.Span) != trivia.Text) { throw new InvalidDataException("Invalid trivia."); }
                    offset = trivia.Span.End;
                }
                if (token.Span.Start != offset || result.Lex.Source.GetText(token.Span) != token.Text) { throw new InvalidDataException("Invalid token."); }
                offset = token.Span.End;
            }
            if (offset != result.Lex.Source.Length) { throw new InvalidDataException("Incomplete source coverage."); }
        }
    }
}
