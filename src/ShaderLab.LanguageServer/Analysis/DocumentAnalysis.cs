using System;
using System.Collections.Generic;
using System.Threading;
using ShaderLab.Syntax;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Semantics;
using ShaderLab.Text;
using ShaderLab.Workspaces;

namespace ShaderLab.LanguageServer.Analysis
{
    /// <summary>Host analysis of one opened snapshot with per-capture environment attachments.</summary>
    public sealed class DocumentAnalysis
    {
        public DocumentAnalysis(SourceDocument document, CancellationToken token = default)
            : this(document, token, null, null) { }

        internal DocumentAnalysis(SourceDocument document, CancellationToken token, bool hostOnly)
            : this(document, token, null, null, hostOnly) { }

        internal DocumentAnalysis(SourceDocument document, CancellationToken token, Action<CancellationToken>? parsed, Action? bound, bool hostOnly = false)
        {
            Document = document;
            bool shaderlab = document.LanguageId.Equals("shaderlab", StringComparison.OrdinalIgnoreCase);
            bool hlsl = document.LanguageId.Equals("hlsl", StringComparison.OrdinalIgnoreCase);
            if (!shaderlab && !hlsl) { Limitation = "Unsupported document language."; }
            else if (Source.Length > ShaderLabParser.MaximumSourceLength)
            {
                Limitation = "Document exceeds the 4 Mi UTF-16 analysis budget.";
            }
            else if (hlsl)
            {
                Hlsl = ParseHlsl(HlslSource.FromDocument(Source), token);
                if (Hlsl != null)
                {
                    parsed?.Invoke(token);
                    HlslSemantics = HlslBinder.Bind(Hlsl, token);
                    bound?.Invoke();
                }
            }
            else
            {
                Parse = ShaderLabParser.Parse(Source, token);
                EntryPlans = HlslEntryPlan.Create(Parse.Root, token);
                List<EmbeddedHlslAnalysis> embedded = new List<EmbeddedHlslAnalysis>();
                if (!hostOnly) { CollectEmbedded(Parse.Root, embedded, token); }
                EmbeddedHlsl = embedded.AsReadOnly();
            }
        }
        internal DocumentAnalysis(SourceDocument document, HlslSemanticResult semantics)
        {
            Document = document;
            Hlsl = semantics.Parse;
            HlslSemantics = semantics;
        }
        private DocumentAnalysis(DocumentAnalysis original, GuardedDeclarations? guarded = null, ShaderLab.Preprocessing.PresenceConditions? conditions = null)
        {
            Document = original.Document; Parse = original.Parse; Hlsl = original.Hlsl;
            HlslSemantics = original.HlslSemantics; EntryPlans = original.EntryPlans;
            EmbeddedHlsl = original.EmbeddedHlsl; Limitation = original.Limitation;
            Guarded = guarded; GuardedConditions = conditions;
        }
        internal DocumentAnalysis GuardedView(GuardedDeclarations guarded, ShaderLab.Preprocessing.PresenceConditions conditions)
        { return new DocumentAnalysis(this, guarded, conditions); }
        // Only completed parser/binder results are shared. All attachment fields start empty.
        internal DocumentAnalysis CreateFreshView() { return new DocumentAnalysis(this); }
        public List<(TextSpan Entry, ComposedHlsl Analysis)> Composed { get; } = new List<(TextSpan, ComposedHlsl)>();
        public List<RoutedHlslEntry> RoutedEntries { get; } = new List<RoutedHlslEntry>();
        internal DocumentAnalysis CompatibilityView(IReadOnlyList<ComposedHlsl> compositions, TextSpan span)
        {
            var view = new DocumentAnalysis(this, null!, null!);
            foreach (var composition in compositions) { view.Composed.Add((span, composition)); }
            return view;
        }
        public List<(TextSpan Entry, GuardedDeclarations Analysis, ShaderLab.Preprocessing.PresenceConditions Conditions)> GuardedEntries { get; } = new List<(TextSpan, GuardedDeclarations, ShaderLab.Preprocessing.PresenceConditions)>();
        public GuardedDeclarations? Guarded { get; internal set; }
        public ShaderLab.Preprocessing.PresenceConditions? GuardedConditions { get; internal set; }
        internal DependencySnapshot? DependencySnapshot { get; set; }
        public SourceDocument Document { get; }
        public TextSnapshot Source { get { return Document.Snapshot; } }
        public ShaderLabParseResult? Parse { get; }
        public string? Limitation { get; private set; }
        public HlslParseResult? Hlsl { get; }
        public HlslSemanticResult? HlslSemantics { get; }
        public IReadOnlyList<HlslEntryPlan> EntryPlans { get; } = Array.Empty<HlslEntryPlan>();
        public IReadOnlyList<EmbeddedHlslAnalysis> EmbeddedHlsl { get; } = Array.Empty<EmbeddedHlslAnalysis>();

        private HlslParseResult? ParseHlsl(HlslSource source, CancellationToken token)
        {
            try { return HlslParser.Parse(source, token); }
            catch (ArgumentException) { Limitation = "HLSL analysis budget exceeded; ShaderLab analysis remains available."; return null; }
        }
        private void CollectEmbedded(ShaderLabNode node, List<EmbeddedHlslAnalysis> results, CancellationToken token)
        {
            if (node is EmbeddedProgramNode program)
            {
                if (program.Kind == ShaderLabNodeKind.GlslProgram || program.Kind == ShaderLabNodeKind.GlslInclude) { return; }
                HlslParseResult? parsed = ParseHlsl(HlslSource.FromEmbedded(Source, program), token);
                results.Add(new EmbeddedHlslAnalysis(program, parsed, parsed == null ? null : HlslBinder.Bind(parsed, token)));
                return;
            }
            foreach (SyntaxNode element in node.Elements)
            {
                if (element is ShaderLabNode child) { CollectEmbedded(child, results, token); }
            }
        }

