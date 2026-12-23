using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.LanguageServer.Features;
using ShaderLab.LanguageServer.Protocol;
using ShaderLab.Text;
using ShaderLab.Workspaces;

namespace ShaderLab.LanguageServer
{
    public sealed partial class LspServer
    {
        private readonly DocumentAnalysisStore analyses;
        internal Action<CancellationToken>? HlslParsed
        {
            get { return analyses.HlslParsed; }
            set { analyses.HlslParsed = value; }
        }
        internal Action? HlslBound
        {
            get { return analyses.HlslBound; }
            set { analyses.HlslBound = value; }
        }
        private IncludeConfiguration? includeConfiguration;
        private readonly Dictionary<string, EntryDependencies> dependencyCaptures = new Dictionary<string, EntryDependencies>(StringComparer.Ordinal);
        private readonly Dictionary<string, DocumentAnalysis> capturedAnalyses = new Dictionary<string, DocumentAnalysis>(StringComparer.Ordinal);
        private readonly Dictionary<string, (long ElapsedMs, int CapturedFiles)> captureMetrics = new Dictionary<string, (long, int)>(StringComparer.Ordinal);
        private readonly EntryDependencyStore entryDependencies = new EntryDependencyStore();

        // Wall-clock heuristic; tests asserting exact publication order override it so that
        // a slow machine cannot switch them to deferred, coalesced diagnostics.
        internal long DeferDiagnosticsAfterCaptureMs { get; set; } = 30;

        private bool ShouldDeferSelfDiagnostics(string uri)
        {
            if (includeConfiguration == null || ForeignUnityDocument(uri)) { return false; }
            if (captureMetrics.TryGetValue(uri, out var metrics) && (metrics.ElapsedMs >= DeferDiagnosticsAfterCaptureMs || metrics.CapturedFiles >= 4))
            {
                return true;
            }
            OpenDocument? doc = Documents.Get(uri);
            return doc != null && doc.Snapshot.Length >= 8192;
        }

        private bool HasCurrentCapturedAnalysis(OpenDocument document, CancellationToken token)
        {
            if (includeConfiguration == null) { return false; }
            return dependencyCaptures.ContainsKey(document.Uri) &&
                capturedAnalyses.TryGetValue(document.Uri, out var cached) &&
                ReferenceEquals(cached.Document, document) &&
                entryDependencies.IsCurrent(document.Uri, includeConfiguration, token);
        }

        private DocumentAnalysis Analyze(OpenDocument document, CancellationToken token)
        {
            RefreshEnvironment(document.Uri, token);
            if (ForeignUnityDocument(document.Uri)) { analyses.InvalidateAttachments(document.Uri); return analyses.GetOrAnalyze(document, token); }
            if (includeConfiguration != null && !entryDependencies.IsCurrent(document.Uri, includeConfiguration, token))
            { analyses.InvalidateAttachments(document.Uri); dependencyCaptures.Remove(document.Uri); capturedAnalyses.Remove(document.Uri); }
            DocumentAnalysis analysis = analyses.GetOrAnalyze(document, token);
            if (includeConfiguration != null && (!dependencyCaptures.ContainsKey(document.Uri) || !ReferenceEquals(capturedAnalyses.GetValueOrDefault(document.Uri), analysis)))
            {
                EntryDependencies? previousCapture = dependencyCaptures.GetValueOrDefault(document.Uri);
                EntryDependencies capture;
                long startTimestamp = Stopwatch.GetTimestamp();
                try { capture = EntryDependencies.Capture(analysis, new WorkspaceFileProvider(Documents), includeConfiguration, token, previousCapture, deferUnsupportedCompatibility: ShouldDeferSelfDiagnostics(document.Uri)); }
                catch
                {
                    // Capture mutates per-entry attachments. Never retry against a partially
                    // populated cached analysis after cancellation or construction failure.
                    analyses.InvalidateAttachments(document.Uri); dependencyCaptures.Remove(document.Uri); capturedAnalyses.Remove(document.Uri);
                    throw;
                }
                long elapsedMs = (long)Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds;
                captureMetrics[document.Uri] = (elapsedMs, capture.Snapshot.Paths.Count);
                analysis.DependencySnapshot = capture.Snapshot;
                // Uncached results are complete for this request, but must not be retained by metadata.
                if (analyses.Retains(analysis))
                {
                    dependencyCaptures[document.Uri] = capture;
                    capturedAnalyses[document.Uri] = analysis;
                }
                if (capture.Limitations.Count != 0)
                {
                    string message = "Incomplete preprocessing for " + document.Uri + ": " + string.Join("; ", System.Linq.Enumerable.Take(System.Linq.Enumerable.Distinct(capture.Limitations), 8));
                    WriteLog(message.Length > 2048 ? message.Substring(0, 2048) : message);
                }
                entryDependencies.Register(document.Uri, capture.Snapshot, includeConfiguration);
            }
            return analysis;
        }
        private bool diagnosticsEnabled = true;
        private string logLevel = "warning";
        private int configurationGeneration;

