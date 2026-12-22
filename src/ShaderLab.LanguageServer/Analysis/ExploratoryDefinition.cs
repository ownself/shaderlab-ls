using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using ShaderLab.LanguageServer.Protocol;
using ShaderLab.Syntax;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Text;
using ShaderLab.Workspaces;

namespace ShaderLab.LanguageServer.Analysis
{
    // Navigation evidence only. Never attach this result to semantic analysis or editing features.
    public sealed class DefinitionStatus
    {
        [System.Text.Json.Serialization.JsonIgnore]
        internal TextSpan? PhysicalUse { get; set; }
        [System.Text.Json.Serialization.JsonIgnore]
        internal List<string> PhysicalSwizzles { get; set; } = new();
        [System.Text.Json.Serialization.JsonIgnore]
        internal bool SwizzleQuery { get; set; }
        public string Mode { get; set; } = "Exploratory";
        public string Coverage { get; set; } = "Partial";
        public string Outcome { get; set; } = "NoDiscoveredCandidates";
        public string? SemanticStatus { get; set; }
        public string? ContextHostUri { get; set; }
        public string ContextSource { get; set; } = "QueryDocument";
        public List<string> ContextHostUris { get; set; } = new();
        public int CandidateCount { get; set; }
        public List<Location> Locations { get; set; } = new();
        public List<DefinitionCandidate> Candidates { get; set; } = new();
        public List<DefinitionSource> Sources { get; set; } = new();
        public List<DefinitionEdge> Edges { get; set; } = new();
        public List<DefinitionGap> Gaps { get; set; } = new();
        public List<DefinitionStatementEffect> StatementEffects { get; set; } = new();
        public List<DefinitionCandidate> MacroHeads { get; set; } = new();
        public DefinitionCounters Counters { get; set; } = new();
        public List<int> UseBranchPath { get; set; } = new();
        public string Interpretation { get; set; } = "Potential written declarations, not semantic bindings. Branch paths are syntactic alternatives, not evaluated truth. Written literal includes (including inactive alternatives) are explored. Macro and type candidates are potential written #define/type declarations, not actual expanded-use bindings or evaluated macro history. ShaderKeyword candidates select real multi_compile pragma names. AlternativeHeader functions do not establish shared-body ownership. OpenShaderHostLiteralGraph context is navigation-only potential consumer evidence, never current binding.";
    }
    public sealed class DefinitionStatementEffect
    {
        public Location Invocation { get; set; } = new();
        public Location Definition { get; set; } = new();
    }
    public sealed class DefinitionCandidate
    {
        public string Kind { get; set; } = "Function";
        public Location Location { get; set; } = new();
        public LspRange Header { get; set; } = new();
        public string Signature { get; set; } = "";
        public string Owner { get; set; } = "";
        public string OwnerKind { get; set; } = "CompilationUnit";
        public string SourceKind { get; set; } = "Physical";
        public int Source { get; set; }
        public List<int> BranchPath { get; set; } = new();
    }
    public sealed class DefinitionSource
    {
        public int Id { get; set; }
        public string Uri { get; set; } = "";
        public LspRange Range { get; set; } = new();
        public bool Root { get; set; }
        public int Functions { get; set; }
        public int ParserDiagnostics { get; set; }
        public List<DefinitionCondition> Conditions { get; set; } = new();
    }
    public sealed class DefinitionCondition
    {
        public int? BranchId { get; set; }
        public LspRange Site { get; set; } = new();
        public string Written { get; set; } = "";
    }
    // Shared source nodes + include-site edges encode provenance without enumerating diamond paths.
    public sealed class DefinitionEdge
    {
        public int From { get; set; }
        public int? To { get; set; }
        public LspRange Site { get; set; } = new();
        public string Written { get; set; } = "";
        public List<int> BranchPath { get; set; } = new();
    }
    public sealed class DefinitionGap
    {
        public string Kind { get; set; } = "";
        public int? Source { get; set; }
        public LspRange? Site { get; set; }
        public string Reason { get; set; } = "";
    }
    public sealed class DefinitionCounters
    {
        public int Files { get; set; }
        public long Characters { get; set; }
        public int PhysicalTokens { get; set; }
        public int Edges { get; set; }
        public int MaximumDepth { get; set; }
        public int Work { get; set; }
        public int OmittedGaps { get; set; }
    }
    public sealed class ExploratoryDefinitionResult
    {
        internal ExploratoryDefinitionResult(DefinitionStatus status, DependencySnapshot reads) { Status = status; Reads = reads; }
        public DefinitionStatus Status { get; }
        public DependencySnapshot Reads { get; }
        public List<Location> Locations => Status.Candidates.Select(c => c.Location)
            .DistinctBy(l => (l.Uri, l.Range.Start.Line, l.Range.Start.Character, l.Range.End.Line, l.Range.End.Character)).ToList();
    }
    public static class ExploratoryDefinition
    {
        public static ExploratoryDefinitionResult Query(DocumentAnalysis host, int offset, WorkspaceFileProvider provider, IncludeConfiguration configuration, CancellationToken token = default, Func<Action, IReadOnlyList<DocumentAnalysis>>? consumers = null)
            => QueryCore(host, offset, provider, configuration, token, 100000, 100000, 256, 32, 128, consumers);
        internal static ExploratoryDefinitionResult QueryMacroSpelling(DocumentAnalysis host, int offset, WorkspaceFileProvider provider, IncludeConfiguration configuration, CancellationToken token, Func<Action, IReadOnlyList<DocumentAnalysis>>? consumers = null)
            => QueryCore(host, offset, provider, configuration, token, 100000, 100000, 256, 32, 128, consumers, macroSpellingOnly: true);
        internal static ExploratoryDefinitionResult QueryPhysicalDeclarations(DocumentAnalysis host, int offset, WorkspaceFileProvider provider, IncludeConfiguration configuration, CancellationToken token)
            => QueryCore(host, offset, provider, configuration, token, 100000, 100000, 256, 32, 128, declarationsOnly: true);
        internal static ExploratoryDefinitionResult QueryCore(DocumentAnalysis host, int offset, WorkspaceFileProvider provider, IncludeConfiguration configuration,
            CancellationToken token, int maximumTokens, int maximumWork, int maximumEdges, int maximumDepth, int maximumCandidates, Func<Action, IReadOnlyList<DocumentAnalysis>>? consumers = null, bool declarationsOnly = false, bool macroSpellingOnly = false)
        {
            var status = new DefinitionStatus();
            var reads = new DependencySnapshot(provider, captureReadFailures: true);
            var counters = status.Counters;
            int conditionRecords = 0;
            MacroFunctionNavigation? macroStructure = null;
            ObservedStatementEffects? statementEffects = null;
            PhysicalDeclarationNavigation? declaration = null;
            var declarationSources = new List<(HlslParseResult Parse, int Id)>();
            bool incompatibleMacro = false;
            bool macroError = false;
            bool bufferStartSeen = false, bufferEndSeen = false, incompatibleBuffer = false;
            var visited = new Dictionary<string, int>(WorkspaceFileProvider.PathComparer);
            var pending = new Queue<(HlslSource Source, HlslParseResult? Parse, string Path, int Id, int Depth)>();
            var resolver = new IncludeResolver(provider);
            var segments = new Dictionary<(TextSnapshot Snapshot, int Start, int Length, string Path), int>();
            void Tick() { token.ThrowIfCancellationRequested(); if (++counters.Work > maximumWork) { throw new WorkspaceResourceLimitException("Extraction/query work limit (" + maximumWork + ")."); } }
            void Gap(string kind, string reason, int? source = null)
            {
                if (status.Gaps.Count < 128) { status.Gaps.Add(new DefinitionGap { Kind = kind, Reason = reason.Length > 1024 ? reason.Substring(0, 1024) : reason, Source = source }); }
                else
                {
                    counters.OmittedGaps++;
                    if (kind == "ResourceLimit") { status.Gaps[127] = new DefinitionGap { Kind = kind, Reason = reason, Source = source }; }
                }
            }
            int Add(HlslSource source, HlslParseResult? parse, string path, int depth, bool root)
            {
                Tick();
                var key = (source.Document, source.ContentSpan.Start, source.ContentSpan.Length, path);
                if (segments.TryGetValue(key, out int existing)) { return existing; }
                if (depth > maximumDepth) { throw new WorkspaceResourceLimitException("Include depth limit (" + maximumDepth + ")."); }
                if (source.ContentSpan.Length > HlslLexer.MaximumSourceLength) { throw new WorkspaceResourceLimitException("Per-source UTF-16 limit (4194304)."); }
                if (++counters.Files > 256 || (counters.Characters += source.ContentSpan.Length) > 16 * 1024 * 1024) { throw new WorkspaceResourceLimitException("Physical source snapshot limit."); }
                counters.MaximumDepth = Math.Max(counters.MaximumDepth, depth);
                int id = status.Sources.Count;
                segments.Add(key, id);
                status.Sources.Add(new DefinitionSource { Id = id, Uri = new Uri(path).AbsoluteUri, Range = LspRange.From(source.Document, source.ContentSpan), Root = root });
                pending.Enqueue((source, parse, path, id, depth)); return id;
            }
            void ChargeTokens(int count)
            {
                counters.PhysicalTokens += count;
                if (counters.PhysicalTokens > maximumTokens) { throw new WorkspaceResourceLimitException("Physical token limit (" + maximumTokens + ")."); }
            }
            bool directiveUse = false;
            HlslToken? WrittenUse(HlslParseResult parse)
            {
                foreach (var directive in parse.Lex.Directives)
                {
                    Tick(); if (!directive.Token.Span.Contains(offset)) { continue; }
                    var parts = PhysicalDirectiveIdentifiers.Tokens(parse.Lex.Source, directive, token, Tick, ChargeTokens);
                    var identifier = PhysicalDirectiveIdentifiers.Use(directive, parts, offset, Tick);
                    if (identifier != null) { directiveUse = true; }
                    return identifier;
                }
                var tokens = parse.Lex.Tokens;
                for (int i = 0; i < tokens.Count; i++)
                {
                    Tick(); var use = tokens[i];
                    if (!use.Span.Contains(offset) || use.Kind != HlslTokenKind.Identifier) { continue; }
                    int previousIndex = i - 1;
                    while (previousIndex >= 0 && tokens[previousIndex].Kind == HlslTokenKind.Directive) { Tick(); previousIndex--; }
                    string previous = previousIndex < 0 ? "" : tokens[previousIndex].Text;
                    // A directive is not an expression boundary. A physical statement
                    // terminator can separate uses across branches; a receiver cannot.
                    bool statementBoundary = previous == ";" || previous == "}";
                    if (previous == "." || previous == "->" || previous == "::" ||
                        previousIndex != i - 1 && previousIndex >= 0 && !statementBoundary &&
                        !(i > 0 && parse.Lex.Directives.Any(d => d.Token.Span.Equals(tokens[i - 1].Span) && d.Name == "else")) &&
                        !tokens[previousIndex].BranchPath.SequenceEqual(use.BranchPath)) { return null; }
                    string next = i + 1 < tokens.Count ? tokens[i + 1].Text : "";
                    if (macroSpellingOnly) { return use; }
                    // Calls, including recovered macro headers, and written type slots only.
                    if (next == "(" && tokens[i + 1].BranchPath.SequenceEqual(use.BranchPath) || IsTypeSlot(parse.Root, use)) { return use; }
                    if (i + 1 < tokens.Count && tokens[i + 1].Kind == HlslTokenKind.Identifier &&
                        (previous == "(" || previous == ",") && tokens[i + 1].BranchPath.SequenceEqual(use.BranchPath)) { return use; }
                    return null;
                }
                return null;
            }
            bool IsTypeSlot(HlslNode node, HlslToken use)
            {
                Tick();
                if (node.Kind == HlslNodeKind.Type && Tokens(node).Any(t => ReferenceEquals(t, use))) { return true; }
                foreach (var child in node.Elements.OfType<HlslNode>())
                { Tick(); if (child.Span.Contains(offset) && IsTypeSlot(child, use)) { return true; } }
                return false;
            }
            DefinitionCandidate? Candidate(HlslSource source, int id, TextSpan name, IReadOnlyList<int> branches, TextSpan header, string kind)
            {
                Tick();
                if (status.Candidates.Count >= maximumCandidates) { throw new WorkspaceResourceLimitException("Candidate limit (" + maximumCandidates + ")."); }
                if (header.Length > 4096) { Gap("UnsupportedHeader", "Written header exceeds bounded 4096-unit evidence allowance.", id); return null; }
                var candidate = new DefinitionCandidate {
                    SourceKind = kind == "Macro" ? "Define" : "Physical",
                    Kind = kind, Location = new Location { Uri = status.Sources[id].Uri, Range = LspRange.From(source.Document, name) },
                    Header = LspRange.From(source.Document, header), Signature = source.Document.Text.Substring(header.Start, header.Length),
                    Source = id, Owner = kind == "Macro" ? "physical preprocessing directive" : "physical compilation unit", BranchPath = branches.ToList()
                };
                status.Candidates.Add(candidate);
                return candidate;
            }
            IEnumerable<HlslToken> Tokens(HlslNode node)
            {
                foreach (var element in node.Elements)
                {
                    Tick();
                    if (element is HlslToken t) { yield return t; }
                    else if (element is HlslNode child) { foreach (var nested in Tokens(child)) { yield return nested; } }
                }
            }
            void ExtractMacro(HlslSource source, HlslDirective directive, int id, string query)
            {
                var text = source.Document.Text; int pos = directive.ArgumentsSpan.Start, end = directive.ArgumentsSpan.End;
                while (pos < end && char.IsWhiteSpace(text[pos])) { Tick(); pos++; }
                int start = pos;
                bool Start(char c) => char.IsAsciiLetter(c) || c == '_';
                bool Part(char c) => Start(c) || char.IsAsciiDigit(c);
                if (pos == end || !Start(text[pos])) { return; }
                while (pos < end && Part(text[pos])) { Tick(); pos++; }
                string name = text.Substring(start, pos - start);
                if (name != query) { return; }
                if (pos < end && text[pos] == '(')
                {
                    pos++; bool parameter = true; bool any = false;
                    var parameters = new HashSet<string>(StringComparer.Ordinal);
                    while (pos < end)
                    {
                        Tick();
                        if (char.IsWhiteSpace(text[pos])) { pos++; continue; }
                        if (text[pos] == ')' && (!parameter || !any)) { pos++; break; }
                        if (!parameter || !Start(text[pos])) { Gap("UnsupportedMacro", "Malformed physical macro parameters withheld.", id); return; }
                        int parameterStart = pos;
                        while (pos < end && Part(text[pos])) { Tick(); pos++; }
                        if (!parameters.Add(text.Substring(parameterStart, pos - parameterStart))) { Gap("UnsupportedMacro", "Duplicate physical macro parameter withheld.", id); return; }
                        any = true; parameter = false;
                        while (pos < end && char.IsWhiteSpace(text[pos])) { Tick(); pos++; }
                        if (pos < end && text[pos] == ',') { parameter = true; pos++; }
                    }
                    if (pos == end && text[pos - 1] != ')') { Gap("UnsupportedMacro", "Unclosed physical macro parameters withheld.", id); return; }
                }
                else if (pos < end && !char.IsWhiteSpace(text[pos]))
                { Gap("UnsupportedMacro", "Invalid physical macro name boundary withheld.", id); return; }
                Candidate(source, id, new TextSpan(start, name.Length), directive.Token.BranchPath, directive.Token.Span, "Macro");
            }
            bool Extract(HlslParseResult parse, int id, string name)
            {
                bool possibleAlternative = false;
                bool uncertainOwner = false;
                // Only independently established physical compilation-unit ownership is supported.
                // A function nested in unknown syntax, a block, or an aggregate is withheld.
                foreach (var element in parse.Root.Elements)
                {
                    Tick(); if (element is not HlslNode function) { continue; }
                    if (function.Kind == HlslNodeKind.Unknown)
                    {
                        Gap("UnsupportedSyntax", "Unparsed physical syntax may hide declarations.", id);
                        if (Tokens(function).Any(t => t.Text == "{" || t.Text == "}")) { uncertainOwner = true; }
                    }
                    if (function.Kind == HlslNodeKind.Declaration && !uncertainOwner && function.Elements.FirstOrDefault() is HlslNode declarationType && declarationType.Elements.FirstOrDefault() is HlslToken keyword && keyword.Text == "typedef")
                    {
                        var tokens = parse.Lex.Tokens; int low = 0, high = tokens.Count - 1;
                        while (low < high) { Tick(); int mid = (low + high) / 2; if (tokens[mid].Span.Start < keyword.Span.Start) { low = mid + 1; } else { high = mid; } }
                        if (low + 3 < tokens.Count)
                        {
                            var type = tokens[low + 1]; var alias = tokens[low + 2]; var semi = tokens[low + 3];
                            if ((type.Kind == HlslTokenKind.Identifier || type.Kind == HlslTokenKind.Keyword &&
                                (type.Text == "bool" || type.Text == "int" || type.Text == "uint" || type.Text == "half" || type.Text == "float" || type.Text == "double")) &&
                                alias.Kind == HlslTokenKind.Identifier && semi.Text == ";" &&
                                new[] { type, alias, semi }.All(t => { Tick(); return !t.IsMissing && t.BranchPath.SequenceEqual(keyword.BranchPath); }))
                            { if (alias.Text == name) { Candidate(parse.Lex.Source, id, alias.Span, alias.BranchPath, new TextSpan(keyword.Span.Start, semi.Span.End - keyword.Span.Start), "Type"); } }
                        }
                    }
                    if (function.Kind == HlslNodeKind.Struct && !uncertainOwner)
                    {
                        var words = new List<HlslToken>();
                        HlslToken? structOpen = null, structClose = null;
                        foreach (var part in function.Elements)
                        {
                            Tick(); if (part is not HlslToken word) { continue; }
                            words.Add(word);
                            if (word.Text == "{" && structOpen == null) { structOpen = word; }
                            if (word.Text == "}") { structClose = word; }
                        }
                        var typeName = words.Count > 1 ? words[1] : null;
                        var terminator = words.Count == 0 ? null : words[words.Count - 1];
                        if (typeName?.Kind == HlslTokenKind.Identifier && structOpen != null && structClose != null && terminator?.Text == ";" &&
                            !terminator.IsMissing && !structClose.IsMissing && words.Count > 2 && ReferenceEquals(words[2], structOpen) &&
                            new[] { words[0], structOpen, structClose, terminator }.All(t => { Tick(); return t.BranchPath.SequenceEqual(typeName.BranchPath); }))
                        {
                            if (typeName.Text == name) { Candidate(parse.Lex.Source, id, typeName.Span, typeName.BranchPath, new TextSpan(function.Span.Start, structOpen.Span.End - function.Span.Start), "Type"); }
                        }
                        else { Gap("UnsupportedHeader", "Incomplete or conditional-piece physical struct header/owner withheld.", id); }
                    }
                    if (function.Kind != HlslNodeKind.Function) { continue; }
                    if (uncertainOwner) { Gap("UncertainOwner", "Function follows an unknown physical delimiter owner.", id); continue; }
                    var body = function.Elements.OfType<HlslNode>().FirstOrDefault(n => n.Kind == HlslNodeKind.Block);
                    if (body != null && (body.Elements.FirstOrDefault() is not HlslToken opening || body.Elements.LastOrDefault() is not HlslToken closing || closing.IsMissing || closing.Text != "}" || !opening.BranchPath.SequenceEqual(closing.BranchPath)))
                    { uncertainOwner = true; Gap("UncertainOwner", "Incomplete physical function body owner.", id); continue; }
                    var headerElements = function.Elements.TakeWhile(e => !ReferenceEquals(e, body)).ToList();
                    var headerTokens = new List<HlslToken>();
                    foreach (var e in headerElements)
                    { Tick(); if (e is HlslToken t) { headerTokens.Add(t); } else if (e is HlslNode n) { headerTokens.AddRange(Tokens(n)); } }
                    var writtenName = function.Elements.OfType<HlslToken>().FirstOrDefault();
                    if (writtenName?.Kind == HlslTokenKind.Identifier && writtenName.Text == name) { possibleAlternative = true; }
                    if (writtenName == null || writtenName.Kind != HlslTokenKind.Identifier || writtenName.IsMissing) { Gap("UnsupportedHeader", "No exact written function identifier.", id); continue; }
                    if (headerTokens.Any(t => { Tick(); return t.IsMissing || t.Kind == HlslTokenKind.Directive || !t.BranchPath.SequenceEqual(writtenName.BranchPath); }) ||
                        !headerTokens.Any(t => t.Text == "(") || !headerTokens.Any(t => t.Text == ")") ||
                        body == null && headerTokens.LastOrDefault()?.Text != ";" ||
                        body != null && (body.Elements.FirstOrDefault() is not HlslToken brace || brace.IsMissing || !brace.BranchPath.SequenceEqual(writtenName.BranchPath)))
                    { Gap("UnsupportedHeader", "Incomplete or conditional-piece function header withheld.", id); continue; }
                    int end = body?.Span.Start ?? function.Span.End;
                    var header = new TextSpan(function.Span.Start, end - function.Span.Start);
                    if (parse.Diagnostics.Any(d => { Tick(); return d.Span.Start >= header.Start && d.Span.Start < header.End; }))
                    { Gap("UnsupportedHeader", "Parser diagnostic in function header.", id); continue; }
                    status.Sources[id].Functions++;
                    if (writtenName.Text != name) { continue; }
                    if (status.Candidates.Count >= maximumCandidates) { throw new WorkspaceResourceLimitException("Candidate limit (" + maximumCandidates + ")."); }
                    if (header.Length > 4096) { Gap("UnsupportedHeader", "Written signature exceeds bounded 4096-unit evidence allowance.", id); continue; }
                    status.Candidates.Add(new DefinitionCandidate
                    {
                        Location = new Location { Uri = status.Sources[id].Uri, Range = LspRange.From(parse.Lex.Source.Document, writtenName.Span) },
                        Header = LspRange.From(parse.Lex.Source.Document, header), Signature = parse.Lex.Source.Document.Text.Substring(header.Start, header.Length),
                        Source = id, Owner = "physical compilation unit", BranchPath = writtenName.BranchPath.ToList()
                    });
                }
                return possibleAlternative;
            }
            try
            {
                Tick();
                if (!Uri.TryCreate(host.Document.Uri, UriKind.Absolute, out var hostUri) || !hostUri.IsFile) { Gap("UnsupportedQuery", "A physical file URI is required."); return new(status, reads); }
                var parse = host.Hlsl ?? host.EmbeddedHlsl.FirstOrDefault(e => e.Program.ContentSpan.Contains(offset))?.Parse;
                var call = parse == null ? null : WrittenUse(parse);
                if (declarationsOnly && call != null) { return new(status, reads); }
                if (parse != null && call == null)
                {
                    declaration = PhysicalDeclarationNavigation.Find(parse, offset, Tick);
                    int rootOffset = declaration?.Root.Span.Start ?? offset;
                    macroStructure = MacroFunctionNavigation.Find(parse, rootOffset, Tick);
                    if (macroStructure != null && declaration != null && !declaration.Member && macroStructure.HasWrittenLocalName(declaration.Use.Text, rootOffset, Tick)) { declaration = null; }
                    if (macroStructure?.NeedsStatementEffects(rootOffset, Tick) == true) { statementEffects = new(Tick); }
                    if (declaration != null && macroStructure == null)
                    {
                        OwnedFunctionDefinition.QueryCore(host, rootOffset, token, maximumWork - counters.Work, true,
                            validatedUse: (semantics, use) => declaration.Validate(semantics, use, Tick), navigationWork: Tick);
                        if (counters.Work > maximumWork) { throw new WorkspaceResourceLimitException("Declaration proof work limit."); }
                        if (!declaration.Validated) { declaration = null; }
                    }
                }
                if (parse == null || call == null && macroStructure == null && declaration == null)
                { Gap("UnsupportedQuery", "Only an exact physical call, type-slot, or supported directive-reference identifier is supported. Macro-formed body parameter ownership is not established."); return new(status, reads); }
                string name = macroStructure?.Macro ?? call?.Text ?? declaration!.Use.Text;
                var containingDirective = parse.Lex.Directives.FirstOrDefault(d => { Tick(); return d.Token.Span.Contains(offset); });
                status.UseBranchPath = (containingDirective?.Token.BranchPath ?? call?.BranchPath ?? Array.Empty<int>()).ToList();
                if (host.Hlsl != null) { Add(host.Hlsl.Lex.Source, host.Hlsl, hostUri.LocalPath, 0, true); }
                else
                {
                    var plans = host.EntryPlans.Where(p => p.Program.ContentSpan.Contains(offset)).ToList();
                    // A shared include query has no selected Program. Explore only its
                    // own physical segment: never pool sibling Pass declarations.
                    var shared = host.EmbeddedHlsl.FirstOrDefault(e => e.Program.ContentSpan.Contains(offset));
                    var querySegments = plans.Count == 1 ? plans[0].Segments.ToList() :
                        shared != null && host.EntryPlans.Any(p => p.Segments.Contains(shared.Program)) ? new[] { shared.Program }.ToList() : null;
                    if (querySegments == null) { Gap("UnsupportedQuery", "An actual Program or shared include segment is required."); return new(status, reads); }
                    foreach (var segment in querySegments)
                    {
                        Tick(); var embedded = host.EmbeddedHlsl.First(e => ReferenceEquals(e.Program, segment));
                        Add(HlslSource.FromEmbedded(host.Source, segment), embedded.Parse, hostUri.LocalPath, 0, true);
                    }
                }
                visited[WorkspaceFileProvider.Normalize(hostUri.LocalPath)] = 0;
                var ownRoots = status.Sources.Where(s => s.Root).Select(s => s.Id).ToList();
                void Drain()
                {
                while (pending.Count != 0)
                {
                    Tick(); var item = pending.Dequeue();
                    HlslLexResult lex = item.Parse?.Lex ?? HlslLexer.Lex(item.Source, token, maximumTokens - counters.PhysicalTokens);
                    counters.PhysicalTokens += lex.Tokens.Count;
                    if (counters.PhysicalTokens > maximumTokens) { throw new WorkspaceResourceLimitException("Physical token limit (" + maximumTokens + ")."); }
                    var physical = item.Parse ?? HlslParser.Parse(lex, token);
                    status.Sources[item.Id].ParserDiagnostics = physical.Diagnostics.Count;
                    if (lex.Diagnostics.Any(d => d.Code == HlslDiagnosticCode.InvalidDirectiveNesting || d.Code == HlslDiagnosticCode.MissingEndif))
                    { Gap("InvalidConditions", "Invalid conditional structure: declarations withheld.", item.Id); if (macroStructure != null || declaration != null) { macroError = true; } }
                    else if (declaration != null) { declarationSources.Add((physical, item.Id)); }
                    else if (!macroSpellingOnly && !directiveUse && macroStructure == null)
                    {
                        bool possibleAlternative = Extract(physical, item.Id, name);
                        if (possibleAlternative) { AlternativeFunctionHeaders.Extract(physical, name, Tick, (written, header) =>
                        {
                            var candidate = Candidate(item.Source, item.Id, written.Span, written.BranchPath, header, "Function");
                            if (candidate == null) { return; }
                            candidate.OwnerKind = "AlternativeHeader";
                            candidate.Owner = "independent alternative header; shared-body ownership uncertain";
                        }); }
                    }
                    foreach (var directive in lex.Directives)
                    {
                        Tick();
                        if (declaration == null && macroStructure == null && directive.Name == "pragma" && directive.ArgumentsSpan.Length <= 4096)
                        {
                            var parts = PhysicalDirectiveIdentifiers.Tokens(item.Source, directive, token, Tick, ChargeTokens);
                            foreach (var keyword in PhysicalDirectiveIdentifiers.Keywords(directive, parts, Tick))
                            {
                                Tick(); if (keyword.Text != name) { continue; }
                                var candidate = Candidate(item.Source, item.Id, keyword.Span, directive.Token.BranchPath, directive.Token.Span, "ShaderKeyword");
                                if (candidate == null) { continue; }
                                candidate.SourceKind = "Pragma";
                                candidate.Owner = "physical multi_compile keyword directive";
                            }
                        }
                        if (directive.Name == "define")
                        {
                            int capturedHead = -1, capturedEnd = -1;
                            uint capturedHash = ObservedStatementEffects.HashStart;
                            if (declaration != null && declaration.Global)
                            {
                                var text = item.Source.Document.Text;
                                int head = directive.ArgumentsSpan.Start, limit = directive.ArgumentsSpan.End;
                                while (head < limit)
                                {
                                    Tick();
                                    if (char.IsWhiteSpace(text[head])) { head++; continue; }
                                    if (head + 1 < limit && text[head] == '/' && text[head + 1] == '*')
                                    {
                                        head += 2;
                                        while (head + 1 < limit && !(text[head] == '*' && text[head + 1] == '/')) { Tick(); head++; }
                                        head = Math.Min(limit, head + 2); continue;
                                    }
                                    break;
                                }
                                int nameEnd = head;
                                while (nameEnd < limit && (char.IsAsciiLetterOrDigit(text[nameEnd]) || text[nameEnd] == '_'))
                                { Tick(); if (statementEffects != null) { capturedHash = ObservedStatementEffects.HashStep(capturedHash, text[nameEnd]); } nameEnd++; }
                                bool Named(string expected)
                                {
                                    Tick(); if (nameEnd - head != expected.Length) { return false; }
                                    for (int p = 0; p < expected.Length; p++) { Tick(); if (text[head + p] != expected[p]) { return false; } }
                                    return true;
                                }
                                capturedHead = head; capturedEnd = nameEnd;
                                if (declaration.GlobalVector && Named(declaration.DeclarationName))
                                {
                                    Gap("PotentialMacroAlias", "Observed same-name macro may change this spelling's meaning. Locations are potential written global declarations, not compiler-effective bindings; the macro replacement is not expanded.", item.Id);
                                    status.Gaps[^1].Site = LspRange.From(item.Source.Document, directive.Token.Span);
                                }
                                bool startHead = Named("CBUFFER_START"), endHead = Named("CBUFFER_END");
                                if (startHead || endHead)
                                {
                                    if (startHead) { bufferStartSeen = true; } else { bufferEndSeen = true; }
                                    for (int p = directive.ArgumentsSpan.Start; p < limit; p++) { Tick(); }
                                    var parts = PhysicalDirectiveIdentifiers.Tokens(item.Source, directive, token, Tick, ChargeTokens);
                                    if (parts.Count == 0) { incompatibleBuffer = true; }
                                    foreach (var part in parts) { Tick(); foreach (char c in part.Text) { Tick(); } }
                                    if (parts.Count > 0 && parts[0].Text == "CBUFFER_START")
                                    {
                                        bufferStartSeen = true;
                                        bool validHead = parts.Count >= 4 && parts[0].Span.End == parts[1].Span.Start && parts[1].Text == "(" && parts[2].Kind == HlslTokenKind.Identifier && parts[3].Text == ")";
                                        bool brace = parts.Count == 7 && parts[4].Text == "cbuffer" && parts[5].Text == parts[2].Text && parts[6].Text == "{";
                                        if (!validHead || parts.Count != 4 && !brace) { incompatibleBuffer = true; }
                                    }
                                    else if (parts.Count > 0 && parts[0].Text == "CBUFFER_END")
                                    {
                                        bufferEndSeen = true;
                                        if (parts.Count != 1 && !(parts.Count == 3 && parts[1].Text == "}" && parts[2].Text == ";")) { incompatibleBuffer = true; }
                                    }
                                }
                            }
                            if (macroStructure != null)
                            {
                                int start = capturedHead >= 0 ? capturedHead : directive.ArgumentsSpan.Start, argumentEnd = directive.ArgumentsSpan.End;
                                var text = item.Source.Document.Text;
                                while (capturedHead < 0 && start < argumentEnd)
                                {
                                    Tick();
                                    if (char.IsWhiteSpace(text[start])) { start++; continue; }
                                    if (start + 1 < argumentEnd && text[start] == '/' && text[start + 1] == '*')
                                    {
                                        start += 2;
                                        while (start + 1 < argumentEnd && !(text[start] == '*' && text[start + 1] == '/')) { Tick(); start++; }
                                        start = Math.Min(argumentEnd, start + 2); continue;
                                    }
                                    break;
                                }
                                int finish = capturedEnd >= 0 ? capturedEnd : start;
                                uint headHash = capturedHead >= 0 ? capturedHash : ObservedStatementEffects.HashStart;
                                while (capturedEnd < 0 && finish < argumentEnd && (char.IsAsciiLetterOrDigit(text[finish]) || text[finish] == '_'))
                                { Tick(); if (statementEffects != null) { headHash = ObservedStatementEffects.HashStep(headHash, text[finish]); } finish++; }
                                if (statementEffects != null)
                                {
                                    statementEffects.Add(headHash, item.Source, directive, start, finish, item.Id);
                                }
                                bool matches = finish - start == name.Length;
                                if (matches) { for (int p = 0; p < name.Length; p++) { Tick(); if (text[start + p] != name[p]) { matches = false; break; } } }
                                if (matches)
                                {
                                    if (!MacroFunctionNavigation.Compatible(item.Source, directive, token, Tick, ChargeTokens)) { incompatibleMacro = true; }
                                    var candidate = Candidate(item.Source, item.Id, new TextSpan(start, name.Length), directive.Token.BranchPath, directive.Token.Span, "Macro");
                                    if (candidate == null) { incompatibleMacro = true; }
                                }
                            }
                            else if (declaration == null || declaration.Global && !declaration.SwizzleQuery) { ExtractMacro(item.Source, directive, item.Id, name); }
                        }
                        if (directive.Name == "if" || directive.Name == "ifdef" || directive.Name == "ifndef" || directive.Name == "elif" || directive.Name == "else" || directive.Name == "endif")
                        {
                            if (conditionRecords++ < 256)
                            {
                                string written = directive.Token.Text;
                                status.Sources[item.Id].Conditions.Add(new DefinitionCondition { BranchId = directive.BranchId, Site = LspRange.From(item.Source.Document, directive.Token.Span), Written = written.Length > 1024 ? written.Substring(0, 1024) : written });
                                if (written.Length > 1024) { Gap("ConditionTextTruncated", "Written condition evidence exceeds 1024 UTF-16 units; not evaluated.", item.Id); }
                            }
                            else if (conditionRecords == 257) { Gap("ConditionEvidenceLimit", "Only the first 256 written conditional directives are explained; branch paths remain unevaluated.", item.Id); }
                        }
                        if (directive.Name != "include" && directive.Name != "include_with_pragmas") { continue; }
                        if (++counters.Edges > maximumEdges) { throw new WorkspaceResourceLimitException("Include edge limit (" + maximumEdges + ")."); }
                        string argument = item.Source.Document.Text.Substring(directive.ArgumentsSpan.Start, directive.ArgumentsSpan.Length).Trim();
                        var edge = new DefinitionEdge { From = item.Id, Site = LspRange.From(item.Source.Document, directive.Token.Span), Written = argument, BranchPath = directive.Token.BranchPath.ToList() };
                        status.Edges.Add(edge);
                        bool angled = argument.StartsWith("<", StringComparison.Ordinal); char close = angled ? '>' : '"';
                        int end = argument.Length > 1 ? argument.IndexOf(close, 1) : -1;
                        if ((!angled && !argument.StartsWith("\"", StringComparison.Ordinal)) || end < 0)
                        { Gap("ComputedInclude", "Nonliteral include not expanded.", item.Id); continue; }
                        string tail = argument.Substring(end + 1).Trim();
                        if (tail.Length != 0 && !tail.StartsWith("//", StringComparison.Ordinal))
                        { Gap("UnsupportedInclude", "Trailing include tokens not interpreted.", item.Id); continue; }
                        var resolution = resolver.Resolve(item.Path, argument.Substring(1, end - 1), angled, configuration, reads, token);
                        if (resolution.FailureKind == IncludeFailureKind.ResourceLimit) { throw new WorkspaceResourceLimitException(resolution.Problem!); }
                        if (resolution.File == null) { Gap(resolution.FailureKind.ToString(), resolution.Problem ?? "Include unavailable.", item.Id); if (resolution.FailureKind == IncludeFailureKind.Error) { macroError = true; } continue; }
                        var file = resolution.File;
                        if (!visited.TryGetValue(file.Path, out int target))
                        {
                            target = Add(HlslSource.FromDocument(file.Snapshot), null, file.Path, item.Depth + 1, false);
                            visited.Add(file.Path, target);
                        }
                        edge.To = target;
                    }
                }
                }
                HashSet<int> Reachable(IEnumerable<int> roots)
                {
                    var adjacency = new Dictionary<int, List<int>>();
                    foreach (var edge in status.Edges)
                    {
                        Tick(); if (!edge.To.HasValue) { continue; }
                        if (!adjacency.TryGetValue(edge.From, out var targets)) { adjacency[edge.From] = targets = new List<int>(); }
                        targets.Add(edge.To.Value);
                    }
                    var found = new HashSet<int>(); var queue = new Queue<int>(roots);
                    while (queue.Count != 0)
                    {
                        Tick(); int next = queue.Dequeue(); if (!found.Add(next)) { continue; }
                        if (adjacency.TryGetValue(next, out var targets)) { foreach (var target in targets) { Tick(); queue.Enqueue(target); } }
                    }
                    return found;
                }
                void CompleteDeclarations()
                {
                    var writtenMacros = status.Candidates.Where(c => c.Kind == "Macro").ToList();
                    status.Candidates.Clear();
                    if (macroError || !declaration!.Validated) { status.MacroHeads.Clear(); status.Outcome = macroError ? "Error" : "UnsupportedPhysicalDeclaration"; return; }
                    if (declaration.LocalReceiverOrigin)
                    {
                        declaration.EmitReceiverOrigins(Tick, (written, header, kind) =>
                        {
                            var range = LspRange.From(host.Source, written.Span);
                            int id = status.Sources.First(s => { Tick(); return s.Root && s.Range.Start.Line <= range.Start.Line && s.Range.End.Line >= range.End.Line; }).Id;
                            var candidate = Candidate(parse.Lex.Source, id, written.Span, written.BranchPath, header, kind);
                            if (candidate != null) { candidate.Owner = "original physical local/parameter receiver declaration"; }
                        });
                    }
                    foreach (var item in declarationSources)
                    {
                        Tick();
                        if (declaration.LocalReceiverOrigin) { continue; }
                        void DeclarationGap(string kind, TextSpan span)
                        {
                            Gap(kind, "Observed written envelope/contents only; opaque macros may change layout or introduce declarations. Missing definitions may conceal incompatible alternatives; start/end history is not correlated or certified.", item.Id);
                            status.Gaps[status.Gaps.Count - 1].Site = LspRange.From(item.Parse.Lex.Source.Document, span);
                        }
                        void Emit(HlslToken written, TextSpan header, string kind)
                        {
                            var candidate = Candidate(item.Parse.Lex.Source, item.Id, written.Span, written.BranchPath, header, kind);
                            if (candidate != null) { candidate.Owner = "potential physical written buffer envelope; not compiler-effective ownership"; }
                        }
                        if (bufferStartSeen && bufferEndSeen && !incompatibleBuffer) { declaration.ExtractBuffers(item.Parse, Tick, DeclarationGap, Emit); }
                        else if (incompatibleBuffer) { Gap("IncompatiblePhysicalBufferShape", "Observed incompatible CBUFFER replacement; macro envelopes withheld.", item.Id); }
                        declaration.Extract(item.Parse, Tick, (kind, span) =>
                        {
                            Gap(kind, "Physical declaration or owner is outside the supported written shape.", item.Id);
                            status.Gaps[status.Gaps.Count - 1].Site = LspRange.From(item.Parse.Lex.Source.Document, span);
                        }, (written, header, kind) =>
                        {
                            var candidate = Candidate(item.Parse.Lex.Source, item.Id, written.Span, written.BranchPath, header, kind);
                            if (candidate != null) { candidate.Owner = kind == "Field" ? "physical declared receiver type" : "physical compilation unit"; }
                        });
                    }
                    if (declaration.Global && !declaration.SwizzleQuery && !macroError)
                    {
                        foreach (var macro in writtenMacros) { Tick(); status.Candidates.Add(macro); }
                    }
                    if (declaration.InvalidSwizzleType) { status.Candidates.Clear(); declaration.SwizzleDescriptions.Clear(); }
                    status.PhysicalUse = declaration.SwizzleQuery ? declaration.Swizzle!.Span : declaration.Use.Span;
                    status.SwizzleQuery = declaration.SwizzleQuery;
                    status.PhysicalSwizzles = declaration.SwizzleDescriptions;
                    status.CandidateCount = status.Candidates.Count;
                    status.Outcome = declaration.SwizzleQuery ? "PotentialPhysicalReceiverOrigin" : !declaration.Global ? "PotentialPhysicalStructField" : "PotentialPhysicalGlobal";
                    status.Interpretation = (writtenMacros.Count > 0 ? "Macro candidates are original written #define sites, not expanded-use bindings, active macro history or replacement values. " : "") + (declaration.SwizzleQuery ? "Explicit receiver-origin navigation for a valid vector selection: locations are original physical receiver declarations, never declarations of the selection itself. " : "") + "Potential original written declarations in the actual entry literal graph; not inferred types, compiler-effective binding or exhaustive macro history. Missing dependencies may conceal alternatives. CBUFFER envelopes use observed compatible replacement shapes only; opaque contents, uncorrelated definition history and dependency gaps prevent ownership certification. ShaderLab property origins are not modeled.";
                }
                Drain();
                if (macroStructure != null)
                {
                    status.MacroHeads.AddRange(status.Candidates); status.Candidates.Clear();
                    if (macroError) { status.MacroHeads.Clear(); status.Outcome = "Error"; token.ThrowIfCancellationRequested(); return new(status, reads); }
                    if (incompatibleMacro || status.MacroHeads.Count == 0)
                    {
                        status.StatementEffects.Clear(); status.Outcome = "UnsupportedMacroStructure";
                        Gap("UnsupportedMacroStructure", "Every observed same-name definition must preserve the same function-name and complete parameter argument exactly once.");
                        return new(status, reads);
                    }
                    var local = macroStructure.Bind(host, declaration?.Root.Span.Start ?? offset, token, maximumWork - counters.Work, Tick, span =>
                    {
                        Gap("OpaqueMacroBodySuffix", "Navigation uses only complete original statements before this opaque/recovered statement; the actual suffix is not bound or certified.");
                        status.Gaps[status.Gaps.Count - 1].Site = LspRange.From(host.Source, span);
                    }, declaration, statementEffects, ChargeTokens, (site, source, definition) =>
                    {
                        Tick();
                        if (status.StatementEffects.Count >= maximumCandidates) { throw new WorkspaceResourceLimitException("Statement evidence limit."); }
                        status.StatementEffects.Add(new DefinitionStatementEffect
                        {
                            Invocation = new Location { Uri = host.Document.Uri, Range = LspRange.From(host.Source, site) },
                            Definition = new Location { Uri = status.Sources[source].Uri, Range = LspRange.From(statementEffects!.Source(source), definition) }
                        });
                    }, site =>
                    {
                        Gap("UnmodeledPhysicalPrefixMacro", "Previously complete written prefix call is unmodeled; no scope neutrality, visibility guarantee or compiler binding is claimed.");
                        status.Gaps[^1].Site = LspRange.From(host.Source, site);
                    });
                    if (local == null && declaration?.Validated != true)
                    {
                        status.StatementEffects.Clear(); status.Outcome = "UnsupportedMacroStructure";
                        Gap("UnsupportedMacroStructure", "Written arguments/body do not establish a complete supported physical lexical structure within the remaining work bound.");
                        return new(status, reads);
                    }
                    if (declaration == null) { counters.Work += local?.Counters.Work ?? 0; }
                    if (counters.Work > maximumWork) { throw new WorkspaceResourceLimitException("Extraction/query work limit (" + maximumWork + ")."); }
                    if (declaration?.Validated == true) { CompleteDeclarations(); return new(status, reads); }
                    declaration = null;
                    status.Candidates.AddRange(local!.Candidates); status.Locations = local.Locations;
                    foreach (var candidate in status.Candidates)
                    { Tick(); candidate.Owner = "observed macro common structure"; candidate.OwnerKind = "PotentialMacroStructure";
                        candidate.Source = status.Sources.First(s => s.Root && s.Range.Start.Line <= candidate.Location.Range.Start.Line && s.Range.End.Line >= candidate.Location.Range.End.Line).Id; }
                    status.CandidateCount = status.Candidates.Count;
                    status.Outcome = local.Outcome == "PotentialMacroArgumentOrigin" ? "PotentialMacroArgumentOrigin" : statementEffects != null ? "PotentialMacroTailOrigin" : local.Outcome == "PhysicalDeclarationSelf" ? "PhysicalDeclarationSelf" : "ExploratoryPotentialMacroFunctionLocal";
                    status.SemanticStatus = "NotRequested";
                    if (statementEffects != null) { Gap("PotentialMacroTailOrigin", "Potential written declaration origins only: newly crossed statements have observed structural summaries; earlier complete physical prefix macro calls remain unmodeled. No whole-body visibility, ownership, type/execution proof or exhaustive compiler macro history."); }
                    status.Interpretation = (local.Outcome == "PotentialMacroArgumentOrigin" ? "Original bare invocation argument identifier lexical origins before that invocation, not proof of expanded use or actual macro history. " : "") + (local.Outcome == "PhysicalDeclarationSelf" ? "Original recognized local declaration name self-location, not an expression binding. " : "") + "Potential physical parameter/local navigation using common structure of all observed compatible written macro heads, not a selected signature. Dependency gaps may hide other overrides: no exhaustiveness, ownership certificate, compiler-effective history or actual macro-expanded binding is claimed. Scope is the finite written literal-include graph of the actual entry, not all project/configurations. Unknown external compiler macro history is not modeled. Strict references, rename and diagnostics are unchanged.";
                    return new(status, reads);
                }
                if (declaration != null) { CompleteDeclarations(); return new(status, reads); }
                if (status.Candidates.Count == 0 && host.Hlsl != null && consumers != null)
                {
                    var consumerHosts = consumers(Tick);
                    if (consumerHosts.Count > 8) { throw new WorkspaceResourceLimitException("Open consumer host limit (8)."); }
                    var qualified = new List<(DocumentAnalysis Host, HashSet<int> Sources)>();
                    foreach (var consumer in consumerHosts)
                    {
                        Tick();
                        if (!Uri.TryCreate(consumer.Document.Uri, UriKind.Absolute, out var consumerUri) || !consumerUri.IsFile) { continue; }
                        // Capture the actual open root in the same read set as its includes.
                        var captured = reads.Read(consumerUri.LocalPath, token);
                        if (captured == null || !ReferenceEquals(captured.Snapshot, consumer.Source)) { continue; }
                        var roots = new List<int>();
                        foreach (var embedded in consumer.EmbeddedHlsl)
                        {
                            Tick();
                            int id = Add(HlslSource.FromEmbedded(consumer.Source, embedded.Program), embedded.Parse, consumerUri.LocalPath, 0, false);
                            roots.Add(id);
                        }
                        Drain();
                        var reachable = Reachable(roots);
                        bool reachesQuery = false;
                        foreach (var id in reachable) { Tick(); if (ownRoots.Contains(id)) { reachesQuery = true; } }
                        if (reachesQuery) { qualified.Add((consumer, reachable)); }
                    }
                    foreach (var context in qualified) { Tick(); status.ContextHostUris.Add(context.Host.Document.Uri); }
                    if (qualified.Count > 1)
                    {
                        status.Candidates.Clear(); status.Outcome = "ContextAmbiguous";
                        Gap("ContextAmbiguous", "Multiple open shader hosts reach this physical header; candidates not pooled.");
                        return new(status, reads);
                    }
                    var permitted = qualified.Count == 1 ? qualified[0].Sources : Reachable(ownRoots);
                    status.Candidates.RemoveAll(c => { Tick(); return !permitted.Contains(c.Source); });
                    if (qualified.Count == 1)
                    {
                        status.ContextHostUri = qualified[0].Host.Document.Uri;
                        status.ContextSource = "OpenShaderHostLiteralGraph";
                    }
                }
                token.ThrowIfCancellationRequested(); status.CandidateCount = status.Candidates.Count;
                status.Outcome = status.CandidateCount > 0 ? "Candidates" : "NoDiscoveredCandidates";
            }
            catch (GuardedQueryBudgetException error)
            {
                status.StatementEffects.Clear(); status.Candidates.Clear(); status.MacroHeads.Clear(); status.Locations.Clear(); status.CandidateCount = 0; status.Outcome = "ResourceLimit"; Gap("ResourceLimit", error.Message);
            }
            catch (HlslTokenLimitException error)
            {
                counters.PhysicalTokens = maximumTokens;
                status.Candidates.Clear(); status.CandidateCount = 0; status.Outcome = "ResourceLimit"; Gap("ResourceLimit", error.Message);
            }
            catch (HlslConditionalDepthLimitException error)
            {
                status.Candidates.Clear(); status.CandidateCount = 0; status.Outcome = "ResourceLimit"; Gap("ResourceLimit", error.Message);
            }
            catch (WorkspaceResourceLimitException error)
            {
                status.Candidates.Clear(); status.CandidateCount = 0; status.Outcome = "ResourceLimit"; Gap("ResourceLimit", error.Message);
            }
            if (status.Outcome == "ResourceLimit") { status.StatementEffects.Clear(); status.Candidates.Clear(); status.CandidateCount = 0; status.MacroHeads.Clear(); status.Locations.Clear(); }
            token.ThrowIfCancellationRequested(); return new(status, reads);
        }
    }
}