        public IReadOnlyList<ShaderLabNode> PathAt(int offset)
        {
            List<ShaderLabNode> path = new List<ShaderLabNode>();
            if (Parse != null) { FindPath(Parse.Root, offset, path); }
            return path;
        }

        private static void FindPath(ShaderLabNode node, int offset, List<ShaderLabNode> path)
        {
            path.Add(node);
            foreach (SyntaxNode element in node.Elements)
            {
                if (element is ShaderLabNode child && child.Span.Start <= offset && offset < child.Span.End)
                {
                    FindPath(child, offset, path);
                    break;
                }
            }
        }
    }

    public sealed class EmbeddedHlslAnalysis
    {
        internal EmbeddedHlslAnalysis(EmbeddedProgramNode program, HlslParseResult? parse, HlslSemanticResult? semantics)
        { Program = program; Parse = parse; Semantics = semantics; }
        public EmbeddedProgramNode Program { get; }
        public HlslParseResult? Parse { get; }
        public HlslSemanticResult? Semantics { get; }
    }

    /// <summary>Owned by the serialized dispatch pump. Publication must still check snapshot identity.</summary>
    public sealed class DocumentAnalysisStore
    {
        private sealed class Entry
        {
            internal Entry(DocumentAnalysis hostBase, LinkedListNode<string> node) { HostBase = hostBase; Node = node; }
            internal LinkedListNode<string> Node { get; }
            // Never exposed for attachment mutation; at most one completed base per URI.
            internal DocumentAnalysis HostBase { get; }
            internal DocumentAnalysis? View { get; set; }
        }
        private readonly Dictionary<string, Entry> analyses = new Dictionary<string, Entry>(StringComparer.Ordinal);
        private readonly LinkedList<string> recency = new LinkedList<string>();
        private readonly int maximumEntries;
        private readonly long maximumHostUnits;
        internal int RetainedCount => analyses.Count;
        internal long RetainedHostUnits { get; private set; }
        // Optional metadata owners release their references; dependency registrations are not cache entries.
        internal Action<string>? Removed { get; set; }
        public DocumentAnalysisStore() : this(64, 16 * 1024 * 1024) { }
        internal DocumentAnalysisStore(int maximumEntries, long maximumHostUnits)
        {
            if (maximumEntries < 0) { throw new ArgumentOutOfRangeException(nameof(maximumEntries)); }
            if (maximumHostUnits < 0) { throw new ArgumentOutOfRangeException(nameof(maximumHostUnits)); }
            this.maximumEntries = maximumEntries; this.maximumHostUnits = maximumHostUnits;
        }
        internal bool Retains(DocumentAnalysis analysis)
        { return analyses.TryGetValue(analysis.Document.Uri, out Entry? entry) && ReferenceEquals(entry.View, analysis); }
        // Per-instance test milestone after real HLSL parsing, before binding.
        internal Action<CancellationToken>? HlslParsed { get; set; }
        // Per-instance completion milestone; cancellation must escape the production binder first.
        internal Action? HlslBound { get; set; }
        public DocumentAnalysis GetOrAnalyze(OpenDocument document, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            if (!analyses.TryGetValue(document.Uri, out Entry? entry) ||
                !ReferenceEquals(entry.HostBase.Document, document) ||
                !ReferenceEquals(entry.HostBase.Source, document.Snapshot) ||
                !string.Equals(entry.HostBase.Document.LanguageId, document.LanguageId, StringComparison.Ordinal))
            {
                // Never retain an incomplete parse/bind, including cancellation at a milestone.
                DocumentAnalysis hostBase = new DocumentAnalysis(document, token, HlslParsed, HlslBound);
                token.ThrowIfCancellationRequested();
                // Admission is a cache policy, never an analysis/semantic budget.
                Remove(document.Uri);
                if (maximumEntries == 0 || hostBase.Source.Length > maximumHostUnits)
                { return hostBase.CreateFreshView(); }
                while (analyses.Count >= maximumEntries || RetainedHostUnits > maximumHostUnits - hostBase.Source.Length)
                { Remove(recency.First!.Value); }
                entry = new Entry(hostBase, recency.AddLast(document.Uri));
                analyses[document.Uri] = entry;
                RetainedHostUnits += hostBase.Source.Length;
            }
            recency.Remove(entry.Node); recency.AddLast(entry.Node);
            return entry.View ??= entry.HostBase.CreateFreshView();
        }
        public void InvalidateAttachments(string uri)
        { if (analyses.TryGetValue(uri, out Entry? entry)) { entry.View = null; } }
        public void InvalidateAllAttachments()
        { foreach (Entry entry in analyses.Values) { entry.View = null; } }
        public void Remove(string uri)
        {
            if (!analyses.Remove(uri, out Entry? entry)) { return; }
            recency.Remove(entry.Node); RetainedHostUnits -= entry.HostBase.Source.Length;
            Removed?.Invoke(uri);
        }
        public void Clear()
        { while (recency.First != null) { Remove(recency.First.Value); } }
    }
}