        private Task<JsonElement> Symbols(JsonElement parameters, CancellationToken token)
        {
            DocumentAnalysis analysis = GetSingleFileAnalysis(parameters, token);
            return Task.FromResult(JsonSerializer.SerializeToElement(DocumentSymbolProvider.Build(analysis), LanguageJsonContext.Default.ListDocumentSymbol));
        }
        private Task<JsonElement> DocumentLinks(JsonElement parameters, CancellationToken token)
        {
            DocumentAnalysis analysis = GetSingleFileAnalysis(parameters, token);
            int generation = Volatile.Read(ref configurationGeneration);
            string? environment = environmentIdentity;
            var configuration = includeConfiguration;
            var provider = new WorkspaceFileProvider(Documents);
            var reads = new DependencySnapshot(provider, captureReadFailures: true);
            var links = ForeignUnityDocument(analysis.Document.Uri)
                ? new List<DocumentLink>()
                : DocumentLinkProvider.Build(analysis, provider, configuration, token, reads);
            token.ThrowIfCancellationRequested();
            connection.ValidateResponseAtCommit(() =>
            {
                RefreshEnvironment(analysis.Document.Uri, token);
                return generation == Volatile.Read(ref configurationGeneration) && environment == environmentIdentity &&
                    ReferenceEquals(configuration, includeConfiguration) && ReferenceEquals(analysis.Document, Documents.Get(analysis.Document.Uri)) &&
                    Documents.IsCurrent(analysis.Document.Uri, analysis.Source) && reads.IsCurrent(token);
            });
            return Task.FromResult(JsonSerializer.SerializeToElement(links, LanguageJsonContext.Default.ListDocumentLink));
        }
        private Task<JsonElement> FoldingRanges(JsonElement parameters, CancellationToken token)
        {
            DocumentAnalysis analysis = GetSingleFileAnalysis(parameters, token);
            var ranges = FoldingRangeProvider.Build(analysis, token);
            token.ThrowIfCancellationRequested();
            connection.ValidateResponseAtCommit(() =>
                ReferenceEquals(analysis.Document, Documents.Get(analysis.Document.Uri)) &&
                Documents.IsCurrent(analysis.Document.Uri, analysis.Source));
            return Task.FromResult(JsonSerializer.SerializeToElement(ranges, LanguageJsonContext.Default.ListFoldingRange));
        }
        private Task<JsonElement> DocumentHighlights(JsonElement parameters, CancellationToken token)
        {
            DocumentAnalysis analysis = GetSingleFileAnalysis(parameters, token);
            int offset = GetOffset(parameters, analysis.Source);
            var highlights = DocumentHighlightProvider.Build(analysis, offset, token);
            token.ThrowIfCancellationRequested();
            connection.ValidateResponseAtCommit(() =>
                ReferenceEquals(analysis.Document, Documents.Get(analysis.Document.Uri)) &&
                Documents.IsCurrent(analysis.Document.Uri, analysis.Source));
            return Task.FromResult(JsonSerializer.SerializeToElement(highlights, LanguageJsonContext.Default.ListDocumentHighlight));
        }
        private Task<JsonElement> SemanticTokensFull(JsonElement parameters, CancellationToken token)
        {
            DocumentAnalysis analysis = GetSingleFileAnalysis(parameters, token);
            int generation = Volatile.Read(ref configurationGeneration);
            var tokens = SemanticTokensProvider.Build(analysis, token);
            token.ThrowIfCancellationRequested();
            connection.ValidateResponseAtCommit(() =>
                generation == Volatile.Read(ref configurationGeneration) &&
                ReferenceEquals(analysis.Document, Documents.Get(analysis.Document.Uri)) &&
                Documents.IsCurrent(analysis.Document.Uri, analysis.Source));
            return Task.FromResult(JsonSerializer.SerializeToElement(tokens, LanguageJsonContext.Default.SemanticTokens));
        }
        private Task<JsonElement> WorkspaceSymbols(JsonElement parameters, CancellationToken token)
        {
            RequireObject(parameters);
            string query = parameters.TryGetProperty("query", out JsonElement queryValue)
                ? (queryValue.ValueKind == JsonValueKind.String ? queryValue.GetString()! : throw new RpcInvalidParamsException())
                : "";
            var openAnalyses = new List<DocumentAnalysis>();
            foreach (OpenDocument doc in Documents.CaptureAll())
            {
                token.ThrowIfCancellationRequested();
                openAnalyses.Add(analyses.GetOrAnalyze(doc, token));
            }
            IEnumerable<WorkspaceFile> indexed = referenceIndex != null ? referenceIndex.TrackedFiles : Array.Empty<WorkspaceFile>();
            var symbols = WorkspaceSymbolProvider.Search(query, openAnalyses, indexed, workspaceRoot, token);
            token.ThrowIfCancellationRequested();
            return Task.FromResult(JsonSerializer.SerializeToElement(symbols, LanguageJsonContext.Default.ListSymbolInformation));
        }
        internal Action<CancellationToken>? HoverResponsePrepared { get; set; }
        private Task<JsonElement> Hover(JsonElement parameters, CancellationToken token)
        {
            DocumentAnalysis analysis = GetAnalysis(parameters, token);
            int generation = Volatile.Read(ref configurationGeneration);
            string? environment = environmentIdentity;
            var configuration = includeConfiguration;
            int offset = GetOffset(parameters, analysis.Source);
            HoverResult? result;
            DependencySnapshot? discoveryReads = null;
            try { result = HlslFeatureProvider.Entry(analysis, offset) != null ? HlslFeatureProvider.Hover(analysis, offset, token) : HoverProvider.Build(analysis, offset); }
            catch (GuardedQueryBudgetException error) { WriteLog(error.Message); result = null; }
            if (result == null && configuration != null && !ForeignUnityDocument(analysis.Document.Uri))
            {
                var discovery = ExploratoryDefinition.Query(analysis, offset, new WorkspaceFileProvider(Documents), configuration, token);
                if (discovery.Locations.Count == 0) { discovery = WrittenMemberNavigation.Query(analysis, offset, new WorkspaceFileProvider(Documents), configuration, token) ?? WrittenMacroParameter.Query(analysis, offset, new WorkspaceFileProvider(Documents), configuration, token) ?? WrittenValueNavigation.Query(analysis, offset, new WorkspaceFileProvider(Documents), configuration, token) ?? discovery; }
                discoveryReads = discovery.Reads;
                bool writtenFunctions = discovery.Status.Outcome == "Candidates" && discovery.Status.Candidates.Count is > 0 and <= 8 &&
                    discovery.Status.Candidates.All(candidate => candidate.Kind == "Function") &&
                    discovery.Status.Candidates.Sum(candidate => candidate.Signature.Length) <= 16384;
                bool writtenDeclarations = discovery.Status.Outcome == "Candidates" && discovery.Status.Candidates.Count is > 0 and <= 8 &&
                    discovery.Status.Candidates.All(candidate => !string.IsNullOrWhiteSpace(candidate.Signature)) &&
                    discovery.Status.Candidates.Sum(candidate => candidate.Signature.Length) <= 16384;
                if (writtenDeclarations || discovery.Status.Outcome == "PotentialPhysicalStructField" || discovery.Status.Outcome == "PotentialPhysicalGlobal" || discovery.Status.Outcome == "PotentialPhysicalReceiverOrigin" || discovery.Status.Outcome == "PotentialMacroTailOrigin" || discovery.Status.Outcome == "ExploratoryPotentialMacroFunctionLocal" || discovery.Status.Outcome == "PotentialWrittenParameterOrigin" || discovery.Status.Outcome == "PotentialWrittenFieldOrigin" || discovery.Status.Outcome == "PotentialWrittenValueOrigin")
                {
                    var descriptions = new List<string>();
                    foreach (var candidate in discovery.Status.Candidates)
                    {
                        token.ThrowIfCancellationRequested();
                        descriptions.Add("```hlsl\n" + candidate.Signature + "\n```\nSource: " + candidate.Location.Uri);
                    }
                    if (discovery.Status.SwizzleQuery)
                    {
                        descriptions.Clear();
                        foreach (string description in discovery.Status.PhysicalSwizzles) { token.ThrowIfCancellationRequested(); descriptions.Add(description); }
                    }
                    if (descriptions.Count != 0)
                    {
                        result = new HoverResult
                        {
                            Range = LspRange.From(analysis.Source, discovery.Status.PhysicalUse ?? HlslFeatureProvider.Entry(analysis, offset)!.Parse.Lex.Tokens.First(t => t.Span.Contains(offset)).Span),
                            Contents = new MarkupContent
                            {
                                Kind = "markdown",
                                Value = string.Join("\n\n", descriptions) + "\n\n" + (writtenFunctions ? "Potential original function signatures only; overloads and conditional alternatives not selected. Not a compiler-effective binding. Missing dependencies may conceal others." : discovery.Status.Outcome == "PotentialWrittenParameterOrigin" ? "Original written parameter origin only; body macros may erase uses or introduce shadowing. Not a compiler-effective binding." : "Potential physical written declarations; alternatives not selected. Missing dependencies may conceal others.")
                            }
                        };
                    }
                }
            }
            if (result == null)
            {
                try { result = IntrinsicDocumentation.Hover(analysis, offset, token); }
                catch (GuardedQueryBudgetException error) { WriteLog(error.Message); }
            }
            token.ThrowIfCancellationRequested();
            connection.ValidateResponseAtCommit(() =>
            {
                RefreshEnvironment(analysis.Document.Uri, token);
                return generation == Volatile.Read(ref configurationGeneration) && environment == environmentIdentity &&
                    ReferenceEquals(configuration, includeConfiguration) && ReferenceEquals(analysis.Document, Documents.Get(analysis.Document.Uri)) &&
                    Documents.IsCurrent(analysis.Document.Uri, analysis.Source) && (discoveryReads == null || discoveryReads.IsCurrent(token)) &&
                    (analysis.DependencySnapshot == null || analysis.DependencySnapshot.IsCurrent(token));
            });
            HoverResponsePrepared?.Invoke(token);
            return Task.FromResult(JsonSerializer.SerializeToElement(result, LanguageJsonContext.Default.HoverResult));
        }
        private Task<JsonElement> Completion(JsonElement parameters, CancellationToken token)
        {
            string uri = String(Property(parameters, "textDocument"), "uri");
            OpenDocument document = Documents.Get(uri) ?? throw new RpcInvalidParamsException();
            token.ThrowIfCancellationRequested();
            RefreshEnvironment(uri, token);

            var configuration = includeConfiguration;
            int generation = Volatile.Read(ref configurationGeneration);
            string? environment = environmentIdentity;
            bool allowIncludes = configuration != null && !ForeignUnityDocument(uri);
            var files = new WorkspaceFileProvider(Documents);
            DependencySnapshot? fallbackReads = null;

            // Fast interactive path: when editing a large/multi-include document whose full
            // preprocessed capture has not finished yet, answer completion directly from the
            // single-file parse + cached physical include summaries instead of blocking on a
            // 1-2.5s full URP preprocessing pass. Full diagnostics still run in deferredWork.
            bool useFastPath = allowIncludes && ShouldDeferSelfDiagnostics(uri) && !HasCurrentCapturedAnalysis(document, token);
            if (useFastPath)
            {
                DocumentAnalysis fastAnalysis = analyses.GetOrAnalyze(document, token);
                int fastOffset = GetOffset(parameters, fastAnalysis.Source);
                CompletionList fastList;
                if (HlslFeatureProvider.Entry(fastAnalysis, fastOffset) != null)
                {
                    var fastParse = fastAnalysis.Hlsl ?? fastAnalysis.EmbeddedHlsl
                        .FirstOrDefault(e => fastOffset >= e.Program.ContentSpan.Start && (fastOffset < e.Program.ContentSpan.End || !e.Program.IsTerminated && fastOffset == e.Program.ContentSpan.End))?.Parse;
                    if (fastParse != null && InteractiveHlslCompletion.IsSuppressed(fastParse, fastOffset))
                    {
                        fastList = new CompletionList();
                    }
                    else if (fastParse != null && InteractiveHlslCompletion.IsAfterMemberOperator(fastParse, fastOffset, out _, out _, out _))
                    {
                        var memberFast = InteractiveHlslCompletion.CompleteMembers(fastAnalysis, fastOffset, Documents, files, configuration, token);
                        if (memberFast != null && memberFast.List.Items.Count != 0)
                        {
                            fastList = memberFast.List;
                            fallbackReads = memberFast.Reads;
                        }
                        else
                        {
                            var physical = PhysicalMemberCompletion.Query(fastAnalysis, fastOffset, files, configuration!, token);
                            if (physical != null && physical.Items.Count != 0)
                            {
                                fastList = new CompletionList { Items = physical.Items };
                                fallbackReads = physical.Reads;
                            }
                            else
                            {
                                fastList = new CompletionList();
                            }
                        }
                    }
                    else
                    {
                        var nameFast = InteractiveHlslCompletion.CompleteNames(fastAnalysis, fastOffset, Documents, files, configuration, new CompletionList(), strictAccepted: false, token);
                        fastList = nameFast?.List ?? new CompletionList();
                        fallbackReads = nameFast?.Reads;
                    }
                }
                else
                {
                    fastList = new CompletionList { Items = CompletionProvider.Build(fastAnalysis, fastOffset) };
                }

                var fastReads = fallbackReads;
                connection.ValidateResponseAtCommit(() =>
                {
                    RefreshEnvironment(uri, token);
                    return generation == Volatile.Read(ref configurationGeneration) && environment == environmentIdentity &&
                        ReferenceEquals(configuration, includeConfiguration) && ReferenceEquals(fastAnalysis.Document, Documents.Get(uri)) &&
                        Documents.IsCurrent(uri, fastAnalysis.Source) && (fastReads == null || fastReads.IsCurrent(token));
                });
                return Task.FromResult(fastList.IsIncomplete
                    ? JsonSerializer.SerializeToElement(fastList, LanguageJsonContext.Default.CompletionList)
                    : JsonSerializer.SerializeToElement(fastList.Items, LanguageJsonContext.Default.ListCompletionItem));
            }

            DocumentAnalysis analysis = Analyze(document, token);
            int offset = GetOffset(parameters, analysis.Source);
            bool inHlsl = HlslFeatureProvider.Entry(analysis, offset) != null;
            CompletionList list;
            try
            {
                list = inHlsl
                    ? HlslFeatureProvider.CompletionWithStatus(analysis, offset, token)
                    : new CompletionList { Items = CompletionProvider.Build(analysis, offset) };
            }
            catch (GuardedQueryBudgetException error) { WriteLog(error.Message); list = new CompletionList(); }
            if (allowIncludes && !list.Items.Any(item => item.Kind == 5))
            {
                var physical = PhysicalMemberCompletion.Query(analysis, offset, files, configuration!, token);
                if (physical != null && physical.Items.Count != 0)
                {
                    list = new CompletionList { Items = physical.Items };
                    fallbackReads = physical.Reads;
                }
            }
            if (inHlsl)
            {
                var includeConfig = allowIncludes ? configuration : null;
                if (!list.Items.Any(item => item.Kind == 5))
                {
                    var memberFallback = InteractiveHlslCompletion.CompleteMembers(analysis, offset, Documents, files, includeConfig, token);
                    if (memberFallback != null && memberFallback.List.Items.Count != 0)
                    {
                        list = memberFallback.List;
                        fallbackReads = memberFallback.Reads;
                    }
                }
                bool strictAccepted = analysis.RoutedEntries.Any(e => e.Span.Start <= offset && offset <= e.Span.End && e.Analysis.Status == ShaderLab.Preprocessing.GuardedAnalysisStatus.Accepted);
                var nameFallback = InteractiveHlslCompletion.CompleteNames(analysis, offset, Documents, files, includeConfig, list, strictAccepted, token);
                if (nameFallback != null)
                {
                    list = nameFallback.List;
                    if (nameFallback.Reads != null) { fallbackReads = nameFallback.Reads; }
                }
            }
            if (fallbackReads != null)
            {
                var readsToValidate = fallbackReads;
                connection.ValidateResponseAtCommit(() =>
                {
                    RefreshEnvironment(analysis.Document.Uri, token);
                    return generation == Volatile.Read(ref configurationGeneration) && environment == environmentIdentity &&
                        ReferenceEquals(configuration, includeConfiguration) && ReferenceEquals(analysis.Document, Documents.Get(analysis.Document.Uri)) &&
                        Documents.IsCurrent(analysis.Document.Uri, analysis.Source) && readsToValidate.IsCurrent(token) &&
                        (analysis.DependencySnapshot == null || analysis.DependencySnapshot.IsCurrent(token));
                });
            }
            return Task.FromResult(list.IsIncomplete
                ? JsonSerializer.SerializeToElement(list, LanguageJsonContext.Default.CompletionList)
                : JsonSerializer.SerializeToElement(list.Items, LanguageJsonContext.Default.ListCompletionItem));
        }
        private Task<JsonElement> SignatureHelp(JsonElement parameters, CancellationToken token)
        {
            DocumentAnalysis analysis = GetAnalysis(parameters, token);
            int generation = Volatile.Read(ref configurationGeneration);
            string? environment = environmentIdentity;
            var configuration = includeConfiguration;
            int offset = GetOffset(parameters, analysis.Source);
            SignatureHelpResult? result;
            try { result = SignatureHelpProvider.Build(analysis, offset, token); }
            catch (GuardedQueryBudgetException error) { WriteLog(error.Message); result = null; }
            catch (ShaderLab.Preprocessing.GuardedAnalysisException error) when (error.Status == ShaderLab.Preprocessing.GuardedAnalysisStatus.BudgetExceeded)
            { WriteLog(error.Message); result = null; }
            if (result == null && IsDependencyDegradedAt(analysis, offset))
            {
                bool foreign = ForeignUnityDocument(analysis.Document.Uri);
                var files = new WorkspaceFileProvider(Documents);
                var physical = InteractiveHlslCompletion.QueryPhysicalSignatureHelp(
                    analysis,
                    offset,
                    Documents,
                    files,
                    foreign ? null : configuration,
                    token);
                if (physical != null)
                {
                    result = physical.SignatureHelp;
                    if (physical.Reads != null)
                    {
                        var readsToValidate = physical.Reads;
                        connection.ValidateResponseAtCommit(() =>
                        {
                            RefreshEnvironment(analysis.Document.Uri, token);
                            return generation == Volatile.Read(ref configurationGeneration) && environment == environmentIdentity &&
                                ReferenceEquals(configuration, includeConfiguration) && ReferenceEquals(analysis.Document, Documents.Get(analysis.Document.Uri)) &&
                                Documents.IsCurrent(analysis.Document.Uri, analysis.Source) && readsToValidate.IsCurrent(token) &&
                                (analysis.DependencySnapshot == null || analysis.DependencySnapshot.IsCurrent(token));
                        });
                    }
                }
            }
            return Task.FromResult(JsonSerializer.SerializeToElement(result, LanguageJsonContext.Default.SignatureHelpResult));
        }

