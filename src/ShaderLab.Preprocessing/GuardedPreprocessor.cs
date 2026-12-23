using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Text;

namespace ShaderLab.Preprocessing
{
    public sealed record GuardedDirectiveObservation(string Uri, TextSpan Span, string Instance, string Name,
        string Argument, PresenceConditions Conditions, PresenceCondition Active, bool IncludedFile, bool WithPragmas);

    public sealed class GuardedIncludeSource
    {
        public GuardedIncludeSource(HlslSource source, string uri) { Source = source; Uri = uri; }
        public HlslSource Source { get; }
        public string Uri { get; }
    }
    public sealed class GuardedPreprocessingResult
    {
        internal GuardedPreprocessingResult(PresenceConditions conditions, ConditionalMacroBindings macros, ConditionalOutput output, List<string> limitations)
        { Conditions = conditions; Macros = macros; Output = output; Limitations = limitations.AsReadOnly(); }
        public GuardedAnalysisStatus ProjectionStatus { get; internal set; }
        public bool HasDefinitionProjection { get; internal set; }
        public PresenceCondition CleanDomain { get; internal set; } = null!;
        public IReadOnlyList<ConditionalFailureEvent> Failures { get; internal set; } = Array.Empty<ConditionalFailureEvent>();
        public IReadOnlyList<ConditionalDependencyGap> DependencyGaps { get; internal set; } = Array.Empty<ConditionalDependencyGap>();
        public PresenceConditions Conditions { get; }
        public ConditionalMacroBindings Macros { get; }
        // Guarded lexical fragments only; not yet macro-expanded or suitable for ordinary binding.
        public ConditionalOutput Output { get; }
        public bool RequiresLocalExpansion { get { return true; } }
        public IReadOnlyList<string> Limitations { get; }
        public GuardedAnalysisStatus Status { get; internal set; }
        public GuardedPreprocessingResult RejectEnvironment(string reason, GuardedAnalysisStatus status = GuardedAnalysisStatus.Unsupported) => new GuardedPreprocessingResult(Conditions, Macros, Output, new List<string> { reason }) { Status = status, ProjectionStatus = status, CleanDomain = Conditions.False };
    }
    /// <summary>Guarded sequential traversal. No full-program environment candidates are created.</summary>
    public static class GuardedPreprocessor
    {
        private readonly record struct SliceCacheKey(int Start, int Length, string Uri, DefineContinuationPolicy Policy);
        private sealed record CachedDefine(MacroDefinition? Definition, IReadOnlyList<string> Limitations);
        private static readonly ConditionalWeakTable<TextSnapshot, Dictionary<SliceCacheKey, MacroExpansionResult>> RawSliceCache = new();
        private static readonly ConditionalWeakTable<TextSnapshot, Dictionary<SliceCacheKey, CachedDefine>> ParsedDefineCache = new();

        private static MacroExpansionResult TokenizeRawSlice(TextSnapshot document, TextSpan span, string uri, DefineContinuationPolicy policy, CancellationToken cancellation)
        {
            var bucket = RawSliceCache.GetOrCreateValue(document);
            var key = new SliceCacheKey(span.Start, span.Length, uri, policy);
            lock (bucket)
            {
                if (bucket.TryGetValue(key, out var cached))
                {
                    cancellation.ThrowIfCancellationRequested();
                    return cached;
                }
            }
            var computed = new MacroEnvironment().Process(new HlslSource(document, span), uri, cancellation, defineContinuationPolicy: policy);
            lock (bucket)
            {
                if (bucket.Count < 4096) { bucket[key] = computed; }
            }
            return computed;
        }

