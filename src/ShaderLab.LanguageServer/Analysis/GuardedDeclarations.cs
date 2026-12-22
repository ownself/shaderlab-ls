using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using ShaderLab.Preprocessing;
using ShaderLab.Semantics;
using ShaderLab.Text;
using ShaderLab.Workspaces;

namespace ShaderLab.LanguageServer.Analysis
{
    public sealed class GuardedAggregateMember
    {
        internal GuardedAggregateMember(int container, PresenceCondition condition, HlslSymbol symbol, ComposedHlsl composition, int ordinal, string includeInstance)
        { Container = container; Condition = condition; Symbol = symbol; Composition = composition; Ordinal = ordinal; IncludeInstance = includeInstance; }
        public int Ordinal { get; }
        public string IncludeInstance { get; }
        public int Container { get; }
        public PresenceCondition Condition { get; }
        public HlslSymbol Symbol { get; }
        public ComposedHlsl Composition { get; }
    }
    public sealed class GuardedRegionAnalysis
    {
        internal GuardedRegionAnalysis(int ordinal, PresenceCondition condition, string instance, ComposedHlsl composition)
        { Ordinal = ordinal; Condition = condition; IncludeInstance = instance; Composition = composition; }
        public int Ordinal { get; }
        public PresenceCondition Condition { get; }
        public string IncludeInstance { get; }
        public ComposedHlsl Composition { get; }
    }
    public sealed class GuardedDeclaration
    {
        internal GuardedDeclaration(PresenceCondition condition, string instance, HlslSymbol symbol, ComposedHlsl composition, int container = -1)
        { Condition = condition; IncludeInstance = instance; Symbol = symbol; Composition = composition; Container = container; }
        public int Container { get; }
        public PresenceCondition Condition { get; }
        public string IncludeInstance { get; }
        public HlslSymbol Symbol { get; }
        public ComposedHlsl Composition { get; }
    }
    /// <summary>Local declaration collection only. Not a replacement for scope-aware reference binding.</summary>
    public sealed class GuardedDeclarations
    {
        public GuardedAnalysisStatus Status { get; internal set; }
        public IReadOnlyList<GuardedRejectionDetail> RejectionDetails { get; private set; } = System.Array.Empty<GuardedRejectionDetail>();
        internal IncompleteSignatureData? IncompleteSignature { get; private set; }
        internal MissingMemberCompletionData? MissingMemberCompletion { get; private set; }
        public bool SupportsCompleteCursorContextsOnly { get { return true; } }
        public bool SupportsMemberCompletion { get { return false; } }
        private GuardedDeclarations(List<GuardedDeclaration> declarations, List<string> limitations, List<GuardedRegionAnalysis>? regions = null, List<GuardedAggregateMember>? members = null)
        { Declarations = declarations.AsReadOnly(); Limitations = limitations.AsReadOnly(); Regions = (regions ?? new List<GuardedRegionAnalysis>()).AsReadOnly(); Members = (members ?? new List<GuardedAggregateMember>()).AsReadOnly(); Status = limitations.Count == 0 ? GuardedAnalysisStatus.Accepted : GuardedAnalysisStatus.Unsupported; }
        internal GuardedDeclaredTypes? DeclaredTypes { get; private set; }
        private readonly object callSitesLock = new object();
        private GuardedCallSites? callSites;
        private System.Func<GuardedCallSites>? callSitesFactory;
        internal GuardedCallSites? CallSites
        {
            get
            {
                var existing = Volatile.Read(ref callSites);
                if (existing != null) { return existing; }
                var factory = Volatile.Read(ref callSitesFactory);
                if (factory == null) { return null; }
                lock (callSitesLock)
                {
                    if (callSites != null) { return callSites; }
                    if (callSitesFactory == null) { return null; }
                    callSites = callSitesFactory();
                    callSitesFactory = null;
                    return callSites;
                }
            }
            private set
            {
                lock (callSitesLock)
                {
                    callSites = value;
                    callSitesFactory = null;
                }
            }
        }
        /// <summary>Offline diagnostic only: rebuilds the source-site index under the existing
        /// direct-service ceiling. Does not change routed/wire budgets or publish reference proof.</summary>
        public int MeasureSourceSiteWork(CancellationToken cancellation = default, int maximumWork = 16000000)
        {
            if (maximumWork < 1 || maximumWork > 16000000) { throw new System.ArgumentOutOfRangeException(nameof(maximumWork)); }
            if (Status != GuardedAnalysisStatus.Accepted) { throw new System.InvalidOperationException("Measurement requires accepted structural declarations."); }
            return GuardedCallSites.Build(Regions, cancellation, maximumWork, 0).WorkCount;
        }
        public IReadOnlyList<GuardedAggregateMember> Members { get; }
        public IReadOnlyList<GuardedRegionAnalysis> Regions { get; }
        public IReadOnlyList<GuardedDeclaration> Declarations { get; }
        public IReadOnlyList<string> Limitations { get; }
        private static bool HasUnknownType(HlslType type)
        {
            int depth = 0;
            while (type.ElementType != null && depth++ < 64) { type = type.ElementType; }
            return depth >= 64 || type.Kind == HlslTypeKind.Unknown;
        }
        // Cumulative parsing of one Program and its entered dependency closure, including
        // repeated struct shells; independent of each source's lexical admission limit.
        internal const int MaximumProgramParseTokens = 200000;
        public static GuardedDeclarations BuildStructural(GuardedPreprocessingResult input, DependencySnapshot snapshot, string hostUri, TextSnapshot host, CancellationToken cancellation = default)
        { return BuildStructuralCore(input, snapshot, hostUri, host, cancellation, MaximumProgramParseTokens); }
        internal static GuardedDeclarations BuildDefinitionProjection(GuardedPreprocessingResult input, DependencySnapshot snapshot, string hostUri, TextSnapshot host, CancellationToken cancellation)
        { return BuildStructuralCore(input, snapshot, hostUri, host, cancellation, MaximumProgramParseTokens, definitionDomain: input.CleanDomain); }
        internal static GuardedDeclarations BuildStructuralCore(GuardedPreprocessingResult input, DependencySnapshot snapshot, string hostUri, TextSnapshot host, CancellationToken cancellation, int maximumParsedTokens, int maximumRecoveryWork = 100000, int maximumCallSiteWork = 16000000, int maximumCompletionSiteWork = 16000000, PresenceCondition? definitionDomain = null, int maximumDeclaredTypeWork = 100000)
        {
            var structure = GuardedStructure.Build(input, cancellation, definitionDomain);
            var declarations = new List<GuardedDeclaration>(); var analyses = new List<GuardedRegionAnalysis>();
            var limitations = structure.Limitations.Take(64).ToList();
            if (limitations.Count != 0) { return new GuardedDeclarations(declarations, limitations) { Status = structure.Status, RejectionDetails = structure.RejectionDetails }; }
            ComposedHlsl? recoveryComposition = null;
            ShaderLab.Syntax.Hlsl.HlslNode? recoverySite = null;
            IncompleteSignatureData? signatureSite = null;
            int recoveryWork = 0;
            bool signatureRecoveryExhausted = false;
            bool signatureRecoveryAmbiguous = false;
            void RecoveryTick() { cancellation.ThrowIfCancellationRequested(); if (++recoveryWork > maximumRecoveryWork) { throw new GuardedQueryBudgetException("Incomplete signature classification budget exceeded."); } }
            int remainingTokens = maximumParsedTokens;
            long requestedTokens = 0;
            bool Charge(long count)
            {
                cancellation.ThrowIfCancellationRequested();
                requestedTokens = count;
                if (count > remainingTokens) { return false; }
                remainingTokens -= (int)count; return true;
            }
            GuardedDeclarations BudgetFailure()
            {
                var uniqueTokens = new HashSet<MacroToken>();
                foreach (var scope in structure.Scopes)
                {
                    foreach (var token in scope.Header) { uniqueTokens.Add(token); }
                    if (scope.Closing != null) { uniqueTokens.Add(scope.Closing); }
                }
                foreach (var region in structure.Declarations)
                { foreach (var token in region.Tokens) { uniqueTokens.Add(token); } }
                return new GuardedDeclarations(new List<GuardedDeclaration>(), new List<string> { "Guarded declaration cumulative parse-token budget exceeded (consumed=" + (maximumParsedTokens - remainingTokens) + ", requested=" + requestedTokens + ", limit=" + maximumParsedTokens + ", uniqueStructureTokens=" + uniqueTokens.Count + ", regions=" + structure.Declarations.Count + ")." }) { Status = GuardedAnalysisStatus.BudgetExceeded };
            }
            var members = new List<GuardedAggregateMember>();
            foreach (var scope in structure.Scopes.Where(s => s.Kind == "struct"))
            {
                cancellation.ThrowIfCancellationRequested();
                if (scope.Closing == null) { limitations.Add("Unfinished guarded structure."); return new GuardedDeclarations(new List<GuardedDeclaration>(), limitations) { Status = GuardedAnalysisStatus.Incomplete }; }
                if (scope.Parent >= 0)
                { limitations.Add("Nested or unfinished guarded structure is unsupported."); return new GuardedDeclarations(new List<GuardedDeclaration>(), limitations); }
                // Container shell uses original opening/closing tokens. The parser-required
                // semicolon is structural only and is never exposed as a name location.
                if (!Charge((long)scope.Header.Count + 2)) { return BudgetFailure(); }
                var shell = scope.Header.Concat(new[] { scope.Closing, new MacroToken(";", scope.Closing.Uri, scope.Closing.Span) }).ToList();
                var container = ComposedHlsl.Create(new ConditionalCandidate(new MacroEnvironment(), shell, new List<string>()), snapshot, hostUri, host, cancellation);
                if (container.Semantics.Parse.Diagnostics.Count != 0)
                { limitations.Add("Guarded structure header is incomplete."); return new GuardedDeclarations(new List<GuardedDeclaration>(), limitations); }
                foreach (var symbol in container.Semantics.RootScope.Symbols)
                { declarations.Add(new GuardedDeclaration(scope.Condition, scope.IncludeInstance, symbol, container, scope.Id)); }
                analyses.Add(new GuardedRegionAnalysis(scope.Ordinal, scope.Condition, scope.IncludeInstance, container));
                foreach (var field in structure.Declarations.Where(d => d.Scope == scope.Id))
                {
                    if (!Charge((long)scope.Header.Count + field.Tokens.Count + 2)) { return BudgetFailure(); }
                    var contextual = scope.Header.Concat(field.Tokens).Concat(new[] { scope.Closing, new MacroToken(";", scope.Closing.Uri, scope.Closing.Span) }).ToList();
                    var parsed = ComposedHlsl.Create(new ConditionalCandidate(new MacroEnvironment(), contextual, new List<string>()), snapshot, hostUri, host, cancellation);
                    if (parsed.Semantics.Parse.Diagnostics.Count != 0 || parsed.Semantics.RootScope.Symbols.Count != 1)
                    { limitations.Add("Guarded structure member is incomplete."); return new GuardedDeclarations(new List<GuardedDeclaration>(), limitations); }
                    var owner = parsed.Semantics.RootScope.Symbols[0];
                    if (owner.Members != null && owner.Members.Symbols.Any(s => s.Kind == HlslSymbolKind.Function))
                    {
                        var symbols = owner.Members.Symbols;
                        int methods = symbols.Count(s => s.Kind == HlslSymbolKind.Function);
                        int unknown = symbols.Count(s => HasUnknownType(s.Type));
                        string reason = "Guarded struct member unsupported: methods=" + methods + ", unknownTypes=" + unknown + ", members=" + symbols.Count + ", typeKinds=" +
                            string.Join(",", symbols.GroupBy(s => s.Type.Kind).OrderBy(g => g.Key).Select(g => g.Key + ":" + g.Count()));
                        limitations.Add(reason);
                        var details = new List<GuardedRejectionDetail>();
                        var header = scope.Header.FirstOrDefault();
                        details.Add(new GuardedRejectionDetail("structScope", "scope=" + scope.Id + ", headerTokens=" + scope.Header.Count, header?.Uri, header?.Span));
                        foreach (var symbol in symbols.Where(s => s.Kind == HlslSymbolKind.Function || HasUnknownType(s.Type)).Take(15))
                        {
                            var physical = parsed.Original(symbol.Declaration);
                            details.Add(new GuardedRejectionDetail("structMember", reason, physical?.Uri, physical?.Span));
                        }
                        return new GuardedDeclarations(new List<GuardedDeclaration>(), limitations) { RejectionDetails = details.AsReadOnly() };
                    }
                    if (owner.Members != null)
                    { foreach (var symbol in owner.Members.Symbols) { members.Add(new GuardedAggregateMember(scope.Id, field.Condition, symbol, parsed, field.Ordinal, field.IncludeInstance)); } }
                }
            }
            GuardedDeclaredTypes declaredTypes;
            try
            {
                declaredTypes = new GuardedDeclaredTypes(declarations, analyses, input.Conditions, cancellation, maximumDeclaredTypeWork);
                if (!declaredTypes.Validate(members, cancellation))
                {
                    var rejected = declaredTypes.RejectedMember!;
                    var physical = rejected.Composition.Original(rejected.Symbol.Declaration);
                    var scope = structure.Scopes.First(s => s.Id == rejected.Container);
                    var header = scope.Header.First();
                    const string reason = "Guarded named field type lacks unique visible coverage: methods=0, unknownTypes=1.";
                    return new GuardedDeclarations(new List<GuardedDeclaration>(), new List<string> { reason })
                    { RejectionDetails = new[] { new GuardedRejectionDetail("structScope", "scope=" + scope.Id, header.Uri, header.Span),
                        new GuardedRejectionDetail("structMember", reason, physical?.Uri, physical?.Span) } };
                }
            }
            catch (GuardedQueryBudgetException error)
            { return new GuardedDeclarations(new List<GuardedDeclaration>(), new List<string> { error.Message }) { Status = GuardedAnalysisStatus.BudgetExceeded }; }
            var eligibleRegions = new List<GuardedStructuralDeclaration>(structure.Declarations.Count);
            long eligibleTokenTotal = 0;
            foreach (var region in structure.Declarations)
            {
                // Struct fields must never be promoted to the logical entry root.
                if (region.Scope >= 0 && structure.Scopes[region.Scope].Kind != "cbuffer") { continue; }
                eligibleRegions.Add(region);
                eligibleTokenTotal += region.Tokens.Count;
            }
            ComposedHlsl?[]? parallelCompositions = null;
            Exception?[]? parallelErrors = null;
            if (maximumParsedTokens == MaximumProgramParseTokens && eligibleRegions.Count >= 32 && eligibleTokenTotal <= remainingTokens)
            {
                parallelCompositions = new ComposedHlsl?[eligibleRegions.Count];
                parallelErrors = new Exception?[eligibleRegions.Count];
                Parallel.For(0, eligibleRegions.Count, new ParallelOptions { CancellationToken = cancellation }, i =>
                {
                    var r = eligibleRegions[i];
                    try
                    {
                        var candidate = new ConditionalCandidate(new MacroEnvironment(), r.Tokens.ToList(), new List<string>());
                        parallelCompositions[i] = ComposedHlsl.Create(candidate, snapshot, hostUri, host, cancellation);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { parallelErrors[i] = ex; }
                });
            }
            for (int regionIndex = 0; regionIndex < eligibleRegions.Count; regionIndex++)
            {
                var region = eligibleRegions[regionIndex];
                cancellation.ThrowIfCancellationRequested();
                if (!Charge(region.Tokens.Count)) { return BudgetFailure(); }
                ComposedHlsl composition;
                if (parallelCompositions != null)
                {
                    if (parallelErrors![regionIndex] != null)
                    { ExceptionDispatchInfo.Capture(parallelErrors[regionIndex]!).Throw(); }
                    composition = parallelCompositions[regionIndex]!;
                }
                else
                {
                    var candidate = new ConditionalCandidate(new MacroEnvironment(), region.Tokens.ToList(), new List<string>());
                    composition = ComposedHlsl.Create(candidate, snapshot, hostUri, host, cancellation);
                }
                if (composition.Semantics.RootScope.Children.Any(s => !s.IsClosed))
                {
                    var first = region.Tokens.FirstOrDefault();
                    var last = region.Tokens.LastOrDefault();
                    var unclosed = composition.Semantics.RootScope.Children.First(s => !s.IsClosed);
                    var ownerNode = composition.Semantics.Parse.Root.Elements.OfType<ShaderLab.Syntax.Hlsl.HlslNode>().FirstOrDefault(n => n.Span.Equals(unclosed.Span));
                    var bodyNode = ownerNode?.Elements.OfType<ShaderLab.Syntax.Hlsl.HlslNode>().FirstOrDefault(n => n.Kind == ShaderLab.Syntax.Hlsl.HlslNodeKind.Block);
                    var closingToken = (bodyNode ?? ownerNode)?.Elements.OfType<ShaderLab.Syntax.Hlsl.HlslToken>().LastOrDefault(t => t.Text == "}");
                    var diagnostics = composition.Semantics.Parse.Diagnostics;
                    var diagnostic = diagnostics.FirstOrDefault();
                    var mapped = diagnostic == null ? null : composition.Original(diagnostic.Span);
                    // Numeric/code evidence precedes paths so the bounded rejection reason
                    // retains the parser cause even when dependency URIs are very long.
                    limitations.Add("Unfinished guarded scope: node=" + ownerNode?.Kind + ", body=" + (bodyNode != null) +
                        ", close=" + (closingToken != null) + ", missing=" + closingToken?.IsMissing + ", diagnostics=" + diagnostics.Count +
                        ", code=" + (diagnostic?.Code.ToString() ?? "none") + ", relative=" + diagnostic?.Span.Start +
                        ", length=" + diagnostic?.Span.Length + ", physical=" + mapped?.Span.Start +
                        ", region=" + region.Ordinal + ", tokens=" + region.Tokens.Count +
                        ", first=" + first?.Span.Start + ", last=" + last?.Span.Start +
                        ", uri=" + (mapped?.Uri ?? first?.Uri) + ".");
                    return new GuardedDeclarations(new List<GuardedDeclaration>(), limitations) { Status = GuardedAnalysisStatus.Incomplete };
                }
                var analysisRegion = new GuardedRegionAnalysis(region.Ordinal, region.Condition, region.IncludeInstance, composition);
                IncompleteSignatureData? signature = null;
                if (!signatureRecoveryExhausted && !signatureRecoveryAmbiguous && recoverySite == null &&
                    (maximumRecoveryWork != 100000 || HasTrailingCommaBeforeCloseParen(region.Tokens)))
                {
                    try { signature = IncompleteSignatureRecovery.Find(analysisRegion, analyses.AsReadOnly(), RecoveryTick); }
                    catch (GuardedQueryBudgetException)
                    {
                        // This optional sidecar must not introduce a new ordinary-analysis
                        // failure for a complete or unrelated composition. Stop scanning,
                        // discard staged signature data, and retain the original gates below.
                        signatureRecoveryExhausted = true;
                        if (signatureSite != null && signatureSite.Empty)
                        { return new GuardedDeclarations(new List<GuardedDeclaration>(), new List<string> { "Expanded structural declaration failed completeness validation." }); }
                        signatureSite = null;
                    }
                }
                if (signature != null)
                {
                    if (signatureSite != null)
                    {
                        if (signatureSite.Empty || signature.Empty)
                        { return new GuardedDeclarations(new List<GuardedDeclaration>(), new List<string> { "Multiple recovery sites are unsupported." }); }
                        // Zero-diagnostic sites are optional signature context, never an
                        // ordinary completeness gate. Ambiguity suppresses only the sidecar.
                        signatureSite = null; signatureRecoveryAmbiguous = true;
                    }
                    else { signatureSite = signature; }
                }
                if (composition.Semantics.Parse.Diagnostics.Count != 0 && signature == null)
                {
                    ShaderLab.Syntax.Hlsl.HlslNode? site;
                    try { site = MissingMemberRecovery.Find(composition.Semantics.Parse, cancellation, maximumRecoveryWork); }
                    catch (GuardedQueryBudgetException error)
                    { return new GuardedDeclarations(new List<GuardedDeclaration>(), new List<string> { error.Message }) { Status = GuardedAnalysisStatus.BudgetExceeded }; }
                    if (site == null || recoverySite != null || (signatureSite != null && signatureSite.Empty))
                    {
                        var diagnostic = composition.Semantics.Parse.Diagnostics[0];
                        var physical = composition.Original(diagnostic.Span);
                        string cause = site == null ? "noSupportedRecovery" : recoverySite != null ? "multipleMemberRecovery" : "emptySignatureConflict";
                        string reason = "Expanded structural declaration failed completeness validation: cause=" + cause +
                            ", code=" + diagnostic.Code + ", region=" + region.Ordinal + ", diagnostics=" + composition.Semantics.Parse.Diagnostics.Count +
                            ", relativeStart=" + diagnostic.Span.Start + ", length=" + diagnostic.Span.Length;
                        limitations.Add(reason);
                        return new GuardedDeclarations(new List<GuardedDeclaration>(), limitations)
                        { RejectionDetails = new[] { new GuardedRejectionDetail("structuralCompleteness", reason, physical?.Uri, physical?.Span) } };
                    }
                    // Existing missing-member completion wins over optional zero-diagnostic
                    // signature data, independently of declaration order.
                    signatureSite = null; signatureRecoveryAmbiguous = true;
                    recoverySite = site; recoveryComposition = composition;
                }
                analyses.Add(analysisRegion);
                foreach (var symbol in composition.Semantics.RootScope.Symbols)
                { declarations.Add(new GuardedDeclaration(region.Condition, region.IncludeInstance, symbol, composition)); }
            }
            var collected = new GuardedDeclarations(declarations, limitations, analyses.OrderBy(r => r.Ordinal).ToList(), members) { DeclaredTypes = declaredTypes };
            if (signatureSite != null)
            {
                var data = new IncompleteSignatureData(collected.Regions, signatureSite.Region, signatureSite.Statement, signatureSite.Call, signatureSite.Function);
                if (signatureSite.Empty)
                { return new GuardedDeclarations(new List<GuardedDeclaration>(), new List<string> { "Expanded structural declaration failed completeness validation." }) { IncompleteSignature = data }; }
                collected.IncompleteSignature = data;
            }
            if (recoverySite != null)
            {
                // Never expose recovered declarations as ordinary accepted analysis.
                return new GuardedDeclarations(new List<GuardedDeclaration>(), new List<string> { "Missing member requires completion-only recovery." })
                { MissingMemberCompletion = new MissingMemberCompletionData(collected, recoveryComposition!, recoverySite) };
            }
            if (maximumCallSiteWork == 16000000 && maximumCompletionSiteWork == 16000000)
            {
                var regionsForLazy = collected.Regions;
                collected.callSitesFactory = () => GuardedCallSites.Build(regionsForLazy, CancellationToken.None, maximumCallSiteWork, maximumCompletionSiteWork);
            }
            else
            {
                try { collected.CallSites = GuardedCallSites.Build(collected.Regions, cancellation, maximumCallSiteWork, maximumCompletionSiteWork); }
                catch (GuardedCallSites.BuildBudgetException error)
                { return new GuardedDeclarations(new List<GuardedDeclaration>(), new List<string> { error.Message }) { Status = GuardedAnalysisStatus.BudgetExceeded }; }
            }
            return collected;
        }
        private static bool HasTrailingCommaBeforeCloseParen(IReadOnlyList<MacroToken> tokens)
        {
            for (int i = 0; i + 1 < tokens.Count; i++)
            {
                if (tokens[i].Text == "," && tokens[i + 1].Text == ")") { return true; }
            }
            return false;
        }
        public static GuardedDeclarations Build(GuardedPreprocessingResult input, DependencySnapshot snapshot, string hostUri, TextSnapshot host, CancellationToken cancellation = default)
        {
            var declarations = new List<GuardedDeclaration>(); var limitations = input.Limitations.Take(64).ToList();
            if (input.Limitations.Count != 0) { return new GuardedDeclarations(declarations, limitations) { Status = input.Status }; }
            var regions = GuardedDeclarationRegions.Build(input.Output, cancellation);
            limitations.AddRange(regions.Limitations.Take(System.Math.Max(0, 64 - limitations.Count)));
            if (limitations.Count != 0) { return new GuardedDeclarations(declarations, limitations); }
            var analyses = new List<GuardedRegionAnalysis>(); int ordinal = 0;
            foreach (var region in regions.Regions)
            {
                cancellation.ThrowIfCancellationRequested();
                var expanded = GuardedExpansion.Expand(region, input.Macros, input.Conditions, cancellation);
                limitations.AddRange(expanded.Limitations.Take(System.Math.Max(0, 64 - limitations.Count)));
                if (expanded.Limitations.Count != 0)
                {
                    declarations.Clear();
                    return new GuardedDeclarations(declarations, limitations) { Status = expanded.Status };
                }
                foreach (var alternative in expanded.Alternatives)
                {
                    var candidate = new ConditionalCandidate(new MacroEnvironment(), alternative.Tokens.ToList(), new List<string>());
                    var composition = ComposedHlsl.Create(candidate, snapshot, hostUri, host, cancellation);
                    if (composition.Semantics.RootScope.Children.Any(s => !s.IsClosed))
                { limitations.Add("Unfinished guarded scope."); return new GuardedDeclarations(new List<GuardedDeclaration>(), limitations) { Status = GuardedAnalysisStatus.Incomplete }; }
                if (composition.Semantics.Parse.Diagnostics.Count != 0)
                    {
                        limitations.Add("Expanded declaration region is incomplete; scope continuation is unknown.");
                        declarations.Clear();
                        return new GuardedDeclarations(declarations, limitations);
                    }
                    analyses.Add(new GuardedRegionAnalysis(ordinal, alternative.Condition, region.IncludeInstance, composition));
                    foreach (var symbol in composition.Semantics.RootScope.Symbols)
                    {
                        if (declarations.Count >= 100000) { limitations.Add("Guarded declaration budget exceeded."); return new GuardedDeclarations(new List<GuardedDeclaration>(), limitations) { Status = GuardedAnalysisStatus.BudgetExceeded }; }
                        declarations.Add(new GuardedDeclaration(alternative.Condition, region.IncludeInstance, symbol, composition));
                    }
                }
                ordinal++;
            }
            var result = new GuardedDeclarations(declarations, limitations, analyses);
            try { result.CallSites = GuardedCallSites.Build(result.Regions, cancellation); }
            catch (GuardedCallSites.BuildBudgetException error)
            { return new GuardedDeclarations(new List<GuardedDeclaration>(), new List<string> { error.Message }) { Status = GuardedAnalysisStatus.BudgetExceeded }; }
            return result;
        }
    }
}