        private static bool IsDependencyDegradedAt(DocumentAnalysis analysis, int offset)
        {
            foreach (var route in analysis.RoutedEntries)
            {
                if ((route.Span.Start <= offset && offset <= route.Span.End || route.ContainsSourceOffset(offset)) &&
                    route.Preprocessing.Status == ShaderLab.Preprocessing.GuardedAnalysisStatus.DependencyFailure)
                {
                    return true;
                }
            }
            return false;
        }
        private Task<JsonElement> Definition(JsonElement parameters, CancellationToken token) => DefinitionResponse(parameters, token, false);
        internal Action<CancellationToken>? DefinitionResponsePrepared { get; set; }
        private Task<JsonElement> DefinitionResponse(JsonElement parameters, CancellationToken token, bool explain)
        {
            string uri = String(Property(parameters, "textDocument"), "uri");
            OpenDocument document = Documents.Get(uri) ?? throw new RpcInvalidParamsException();
            RefreshEnvironment(uri, token);
            int generation = Volatile.Read(ref configurationGeneration);
            string? environment = environmentIdentity;
            var configuration = includeConfiguration;
            bool foreign = ForeignUnityDocument(uri);
            var provider = new WorkspaceFileProvider(Documents);
            DocumentAnalysis host = analyses.GetOrAnalyze(document, token);
            int offset = GetOffset(parameters, host.Source);
            var status = new DefinitionStatus();
            var reads = new DependencySnapshot(provider, captureReadFailures: true);
            var consumerDocuments = new List<OpenDocument>();
            List<Location>? result = null;
            if (configuration != null && !foreign)
            {
                result = IncludeDefinitionProvider.Definitions(host, offset, provider, configuration, token, reads);
                if (result != null) { status.Outcome = "LiteralInclude"; }
            }
            // A fresh retained strict baseline stays preferred. Otherwise lexical local
            // navigation must not force preprocessing of the include closure.
            DefinitionStatus? local = result == null ? (OwnedFunctionDefinition.Query(host, offset, token) ?? OwnedFunctionDefinition.QueryPotential(host, offset, token)) : null;
            bool retainedStrict = host.RoutedEntries.Count != 0 && host.DependencySnapshot != null && host.DependencySnapshot.IsCurrent(token);
            if (result == null && local != null && !retainedStrict) { status = local; result = local.Locations; }
            DocumentAnalysis? analysis = null;
            if (result == null)
            {
                analysis = Analyze(document, token);
                var route = System.Linq.Enumerable.FirstOrDefault(analysis.RoutedEntries, e => e.Span.Contains(offset));
                status.SemanticStatus = route?.Analysis.Status.ToString();
                // A retained whole-entry resource failure is authoritative for strict analysis;
                // the isolated discovery below does not retry it or reuse its prefix.
                try { result = HlslFeatureProvider.Definitions(analysis, offset, token); }
                catch (GuardedQueryBudgetException error) { WriteLog(error.Message); result = new List<Location>(); }
                if (result.Count != 0 && configuration != null && !foreign && DeclarationMacroNavigation.IsStructMacroSite(host, offset, token))
                {
                    var macroDefinition = DeclarationMacroNavigation.Query(host, offset, provider, configuration, token);
                    if (macroDefinition != null) { reads = macroDefinition.Reads; result = macroDefinition.Locations; }
                    // Recovered struct macro prototypes are not declarations. A query
                    // may be inside the token rather than exactly at its first character.
                    // With no direct define, continue into consumer-qualified discovery.
                    else if (result.All(location => location.Uri == uri &&
                        host.Source.GetOffset(new ShaderLab.Text.TextPosition(location.Range.Start.Line, location.Range.Start.Character)) <= offset &&
                        offset < host.Source.GetOffset(new ShaderLab.Text.TextPosition(location.Range.End.Line, location.Range.End.Character))))
                    { result = new List<Location>(); }
                }
                if (result.Count != 0)
                {
                    bool certified = route?.Analysis.Status == ShaderLab.Preprocessing.GuardedAnalysisStatus.Accepted && !route.CompatibilityAttempted ||
                        route != null && DefinitionNavigation.Query(route, uri, offset, token).Status == DefinitionNavigationStatus.PartialKnown;
                    status.Mode = certified ? "Certified" : "Exploratory";
                    status.Outcome = certified ? "CertifiedLocations" : "BaselineLocations";
                    if (!certified) { status.Gaps.Add(new DefinitionGap { Kind = "BaselineUncertain", Reason = "Existing physical/compatibility baseline; not certified binding evidence." }); }
                }
                else if (local != null)
                {
                    string? semantic = status.SemanticStatus;
                    status = local; status.SemanticStatus = semantic; result = local.Locations;
                }
                else if (configuration != null && !foreign)
                {
                    IReadOnlyList<DocumentAnalysis> Consumers(Action tick)
                    {
                        var consumerAnalyses = new List<DocumentAnalysis>(); int inspected = 0;
                        foreach (var open in Documents.CaptureAll())
                        {
                            tick();
                            if (++inspected > 32) { throw new WorkspaceResourceLimitException("Open document inspection limit (32)."); }
                            if (!open.LanguageId.Equals("shaderlab", StringComparison.OrdinalIgnoreCase) ||
                                !Uri.TryCreate(open.Uri, UriKind.Absolute, out var consumerUri) || !consumerUri.IsFile || ForeignUnityDocument(open.Uri)) { continue; }
                            consumerDocuments.Add(open);
                            if (consumerDocuments.Count > 8) { throw new WorkspaceResourceLimitException("Open consumer host limit (8)."); }
                            consumerAnalyses.Add(analyses.GetOrAnalyze(open, token));
                        }
                        return consumerAnalyses;
                    }
                    var discovery = DeclarationMacroNavigation.Query(host, offset, provider, configuration, token, Consumers) ?? ExploratoryDefinition.Query(host, offset, provider, configuration, token, Consumers);
                    if (discovery.Locations.Count == 0) { discovery = WrittenMemberNavigation.Query(host, offset, provider, configuration, token) ?? WrittenMacroParameter.Query(host, offset, provider, configuration, token) ?? WrittenValueNavigation.Query(host, offset, provider, configuration, token) ?? discovery; }
                    string? semantic = status.SemanticStatus;
                    status = discovery.Status; status.SemanticStatus = semantic;
                    reads = discovery.Reads; result = discovery.Locations;
                }
            }
            if (foreign) { status.Gaps.Add(new DefinitionGap { Kind = "ForeignProject", Reason = "Automatic graph discovery refused for a foreign Unity project. No client-owner include configuration applied." }); }
            status.CandidateCount = result.Count; status.Locations = result;
            var strictReads = analysis?.DependencySnapshot;
            token.ThrowIfCancellationRequested();
            connection.ValidateResponseAtCommit(() =>
            {
                RefreshEnvironment(uri, token);
                return generation == Volatile.Read(ref configurationGeneration) && environment == environmentIdentity &&
                    ReferenceEquals(configuration, includeConfiguration) && ReferenceEquals(document, Documents.Get(uri)) && Documents.IsCurrent(uri, document.Snapshot) &&
                    reads.IsCurrent(token) && (strictReads == null || strictReads.IsCurrent(token)) &&
                    consumerDocuments.TrueForAll(open => ReferenceEquals(open, Documents.Get(open.Uri)) && Documents.IsCurrent(open.Uri, open.Snapshot));
            });
            DefinitionResponsePrepared?.Invoke(token);
            return Task.FromResult(explain ? JsonSerializer.SerializeToElement(status, LanguageJsonContext.Default.DefinitionStatus) :
                JsonSerializer.SerializeToElement(result, LanguageJsonContext.Default.ListLocation));
        }
        private DocumentAnalysis GetSingleFileAnalysis(JsonElement parameters, CancellationToken token)
        {
            string uri = String(Property(parameters, "textDocument"), "uri");
            OpenDocument document = Documents.Get(uri) ?? throw new RpcInvalidParamsException();
            token.ThrowIfCancellationRequested();
            RefreshEnvironment(uri, token);
            return analyses.GetOrAnalyze(document, token);
        }
        private DocumentAnalysis GetAnalysis(JsonElement parameters, CancellationToken token)
        {
            string uri = String(Property(parameters, "textDocument"), "uri");
            OpenDocument document = Documents.Get(uri) ?? throw new RpcInvalidParamsException();
            token.ThrowIfCancellationRequested();
            return Analyze(document, token);
        }
        private static int GetOffset(JsonElement parameters, TextSnapshot source)
        {
            try
            {
                TextPosition position = Position(Property(parameters, "position"));
                return source.GetOffset(new TextPosition(position.Line, Math.Min(position.Character, source.GetLineSpan(position.Line).Length)));
            }
            catch (ArgumentException) { throw new RpcInvalidParamsException(); }
        }