        private static CachedDefine ParseDefineDirective(TextSnapshot document, TextSpan span, string macroName, string uri, DefineContinuationPolicy policy, CancellationToken cancellation)
        {
            var bucket = ParsedDefineCache.GetOrCreateValue(document);
            var key = new SliceCacheKey(span.Start, span.Length, uri, policy);
            lock (bucket)
            {
                if (bucket.TryGetValue(key, out var cached))
                {
                    cancellation.ThrowIfCancellationRequested();
                    return cached;
                }
            }
            var environment = new MacroEnvironment();
            var parsed = environment.Process(new HlslSource(document, span), uri, cancellation, defineContinuationPolicy: policy);
            var computed = new CachedDefine(environment.Definition(macroName), parsed.Limitations);
            lock (bucket)
            {
                if (bucket.Count < 4096) { bucket[key] = computed; }
            }
            return computed;
        }
        public static bool IsFragmentPrecisionPragma(string argument, CancellationToken cancellation = default)
        {
            var words = MacroEnvironment.Tokenize(argument, "pragma-metadata", cancellation);
            return words.Count == 2 && words[0].Text == "fragmentoption" && words[1].Text == "ARB_precision_hint_nicest";
        }
        private static bool IsNonProceduralInstancingOptions(string argument)
        {
            string[] parts = argument.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2 || parts[0] != "instancing_options") { return false; }
            for (int i = 1; i < parts.Length; i++)
            {
                string opt = parts[i];
                if (opt is "renderinglayer" or "assumeuniformscaling" or "nolightprobe" or "nolightmap" or "nolodfade") { continue; }
                if (opt.StartsWith("maxcount:", StringComparison.Ordinal) || opt.StartsWith("forcemaxcount:", StringComparison.Ordinal)) { continue; }
                return false;
            }
            return true;
        }
        private static bool IsShaderMetadataPragma(string argument)
        {
            string name = argument.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
            if (name == "instancing_options") { return IsNonProceduralInstancingOptions(argument); }
            if (name == "target" || name == "vertex" || name == "fragment" || name == "geometry" || name == "hull" || name == "domain" ||
                name == "kernel" || name == "surface" || name == "raytracing" ||
                name == "prefer_hlslcc" || name == "exclude_renderers" || name == "only_renderers" || name == "enable_d3d11_debug_symbols" ||
                name == "editor_sync_compilation" || name == "enable_cbuffer" || name == "use_dxc" || name == "never_use_dxc" || name == "no_dxc" ||
                name == "disable_fastmath" || name == "rendertarget_format_hint" ||
                name == "skip_variants" || name == "hardware_tier_variants" || name == "metal_use_pointsize" || name == "glsl" || name == "glsl_es2" ||
                name == "multi_compile_fog" || name == "multi_compile_instancing" ||
                name == "multi_compile_shadowcaster" || name == "multi_compile_fwdbase" || name == "multi_compile_fwdbasealpha" ||
                name == "multi_compile_fwdadd" || name == "multi_compile_fwdadd_fullshadows" || name == "multi_compile_particles" ||
                name == "multi_compile_shadowcollector" || name == "multi_compile_prepassfinal" || name == "multi_compile_lightpass" ||
                name == "warning" || name.StartsWith("warning(", StringComparison.Ordinal)) { return true; }
            foreach (string family in new[] { "shader_feature", "multi_compile", "dynamic_branch" })
            {
                foreach (string scope in new[] { "", "_local" })
                {
                    foreach (string stage in new[] { "", "_vertex", "_fragment", "_hull", "_domain", "_geometry", "_raytracing" })
                    { if (name == family + scope + stage) { return true; } }
                }
            }
            return false;
        }
        public static GuardedPreprocessingResult Process(HlslSource source, string uri, CancellationToken cancellation = default, Func<string, IReadOnlyList<MacroToken>, GuardedIncludeSource>? include = null, bool undefinedMacrosAreZero = false)
        { return ProcessSegments(new[] { source }, uri, cancellation, include, undefinedMacrosAreZero); }
        public static GuardedPreprocessingResult ProcessSegments(IEnumerable<HlslSource> segments, string uri, CancellationToken cancellation = default, Func<string, IReadOnlyList<MacroToken>, GuardedIncludeSource>? include = null, bool undefinedMacrosAreZero = false, Func<string, IReadOnlyList<MacroToken>, GuardedDependency>? dependencyResolver = null, IReadOnlyList<InitialMacroSeed>? initialMacros = null, DefineContinuationPolicy defineContinuationPolicy = DefineContinuationPolicy.Strict, Action<GuardedDirectiveObservation>? observe = null)
        {
            var conditions = new PresenceConditions(); var macros = new ConditionalMacroBindings(conditions);
            if (initialMacros != null)
            {
                foreach (var seed in initialMacros)
                {
                    if (seed.State == InitialMacroState.Undefined) { macros.Undefine(seed.Name, conditions.True, cancellation); }
                    else { macros.Define(seed.Definition(), conditions.True, cancellation); }
                }
            }
            var output = new ConditionalOutput(conditions); var limitations = new List<string>(); var status = GuardedAnalysisStatus.Accepted;
            var gaps = new List<ConditionalDependencyGap>(); var gapDomain = conditions.False;
            var failures = new List<ConditionalFailureEvent>(); bool compilerError = false;
            void Fail(ConditionalFailureKind kind, string failureUri, TextSpan span, string instance, PresenceCondition condition, string message)
            {
                output.ChargeEvent(cancellation);
                failures.Add(new ConditionalFailureEvent(kind, failureUri, span, instance, condition, message));
                gapDomain = conditions.Or(gapDomain, condition);
                compilerError |= kind == ConditionalFailureKind.CompilerError;
            }
            PresenceCondition Clean(PresenceCondition value) => conditions.And(value, conditions.Not(gapDomain));
            int predicateVersion = 0, visits = 0; long characters = 0;
            var once = new Dictionary<string, PresenceCondition>(StringComparer.Ordinal);
            PresenceCondition Defined(string name)
            {
                var result = conditions.False; var covered = conditions.False;
                foreach (var binding in macros.Get(name))
                {
                    covered = conditions.Or(covered, binding.Condition);
                    if (binding.Definition != null) { result = conditions.Or(result, binding.Condition); }
                }
                return undefinedMacrosAreZero ? result : conditions.Or(result, conditions.And(conditions.Not(covered), conditions.Atom("external-defined:" + name)));
            }
            void Execute(HlslSource source, string uri, PresenceCondition entry, string instance, int depth, bool includedFile, bool withPragmas = false)
            {
                cancellation.ThrowIfCancellationRequested();
                if (depth >= 32 || (!includedFile && ++visits > 256) || (characters += source.ContentSpan.Length) > 4 * 1024 * 1024)
                { throw new GuardedAnalysisException(GuardedAnalysisStatus.BudgetExceeded, "Guarded include execution budget exceeded."); }
                observe?.Invoke(new GuardedDirectiveObservation(uri, source.ContentSpan, instance, "source", "", conditions, entry, includedFile, withPragmas));
                entry = Clean(entry);
                if (includedFile && once.TryGetValue(uri, out var previously)) { entry = conditions.And(entry, conditions.Not(previously)); }
                if (ReferenceEquals(entry, conditions.False)) { return; }
            string? guard = includedFile ? ConditionalProcessor.WholeFileGuard(source, cancellation) : null;
            if (guard != null)
            {
                // Canonical whole-file guards establish local initial absence, matching
                // the legacy policy; later guarded definitions remain in the shared table.
                if (macros.Get(guard).Count == 0) { macros.Undefine(guard, Clean(conditions.True), cancellation); }
                entry = conditions.And(entry, conditions.Not(Defined(guard)));
                if (ReferenceEquals(entry, conditions.False)) { return; }
            }
            var directives = ConditionalDirective.Read(source, uri, cancellation, out var diagnostics, out var lexicalStatus, defineContinuationPolicy);
            limitations.AddRange(diagnostics);
            if (lexicalStatus != GuardedAnalysisStatus.Accepted) { status = lexicalStatus; return; }
            var stack = new Stack<(PresenceCondition Parent, PresenceCondition Remainder, bool Else)>();
            var active = entry; int position = source.ContentSpan.Start;
            void Emit(int end)
            {
                active = Clean(active);
                if (end <= position || ReferenceEquals(active, conditions.False)) { return; }
                var fragment = TokenizeRawSlice(source.Document, new TextSpan(position, end - position), uri, defineContinuationPolicy, cancellation);
                if (fragment.Limitations.Count != 0)
                { throw new GuardedAnalysisException(GuardedAnalysisStatus.Unsupported, string.Join("; ", fragment.Limitations.Take(8))); }
                // Expansion against conditional bindings belongs to declaration-local processing.
                output.Append(active, fragment.Tokens, instance, cancellation, macros.Version);
            }
            PresenceCondition Predicate(string expression, PresenceCondition relevant)
            {
                relevant = Clean(relevant);
                if (ReferenceEquals(relevant, conditions.False)) { return conditions.False; }
                // Unknown identifiers may expand to operators, changing precedence even
                // when short-circuit evaluation of the unexpanded spelling looks definite.
                var operands = MacroEnvironment.Tokenize(expression, uri, cancellation);
                var spellings = operands.Select(t => t.Text).ToList();
                bool negateDefined = spellings.Count > 0 && spellings[0] == "!";
                if (negateDefined) { spellings.RemoveAt(0); }
                if (spellings.Count == 4 && spellings[0] == "defined" && spellings[1] == "(" && MacroEnvironment.Identifier(spellings[2]) && spellings[3] == ")")
                { var defined = Defined(spellings[2]); return negateDefined ? conditions.Not(defined) : defined; }
                int predicatePosition = 0;
                PresenceCondition? ReadDefinedBoolean(int minimum, int nesting)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (nesting > 32 || predicatePosition >= operands.Count) { return null; }
                    string spelling = operands[predicatePosition++].Text; PresenceCondition? value;
                    if (spelling == "!")
                    { var inner = ReadDefinedBoolean(2, nesting + 1); value = inner == null ? null : conditions.Not(inner); }
                    else if (spelling == "(")
                    {
                        value = ReadDefinedBoolean(0, nesting + 1);
                        if (predicatePosition >= operands.Count || operands[predicatePosition++].Text != ")") { return null; }
                    }
                    else if (spelling == "defined")
                    {
                        bool bracket = predicatePosition < operands.Count && operands[predicatePosition].Text == "(";
                        if (bracket) { predicatePosition++; }
                        if (predicatePosition >= operands.Count || !MacroEnvironment.Identifier(operands[predicatePosition].Text)) { return null; }
                        value = Defined(operands[predicatePosition++].Text);
                        if (bracket && (predicatePosition >= operands.Count || operands[predicatePosition++].Text != ")")) { return null; }
                    }
                    else if (spelling == "0" || spelling == "1") { value = spelling == "1" ? conditions.True : conditions.False; }
                    else { return null; }
                    while (value != null && predicatePosition < operands.Count)
                    {
                        string op = operands[predicatePosition].Text; int precedence = op == "||" ? 0 : op == "&&" ? 1 : -1;
                        if (precedence < minimum) { break; }
                        predicatePosition++; var right = ReadDefinedBoolean(precedence + 1, nesting + 1);
                        if (right == null) { return null; }
                        value = op == "&&" ? conditions.And(value, right) : conditions.Or(value, right);
                    }
                    return value;
                }
                if (operands.Any(t => t.Text == "defined"))
                {
                    var boolean = ReadDefinedBoolean(0, 0);
                    if (boolean != null && predicatePosition == operands.Count) { return boolean; }
                }
                bool? known = operands.Any(t => MacroEnvironment.Identifier(t.Text)) ? null
                    : ConditionalExpression.Evaluate(expression, new MacroEnvironment(), cancellation: cancellation);
                if (known.HasValue) { return known.Value ? conditions.True : conditions.False; }
                // Materialize only definitions actually referenced by this expression.
                // Remaining external identifiers can still introduce operators: never fold
                // their spelling as definite arithmetic before an environment is selected.
                var substitutedPredicates = new List<(PresenceCondition Condition, IReadOnlyList<MacroToken> Tokens)>();
                int substitutionWork = 0;
                void SubstituteDefined(int position, PresenceCondition active, List<MacroToken> tokens, int depth = 0)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (++substitutionWork > 256 || depth > 32 || operands.Count > 4096)
                    { throw new GuardedAnalysisException(GuardedAnalysisStatus.BudgetExceeded, "Guarded predicate substitution budget exceeded."); }
                    if (ReferenceEquals(active, conditions.False)) { return; }
                    for (int i = position; i < operands.Count; i++)
                    {
                        var operand = operands[i];
                        if (operand.Text != "defined") { tokens.Add(operand); continue; }
                        bool bracket = i + 1 < operands.Count && operands[i + 1].Text == "(";
                        int nameIndex = i + (bracket ? 2 : 1);
                        int end = nameIndex + (bracket ? 1 : 0);
                        if (end >= operands.Count || !MacroEnvironment.Identifier(operands[nameIndex].Text) || bracket && operands[end].Text != ")")
                        { throw new GuardedAnalysisException(GuardedAnalysisStatus.Unsupported, "Invalid guarded defined operand."); }
                        var defined = Defined(operands[nameIndex].Text);
                        // Protect the operand spelling from expansion; defined observes the
                        // current history, not the replacement text of its argument.
                        foreach (bool value in new[] { true, false })
                        {
                            var branch = conditions.And(active, value ? defined : conditions.Not(defined));
                            if (ReferenceEquals(branch, conditions.False)) { continue; }
                            var next = new List<MacroToken>(tokens) { new MacroToken(value ? "1" : "0", operand.Uri, operand.Span) };
                            SubstituteDefined(end + 1, branch, next, depth + 1);
                        }
                        return;
                    }
                    if (substitutedPredicates.Count >= 32) { throw new GuardedAnalysisException(GuardedAnalysisStatus.BudgetExceeded, "Guarded predicate alternative budget exceeded."); }
                    substitutedPredicates.Add((active, tokens));
                }
                SubstituteDefined(0, relevant, new List<MacroToken>());
                var feasible = conditions.False;
                foreach (var substituted in substitutedPredicates)
                {
                    var local = new ConditionalOutputFragment(substituted.Condition, substituted.Tokens, instance, macros.Version);
                    var alternatives = GuardedExpansion.Expand(local, macros, conditions, cancellation);
                    if (alternatives.Limitations.Count != 0)
                    { throw new GuardedAnalysisException(alternatives.Status, string.Join("; ", alternatives.Limitations.Take(8))); }
                    foreach (var alternative in alternatives.Alternatives)
                    {
                        var normalized = alternative.Tokens.Select(t => alternative.ExplicitlyUndefined.Contains(t.Text) ? new MacroToken("0", t.Uri, t.Span) : t).ToList();
                        string expanded = string.Join(" ", normalized.Select(t => t.Text));
                        bool? value = !undefinedMacrosAreZero && normalized.Any(t => MacroEnvironment.Identifier(t.Text)) ? null
                            : ConditionalExpression.Evaluate(expanded, new MacroEnvironment(), undefinedMacrosAreZero, cancellation);
                        var predicate = value.HasValue ? value.Value ? conditions.True : conditions.False
                            : conditions.Atom(predicateVersion + ":" + expanded);
                        feasible = conditions.Or(feasible, conditions.And(alternative.Condition, predicate));
                    }
                }
                return feasible;
            }
            try
            {
                foreach (var directive in directives)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (limitations.Count != 0) { return; }
                    active = Clean(active);
                    Emit(directive.Token.Span.Start); position = directive.Token.Span.End;
                    string name = directive.Name; string argument = directive.Arguments.Trim();
                    void Observe(string eventName) => observe?.Invoke(new GuardedDirectiveObservation(uri, directive.Token.Span, instance,
                        eventName, argument, conditions, active, includedFile, withPragmas));
                    Observe(name);
                    if (name == "if" || name == "ifdef" || name == "ifndef")
                    {
                        if (stack.Count >= 32) { throw new GuardedAnalysisException(GuardedAnalysisStatus.BudgetExceeded, "Guarded conditional nesting budget exceeded."); }
                        PresenceCondition predicate;
                        if (name == "if") { predicate = Predicate(argument, active); }
                        else if (ReferenceEquals(active, conditions.False)) { predicate = conditions.False; }
                        else
                        {
                            // Parse the written operand before macro expansion. Wrapping raw
                            // text in defined(...) lets a trailing // comment swallow the close.
                            var operands = MacroEnvironment.Tokenize(argument, uri, cancellation);
                            if (operands.Count != 1 || !MacroEnvironment.Identifier(operands[0].Text))
                            { throw new GuardedAnalysisException(GuardedAnalysisStatus.Unsupported, "Invalid guarded defined operand."); }
                            predicate = Defined(operands[0].Text);
                            if (name == "ifndef") { predicate = conditions.Not(predicate); }
                        }
                        stack.Push((active, conditions.And(active, conditions.Not(predicate)), false)); active = conditions.And(active, predicate);
                    }
                    else if (name == "elif" || name == "else")
                    {
                        if (stack.Count == 0 || stack.Peek().Else) { status = GuardedAnalysisStatus.Unsupported; limitations.Add("Misplaced guarded alternate."); break; }
                        var branch = stack.Pop(); var predicate = name == "else" ? conditions.True : Predicate(argument, Clean(branch.Remainder));
                        active = Clean(conditions.And(branch.Remainder, predicate));
                        stack.Push((branch.Parent, conditions.And(branch.Remainder, conditions.Not(predicate)), name == "else"));
                    }
                    else if (name == "endif")
                    {
                        if (stack.Count == 0) { status = GuardedAnalysisStatus.Unsupported; limitations.Add("Misplaced guarded endif."); break; }
                        active = Clean(stack.Pop().Parent);
                    }
                    else if (!ReferenceEquals(active, conditions.False) && (name == "define" || name == "undef"))
                    {
                        var tokens = MacroEnvironment.Tokenize(argument, uri, cancellation);
                        if (tokens.Count == 0 || !MacroEnvironment.Identifier(tokens[0].Text)) { status = GuardedAnalysisStatus.Unsupported; limitations.Add("Invalid guarded macro name."); break; }
                        if (name == "undef")
                        {
                            if (tokens.Count != 1) { status = GuardedAnalysisStatus.Unsupported; limitations.Add("Invalid guarded undef."); break; }
                            macros.Undefine(tokens[0].Text, active, cancellation);
                        }
                        else
                        {
                            // Existing parser preserves exact physical provenance and function parameters.
                            var cachedDef = ParseDefineDirective(source.Document, directive.Token.Span, tokens[0].Text, uri, defineContinuationPolicy, cancellation);
                            if (cachedDef.Limitations.Count != 0 || cachedDef.Definition == null) { status = GuardedAnalysisStatus.Unsupported; limitations.Add("Unsupported guarded define."); break; }
                            macros.Define(cachedDef.Definition, active, cancellation);
                        }
                        predicateVersion++;
                    }
                    else if (!ReferenceEquals(active, conditions.False) && name == "error")
                    {
                        Fail(ConditionalFailureKind.CompilerError, uri, directive.Token.Span, instance, active, argument);
                        active = Clean(active);
                    }
                    else if (!ReferenceEquals(active, conditions.False) && name == "warning")
                    { /* Compiler warning message does not alter macro bindings or token stream. */ }
                    else if (!ReferenceEquals(active, conditions.False) && name == "pragma" && argument == "once")
                    { once[uri] = once.TryGetValue(uri, out var old) ? conditions.Or(old, active) : active; }
                    else if (!ReferenceEquals(active, conditions.False) && name == "pragma" && (IsShaderMetadataPragma(argument) || IsFragmentPrecisionPragma(argument, cancellation)))
                    { /* Variant keywords remain symbolic; metadata does not define macros. */ }
                    else if (!ReferenceEquals(active, conditions.False) && name == "pragma" && argument.StartsWith("warning", StringComparison.Ordinal)
                        && MacroEnvironment.Tokenize(argument, uri, cancellation).FirstOrDefault()?.Text == "warning")
                    { /* Compiler diagnostic policy does not change token binding. */ }
                    else if (!ReferenceEquals(active, conditions.False) && (name == "include" || name == "include_with_pragmas") && (include != null || dependencyResolver != null))
                    {
                        var pathTokens = MacroEnvironment.Tokenize(argument, uri, cancellation);
                        var fragment = new ConditionalOutputFragment(active, pathTokens, instance, macros.Version);
                        var paths = GuardedExpansion.Expand(fragment, macros, conditions, cancellation);
                        if (paths.Limitations.Count != 0) { throw new GuardedAnalysisException(paths.Status, string.Join("; ", paths.Limitations.Take(8))); }
                        foreach (var path in paths.Alternatives)
                        {
                            cancellation.ThrowIfCancellationRequested();
                            var applicable = Clean(path.Condition);
                            if (ReferenceEquals(applicable, conditions.False)) { continue; }
                            // Failed alternatives consume the same visit allowance as successful includes.
                            if (++visits > 256) { throw new GuardedAnalysisException(GuardedAnalysisStatus.BudgetExceeded, "Guarded include execution budget exceeded."); }
                            var resolved = dependencyResolver != null ? dependencyResolver(uri, path.Tokens) : new GuardedDependency(include!(uri, path.Tokens));
                            if (resolved.Kind == GuardedDependencyKind.ResourceLimit) { throw new GuardedAnalysisException(GuardedAnalysisStatus.BudgetExceeded, resolved.Problem!); }
                            if (resolved.Kind == GuardedDependencyKind.Error) { throw new IOException(resolved.Problem); }
                            if (resolved.Kind == GuardedDependencyKind.Unavailable)
                            {
                                Fail(ConditionalFailureKind.UnavailableDependency, uri, directive.Token.Span, instance, applicable, resolved.Problem!);
                                gaps.Add(new ConditionalDependencyGap(uri, directive.Token.Span, instance, string.Join(" ", path.Tokens.Select(t => t.Text)), applicable, failures[failures.Count - 1].Message, visits));
                                active = Clean(active);
                                continue;
                            }
                            var dependency = resolved.Source!;
                            observe?.Invoke(new GuardedDirectiveObservation(dependency.Uri, dependency.Source.ContentSpan, instance + ":" + directive.Token.Span.Start + ":" + visits,
                                "resolvedInclude", string.Join(" ", path.Tokens.Select(t => t.Text)), conditions, applicable, true, withPragmas || name == "include_with_pragmas"));
                            Execute(dependency.Source, dependency.Uri, applicable, instance + ":" + directive.Token.Span.Start + ":" + visits, depth + 1, true, withPragmas || name == "include_with_pragmas");
                            if (limitations.Count != 0) { return; }
                        }
                    }
                    else if (!ReferenceEquals(active, conditions.False))
                    { status = GuardedAnalysisStatus.Unsupported; limitations.Add("Guarded directive not yet integrated: #" + name); break; }
                    if (name is "if" or "ifdef" or "ifndef" or "elif" or "else" or "endif") { Observe("branch"); }
                }
                if (limitations.Count == 0) { Emit(source.ContentSpan.End); }
                if (stack.Count != 0) { if (status == GuardedAnalysisStatus.Accepted) { status = limitations.Count == 0 ? GuardedAnalysisStatus.Incomplete : GuardedAnalysisStatus.Unsupported; } limitations.Add("Unterminated guarded conditional."); }
            }
            catch (GuardedAnalysisException error) { status = error.Status; limitations.Add(error.Message); }
            catch (InvalidOperationException error) { status = GuardedAnalysisStatus.Unsupported; limitations.Add(error.Message); }
            catch (ArgumentException error) { status = GuardedAnalysisStatus.Unsupported; limitations.Add(error.Message); }
            }
            try
            {
                int segmentIndex = 0;
                foreach (var segment in segments)
                {
                    cancellation.ThrowIfCancellationRequested();
                    Execute(segment, uri, conditions.True, uri + ":entry:" + segmentIndex++, 0, false);
                    if (limitations.Count != 0) { break; }
                }
            }
            catch (GuardedAnalysisException error) { status = error.Status; limitations.Add(error.Message); }
            catch (InvalidOperationException error) { status = GuardedAnalysisStatus.Unsupported; limitations.Add(error.Message); }
            catch (ArgumentException error) { status = GuardedAnalysisStatus.Unsupported; limitations.Add(error.Message); }
            catch (IOException error) { status = GuardedAnalysisStatus.DependencyFailure; limitations.Add(error.Message); }
            catch (UnauthorizedAccessException error) { status = GuardedAnalysisStatus.DependencyFailure; limitations.Add(error.Message); }
            bool projectionComplete = failures.Count != 0 && limitations.Count == 0;
            var projectionStatus = limitations.Count == 0 ? GuardedAnalysisStatus.Accepted : status;
            if (failures.Count != 0 && status != GuardedAnalysisStatus.BudgetExceeded)
            { status = compilerError ? GuardedAnalysisStatus.ConditionalFailure : GuardedAnalysisStatus.DependencyFailure; }
            if (failures.Count != 0 && limitations.Count == 0)
            { limitations.Add(compilerError ? "Active #error directives exclude conditional domains." : "Conditional dependencies unavailable."); }
            return new GuardedPreprocessingResult(conditions, macros, output, limitations.Take(64).ToList()) { ProjectionStatus = projectionStatus, HasDefinitionProjection = projectionComplete, CleanDomain = Clean(conditions.True), DependencyGaps = gaps.AsReadOnly(), Failures = failures.AsReadOnly(), Status = limitations.Count == 0 ? GuardedAnalysisStatus.Accepted : status == GuardedAnalysisStatus.Accepted ? GuardedAnalysisStatus.Unsupported : status };
        }
    }
}
