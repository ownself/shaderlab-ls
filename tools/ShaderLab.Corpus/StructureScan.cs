using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ShaderLab.Syntax;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Text;

namespace ShaderLab.Corpus;

// Discovery only: physical source, all conditional branches, no macro expansion or include loading.
internal static class StructureScan
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase) { ".shader", ".hlsl", ".cginc", ".compute", ".cg" };
    internal static int Run(string[] args)
    {
        int outputIndex = Array.IndexOf(args, "--output");
        if (outputIndex < 0 || outputIndex + 1 >= args.Length) { Console.Error.WriteLine("--structure --output <directory> <corpus-root> [...]"); return 2; }
        bool singleFile = args.Contains("--single-file", StringComparer.Ordinal);
        string output = Path.GetFullPath(args[outputIndex + 1]);
        string[] roots = args.Where((_, i) => i != outputIndex && i != outputIndex + 1).Where(a => a != "--structure" && a != "--single-file").Select(Path.GetFullPath).ToArray();
        if (roots.Length == 0 || roots.Any(r => singleFile ? !File.Exists(r) : !Directory.Exists(r))) { Console.Error.WriteLine("Missing corpus root."); return 2; }
        if (Directory.Exists(output)) { Console.Error.WriteLine("Output must be a new directory."); return 2; }
        Directory.CreateDirectory(output);
        using var manifest = new StreamWriter(Path.Combine(output, "manifest.jsonl"));
        using var probes = new StreamWriter(Path.Combine(output, "probes.jsonl"));
        using var findings = new StreamWriter(Path.Combine(output, "findings.jsonl"));
        using var audits = new StreamWriter(Path.Combine(output, "audits.jsonl"));
        DateTime started = DateTime.UtcNow;
        int files = 0, failed = 0;
        foreach (var root in roots.Select((path, index) => (path, index)))
        {
            // Never follow directory links into an unbounded workspace.
            var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
            foreach (string file in (singleFile ? new[] { root.path } : Directory.EnumerateFiles(root.path, "*", options)).Where(f => Extensions.Contains(Path.GetExtension(f))).OrderBy(f => f, StringComparer.Ordinal))
            {
                string path = root.index + "/" + (singleFile ? Path.GetFileName(file) : Path.GetRelativePath(root.path, file)).Replace('\\', '/');
                var watch = Stopwatch.StartNew();
                files++;
                try
                {
                    byte[] bytes = File.ReadAllBytes(file);
                    string hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
                    using var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, true);
                    var source = new TextSnapshot(reader.ReadToEnd(), 0);
                    Write(manifest, new { path, sha256 = hash, bytes = bytes.Length, utf16Length = source.Length, extension = Path.GetExtension(file).ToLowerInvariant() });
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                    var counts = new SortedDictionary<string, int>();
                    var diagnostics = new List<object>();
                    var regionOwners = new List<object>();
                    int regions = 0, candidates = 0, missing = 0;
                    void Finding(string category, int start, int length, string status = "exploratory") => Write(findings, new { path, sha256 = hash, category, start, length, status });
                    void AnalyzeHlsl(HlslSource input)
                    {
                        regions++;
                        var parsed = HlslParser.Parse(input, timeout.Token);
                        var nodes = Walk(parsed.Root).OfType<HlslNode>().ToArray();
                        foreach (var node in nodes) Count(counts, "hlsl." + node.Kind);
                        Validate(parsed.Root, input.ContentSpan, parsed.Lex.Tokens.Cast<SyntaxNode>().ToArray(), source);
                        Write(audits, new { path, sha256 = hash, audit = StructureAudit.Analyze(parsed, timeout.Token, (category, start, length, status) => Finding(category, start, length, status)) });
                        foreach (var d in parsed.Diagnostics) diagnostics.Add(new { language = "hlsl", code = d.Code.ToString(), start = d.Span.Start, length = d.Span.Length });
                        var tokens = parsed.Lex.Tokens.Where(t => t.Kind != HlslTokenKind.Directive && t.Kind != HlslTokenKind.EndOfFile).ToArray();
                        var functions = nodes.Where(n => n.Kind == HlslNodeKind.Function).ToArray();
                        for (int i = 1; i + 2 < tokens.Length; i++)
                        {
                            timeout.Token.ThrowIfCancellationRequested();
                            if (tokens[i].Kind != HlslTokenKind.Identifier || tokens[i + 1].Text != "(" || !(tokens[i - 1].Kind is HlslTokenKind.Identifier or HlslTokenKind.Keyword) || new[] { "return", "else", "case", "new" }.Contains(tokens[i - 1].Text)) continue;
                            int depth = 1, j = i + 2;
                            for (; j < tokens.Length && depth > 0; j++) { if (tokens[j].Text == "(") depth++; if (tokens[j].Text == ")") depth--; }
                            if (depth != 0) continue;
                            if (j < tokens.Length && tokens[j].Text == ":") { j++; while (j < tokens.Length && tokens[j].Text != "{" && tokens[j].Text != ";" && j < i + 200) j++; }
                            if (j >= tokens.Length || tokens[j].Text != "{") continue;
                            candidates++;
                            var function = functions.FirstOrDefault(f => f.Elements.OfType<HlslToken>().Any(t => t.Span.Start == tokens[i].Span.Start));
                            if (function == null) { missing++; Finding("function-shape-not-parsed", tokens[i].Span.Start, tokens[i].Span.Length); }
                            else if (!function.Elements.OfType<HlslNode>().Any(n => n.Kind == HlslNodeKind.Attribute) && function.Span.Start < tokens[i - 1].Span.Start && source.GetText(new TextSpan(function.Span.Start, tokens[i - 1].Span.Start - function.Span.Start)).Contains('\n'))
                                Finding("multiline-function-prefix", function.Span.Start, tokens[i].Span.End - function.Span.Start);
                        }
                        foreach (var n in nodes.Where(n => n.Kind == HlslNodeKind.Unknown)) Finding("hlsl-unknown", n.Span.Start, n.Span.Length);
                    }
                    if (Path.GetExtension(file).Equals(".shader", StringComparison.OrdinalIgnoreCase))
                    {
                        var parsed = ShaderLabParser.Parse(source, timeout.Token);
                        Validate(parsed.Root, new TextSpan(0, source.Length), parsed.Lex.Tokens.Cast<SyntaxNode>().ToArray(), source);
                        foreach (var node in Walk(parsed.Root).OfType<ShaderLabNode>())
                        {
                            Count(counts, "shaderlab." + node.Kind);
                            if (node is EmbeddedProgramNode embedded)
                            {
                                var owners = Walk(parsed.Root).OfType<ShaderLabNode>().Where(n => n.Kind == ShaderLabNodeKind.Pass && n.Span.Start <= embedded.Span.Start && n.Span.End >= embedded.Span.End).OrderByDescending(n => n.Span.Start).ToArray();
                                regionOwners.Add(new { regionStart = embedded.ContentSpan.Start, passStart = owners.FirstOrDefault()?.Span.Start, passEnd = owners.FirstOrDefault()?.Span.End });
                                if (!embedded.HasMatchingEnd) Finding("program-boundary", embedded.Span.Start, embedded.Span.Length, "confirmed-structural");
                                AnalyzeHlsl(HlslSource.FromEmbedded(source, embedded));
                            }
                        }
                        foreach (var d in parsed.Diagnostics) diagnostics.Add(new { language = "shaderlab", code = d.Code.ToString(), start = d.Span.Start, length = d.Span.Length });
                    }
                    else AnalyzeHlsl(HlslSource.FromDocument(source));
                    // Invalidated inputs must not retain a passing terminal outcome.
                    bool changed = hash != Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))).ToLowerInvariant();
                    if (changed) { failed++; Finding("input-changed-during-scan", 0, 0, "environment-failure"); }
                    Write(probes, new { path, sha256 = hash, status = changed ? "environment-failure" : "consistency-pass", elapsedMs = watch.ElapsedMilliseconds, regions, regionOwners, counts, diagnostics, functionCandidates = candidates, unmatchedCandidates = missing });
                }
                catch (Exception ex)
                {
                    failed++;
                    // Do not serialize exception messages: they may contain commercial source text.
                    Write(probes, new { path, status = ex is OperationCanceledException ? "timeout" : "failure", exception = ex.GetType().Name, elapsedMs = watch.ElapsedMilliseconds });
                    Write(findings, new { path, category = "scan-failure", exception = ex.GetType().Name, status = "needs-review" });
                }
            }
        }
        File.WriteAllText(Path.Combine(output, "run.json"), JsonSerializer.Serialize(new { schema = 2, tool = "ShaderLab.Corpus --structure", started, ended = DateTime.UtcNow, files, failed, rootAliases = roots.Select((_, i) => i.ToString()), configuration = "physical-source; all branches; no include loading; no macro expansion; reparse points skipped", perFileTimeoutSeconds = 10, timeoutContract = "cooperative parser cancellation; external process deadline required", semanticCorrectness = "not measured" }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"files={files} failed={failed} output={output}");
        return failed == 0 ? 0 : 1;
    }

    private static void Count(IDictionary<string, int> counts, string key) => counts[key] = counts.TryGetValue(key, out int n) ? n + 1 : 1;
    private static void Write(StreamWriter writer, object value) { writer.WriteLine(JsonSerializer.Serialize(value, Json)); writer.Flush(); }
    private static IEnumerable<SyntaxNode> Children(SyntaxNode node) => node switch { HlslNode h => h.Elements, ShaderLabNode s => s.Elements, _ => Array.Empty<SyntaxNode>() };
    private static IEnumerable<SyntaxNode> Walk(SyntaxNode root)
    {
        var stack = new Stack<SyntaxNode>(); stack.Push(root);
        while (stack.Count > 0) { var node = stack.Pop(); yield return node; foreach (var child in Children(node).Reverse()) stack.Push(child); }
    }
    private static void Validate(SyntaxNode root, TextSpan range, SyntaxNode[] expectedTokens, TextSnapshot source)
    {
        var actual = new List<SyntaxNode>();
        foreach (var node in Walk(root))
        {
            if (node.FullSpan.Start < range.Start || node.FullSpan.End > range.End || node.Span.Start < node.FullSpan.Start || node.Span.End > node.FullSpan.End) throw new InvalidDataException("range");
            foreach (var child in Children(node)) if (child.FullSpan.Start < node.FullSpan.Start || child.FullSpan.End > node.FullSpan.End) throw new InvalidDataException("parent range");
            if (node is SyntaxToken s && !s.IsMissing || node is HlslToken h && !h.IsMissing) actual.Add(node);
        }
        if (!actual.SequenceEqual(expectedTokens) || actual.Distinct(ReferenceEqualityComparer.Instance).Count() != actual.Count) throw new InvalidDataException("token identity");
        int offset = range.Start;
        var text = new StringBuilder();
        foreach (var token in actual)
        {
            if (token.FullSpan.Start != offset) throw new InvalidDataException("coverage");
            text.Append(token switch { SyntaxToken s => string.Concat(s.LeadingTrivia.Select(t => t.Text)) + s.Text, HlslToken h => string.Concat(h.LeadingTrivia.Select(t => t.Text)) + h.Text, _ => "" });
            offset = token.FullSpan.End;
        }
        if (offset != range.End || text.ToString() != source.GetText(range)) throw new InvalidDataException("reconstruction");
    }
}