        internal Task Publish(string uri, CancellationToken token)
        {
            OpenDocument? document = Documents.Get(uri);
            DocumentAnalysis? analysis = document == null || !diagnosticsEnabled ? null : Analyze(document, token);
            int generation = Volatile.Read(ref configurationGeneration);
            DependencySnapshot? dependencySnapshot = analysis?.DependencySnapshot;
            PublishDiagnosticsParams result = analysis != null && diagnosticsEnabled
                ? DiagnosticsProvider.Build(analysis, token)
                : new PublishDiagnosticsParams { Uri = uri, Version = document?.Snapshot.Version };
            JsonElement payload = JsonSerializer.SerializeToElement(result, LanguageJsonContext.Default.PublishDiagnosticsParams);
            // This guard is evaluated inside the output gate, not just before waiting for it.
            Task publishTask = connection.NotifyAsync("textDocument/publishDiagnostics", payload, token,
                () => generation == Volatile.Read(ref configurationGeneration) &&
                    (dependencySnapshot == null || dependencySnapshot.IsCurrent(token)) &&
                    (document == null ? Documents.Get(uri) == null : Documents.IsCurrent(uri, document.Snapshot)));
            Task? noticeTask = MaybeNotifyMissingUnityIncludesAsync(analysis, token);
            return noticeTask == null ? publishTask : Task.WhenAll(publishTask, noticeTask);
        }

        private async Task<JsonElement> WatchedFiles(JsonElement parameters, CancellationToken token)
        {
            JsonElement changes = Property(parameters, "changes");
            if (changes.ValueKind != JsonValueKind.Array) { throw new RpcInvalidParamsException(); }
            // Validate the whole notification before any freshness reads or publication.
            var paths = new HashSet<string>(WorkspaceFileProvider.PathComparer);
            bool fullScan = changes.GetArrayLength() == 0;
            foreach (JsonElement change in changes.EnumerateArray())
            {
                token.ThrowIfCancellationRequested();
                string value = String(change, "uri");
                int type = Integer(change, "type");
                if (type < 1 || type > 3) { fullScan = true; }
                try
                {
                    if (Uri.TryCreate(value, UriKind.Absolute, out Uri? uri) && uri.IsFile && string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment))
                    { paths.Add(WorkspaceFileProvider.Normalize(uri.LocalPath)); }
                    else { fullScan = true; }
                }
                catch (UriFormatException) { fullScan = true; }
                catch (ArgumentException) { fullScan = true; }
                catch (NotSupportedException) { fullScan = true; }
                catch (System.IO.IOException) { fullScan = true; }
            }
            long beforeRefresh = indexGeneration;
            RefreshEnvironment(null, token);
            await RegisterWatchers(token).ConfigureAwait(false);
            if (beforeRefresh == indexGeneration) { RestartIndexCore(preserveContexts: true); }
            if (includeMode == "auto") { foreach (OpenDocument document in Documents.CaptureAll()) { await Publish(document.Uri, token).ConfigureAwait(false); } }
            if (includeConfiguration != null)
            {
                foreach (string uri in fullScan ? entryDependencies.CaptureStale(includeConfiguration, token) : entryDependencies.CaptureStaleAffectedBy(paths, includeConfiguration, token))
                { if (Documents.Get(uri) != null) { await Publish(uri, token).ConfigureAwait(false); } }
            }
            return default;
        }
        private async Task<JsonElement> ExecuteCommand(JsonElement parameters, CancellationToken token)
        {
            if (String(parameters, "command") == "shaderlab.setAnalysisProfile") { return await SetAnalysisProfile(parameters, token).ConfigureAwait(false); }
            if (String(parameters, "command") == "shaderlab.setAnalysisVariant") { return await SetAnalysisVariant(parameters, token).ConfigureAwait(false); }
            if (String(parameters, "command") == "shaderlab.environmentStatus") { return EnvironmentStatus(parameters, token); }
            if (String(parameters, "command") == "shaderlab.definitionStatus")
            {
                var definitionArguments = Property(parameters, "arguments");
                if (definitionArguments.ValueKind != JsonValueKind.Array || definitionArguments.GetArrayLength() != 1) { throw new RpcInvalidParamsException(); }
                return await DefinitionResponse(definitionArguments[0], token, true).ConfigureAwait(false);
            }
            if (String(parameters, "command") == "shaderlab.referenceStatus")
            {
                var statusArguments = Property(parameters, "arguments");
                if (statusArguments.ValueKind != JsonValueKind.Array || statusArguments.GetArrayLength() != 1) { throw new RpcInvalidParamsException(); }
                return await ReferenceResponse(statusArguments[0], token, true).ConfigureAwait(false);
            }
            if (String(parameters, "command") != "shaderlab.rescanDependencies") { throw new RpcInvalidParamsException(); }
            if (parameters.TryGetProperty("arguments", out JsonElement arguments) &&
                (arguments.ValueKind != JsonValueKind.Array || arguments.GetArrayLength() != 0))
            { throw new RpcInvalidParamsException(); }
            long beforeRefresh = indexGeneration;
            RefreshEnvironment(null, token, true);
            await RegisterWatchers(token).ConfigureAwait(false);
            if (beforeRefresh == indexGeneration) { RestartIndexCore(preserveContexts: true); }
            int published = 0;
            if (includeMode == "auto") { foreach (OpenDocument document in Documents.CaptureAll()) { await Publish(document.Uri, token).ConfigureAwait(false); published++; } }
            if (includeConfiguration != null)
            {
                foreach (string uri in entryDependencies.CaptureStale(includeConfiguration, token))
                {
                    if (Documents.Get(uri) == null) { continue; }
                    await Publish(uri, token).ConfigureAwait(false);
                    published++;
                }
            }
            using JsonDocument result = BuildObjectParameters(writer => writer.WriteNumber("publishedDocuments", published));
            return result.RootElement.Clone();
        }
        private async Task<JsonElement> Configure(JsonElement parameters, CancellationToken token)
        {
            if (ApplyConfiguration(Property(parameters, "settings")))
            {
                ClearDeferredDiagnostics();
                await RegisterWatchers(token).ConfigureAwait(false);
                List<Task> pending = new List<Task>();
                foreach (OpenDocument document in Documents.CaptureAll()) { pending.Add(Publish(document.Uri, token)); }
                await Task.WhenAll(pending).ConfigureAwait(false);
            }
            return default;
        }
        internal bool ApplyConfiguration(JsonElement options)
        {
            // Validate atomically. Invalid settings are notifications, not fatal server errors.
            try
            {
                RequireObject(options);
                if (options.TryGetProperty("shaderlab", out JsonElement nested)) { options = nested; RequireObject(options); }
                bool enabled = diagnosticsEnabled;
                string level = logLevel;
                IncludeConfiguration? includes = includeConfiguration;
                string mode = includeMode;
                string[] editors = editorPaths;
                string matching = unityVersionMatching;
                bool autoDiscovery = unityAutoDiscovery;
                AnalysisProfile profile = analysisProfile;
                EditorAnalysisVariant variant = analysisVariant;
                bool explicitVariant = variantExplicit;
                string source = profileSource;
                WorkspaceIndexConfiguration? index = indexConfiguration;
                foreach (JsonProperty property in options.EnumerateObject())
                {
                    if (property.Name == "diagnostics")
                    {
                        if (property.Value.ValueKind != JsonValueKind.True && property.Value.ValueKind != JsonValueKind.False) { throw new RpcInvalidParamsException(); }
                        enabled = property.Value.GetBoolean();
                    }
                    else if (property.Name == "logLevel")
                    {
                        if (property.Value.ValueKind != JsonValueKind.String) { throw new RpcInvalidParamsException(); }
                        level = property.Value.GetString()!;
                        if (level != "off" && level != "warning" && level != "info") { throw new RpcInvalidParamsException(); }
                    }
                    else if (property.Name == "includes")
                    {
                        if (property.Value.ValueKind == JsonValueKind.Null) { includes = null; mode = "disabled"; }
                        else if (property.Value.ValueKind == JsonValueKind.String && property.Value.GetString() == "auto") { includes = null; mode = "auto"; }
                        else { if (!IncludeConfiguration.TryParse(property.Value, out includes, out _)) { throw new RpcInvalidParamsException(); } mode = "explicit"; }
                    }
                    else if (property.Name == "unity")
                    {
                        RequireObject(property.Value);
                        if (property.Value.TryGetProperty("analysisProfile", out JsonElement requestedProfile))
                        {
                            if (requestedProfile.ValueKind != JsonValueKind.String) { throw new RpcInvalidParamsException(); }
                            profile = AnalysisProfile.Parse(requestedProfile.GetString()) ?? throw new RpcInvalidParamsException();
                            source = "configuration";
                        }
                        if (property.Value.TryGetProperty("analysisVariant", out JsonElement requestedVariant))
                        { variant = EditorAnalysisVariant.Parse(requestedVariant); explicitVariant = requestedVariant.ValueKind == JsonValueKind.Object && requestedVariant.TryGetProperty("mode", out _); }
                        else if (!explicitVariant && property.Value.TryGetProperty("analysisProfile", out _))
                        { variant = variant.WithMode(profile == AnalysisProfile.Symbolic ? "symbolic" : "editor"); }
                        if (property.Value.TryGetProperty("editorPaths", out JsonElement paths))
                        {
                            if (paths.ValueKind != JsonValueKind.Array || paths.GetArrayLength() > 32) { throw new RpcInvalidParamsException(); }
                            var parsed = new List<string>();
                            foreach (JsonElement path in paths.EnumerateArray())
                            {
                                if (path.ValueKind != JsonValueKind.String || !System.IO.Path.IsPathFullyQualified(path.GetString()!)) { throw new RpcInvalidParamsException(); }
                                parsed.Add(WorkspaceFileProvider.Normalize(path.GetString()!));
                            }
                            editors = System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Distinct(parsed, WorkspaceFileProvider.PathComparer));
                        }
                        if (property.Value.TryGetProperty("versionMatching", out JsonElement matchingProp))
                        {
                            if (matchingProp.ValueKind != JsonValueKind.String) { throw new RpcInvalidParamsException(); }
                            string requestedMatching = matchingProp.GetString()!;
                            if (requestedMatching != "compatible" && requestedMatching != "exact") { throw new RpcInvalidParamsException(); }
                            matching = requestedMatching;
                        }
                        if (property.Value.TryGetProperty("autoDiscovery", out JsonElement autoProp))
                        {
                            if (autoProp.ValueKind != JsonValueKind.True && autoProp.ValueKind != JsonValueKind.False) { throw new RpcInvalidParamsException(); }
                            autoDiscovery = autoProp.GetBoolean();
                        }
                    }
                    else if (property.Name == "workspaceIndex") { index = ParseIndexConfiguration(property.Value); }
                    // Ignore unrelated client/workspace settings, including future options.
                }
                bool SamePaths(IEnumerable<string> a, IEnumerable<string> b) => a.SequenceEqual(b, WorkspaceFileProvider.PathComparer);
                bool sameIncludes = mode == includeMode && (mode != "explicit" ||
                    includes != null && includeConfiguration != null &&
                    WorkspaceFileProvider.PathComparer.Equals(includes.ProjectRoot, includeConfiguration.ProjectRoot) &&
                    WorkspaceFileProvider.PathComparer.Equals(includes.UnityIncludeDirectory, includeConfiguration.UnityIncludeDirectory) &&
                    includes.UndefinedMacrosAreZero == includeConfiguration.UndefinedMacrosAreZero &&
                    includes.DefineContinuationPolicy == includeConfiguration.DefineContinuationPolicy &&
                    SamePaths(includes.SearchDirectories, includeConfiguration.SearchDirectories));
                bool sameIndex = ReferenceEquals(index, indexConfiguration) || index != null && indexConfiguration != null &&
                    index.OnDemand == indexConfiguration.OnDemand && index.PerformanceTest == indexConfiguration.PerformanceTest &&
                    SamePaths(index.Scope.Roots, indexConfiguration.Scope.Roots) &&
                    SamePaths(index.Scope.ExcludedSubtrees, indexConfiguration.Scope.ExcludedSubtrees) &&
                    SamePaths(index.EditableRoots, indexConfiguration.EditableRoots);
                if (sameIncludes && sameIndex && SamePaths(editors, editorPaths) && matching == unityVersionMatching && autoDiscovery == unityAutoDiscovery && profile == analysisProfile && variant.Identity == analysisVariant.Identity)
                {
                    bool changed = enabled != diagnosticsEnabled;
                    diagnosticsEnabled = enabled; logLevel = level; profileSource = source; variantExplicit = explicitVariant;
                    if (changed) { Interlocked.Increment(ref configurationGeneration); }
                    return changed;
                }
                analysisProfile = profile; profileSource = source; analysisVariant = variant; variantExplicit = explicitVariant;
                indexConfiguration = index;
                includeConfiguration = includes?.WithProfile(profile).WithVariant(variant);
                includeMode = mode; editorPaths = editors; unityVersionMatching = matching; unityAutoDiscovery = autoDiscovery; environmentIdentity = null; unityEnvironment = null; lastEnvironmentRefreshTicks = 0;
                long beforeRefresh = indexGeneration;
                RefreshEnvironment(null, CancellationToken.None, true);
                if (beforeRefresh == indexGeneration) { RestartIndex(); }
                dependencyCaptures.Clear(); capturedAnalyses.Clear(); entryDependencies.Clear(); analyses.InvalidateAllAttachments();
                diagnosticsEnabled = enabled;
                logLevel = level;
                Interlocked.Increment(ref configurationGeneration);
                if (level == "info") { log.WriteLine("ShaderLab configuration applied."); }
                return true;
            }
            catch (Exception error) when (error is RpcInvalidParamsException || error is ArgumentException || error is NotSupportedException || error is InvalidOperationException || error is FormatException)
            {
                WriteLog("Invalid ShaderLab settings: diagnostics must be boolean; logLevel must be off, warning or info; includes must contain absolute projectRoot/search paths; unity.analysisProfile must be d3d11, vulkan, gles3 or symbolic. Previous settings retained.");
                return false;
            }
        }
        private void WriteLog(string message)
        {
            if (logLevel != "off") { log.WriteLine(message); }
        }
    }
}
