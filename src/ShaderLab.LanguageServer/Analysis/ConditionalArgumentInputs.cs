using System;
using System.Collections.Generic;
using System.Threading;
using ShaderLab.Preprocessing;
using ShaderLab.Semantics;
using ShaderLab.Syntax.Hlsl;

namespace ShaderLab.LanguageServer.Analysis
{
    internal sealed class ParsedArgumentResult
    {
        internal ParsedArgumentResult(ArgumentRelationExecution execution, ArgumentRelationCoverage coverage,
            IReadOnlyList<ArgumentApplicabilityFact> facts, int extractionWork, int relationWork, int associations)
        { Execution = execution; Coverage = coverage; Facts = facts; ExtractionWork = extractionWork; RelationWork = relationWork; Associations = associations; }
        internal ArgumentRelationExecution Execution { get; }
        internal ArgumentRelationCoverage Coverage { get; }
        internal IReadOnlyList<ArgumentApplicabilityFact> Facts { get; }
        internal int ExtractionWork { get; }
        internal int RelationWork { get; }
        internal int Work => ExtractionWork + RelationWork;
        internal int Associations { get; }
    }

    // Bounded parsed argument extraction. Production shares discovery, relation and publication budget.
    internal sealed class ConditionalArgumentInputs
    {
        private readonly GuardedDeclarations? entry;
        private bool referenceRanking;
        private readonly IReadOnlyList<GuardedRegionAnalysis> regions;
        private readonly PresenceConditions conditions;
        private readonly CancellationToken cancellation;
        private readonly int limit;
        private int extractionWork, relationWork, associations;
        private readonly GuardedCallBudget? budget;
        private readonly int startWork;
        private sealed class Exhausted : Exception { }
        private ConditionalArgumentInputs(GuardedDeclarations entry, PresenceConditions conditions, int limit,
            CancellationToken cancellation, GuardedCallBudget? budget = null)
        { regions = entry.Regions; this.entry = entry; this.conditions = conditions; this.limit = limit; this.cancellation = cancellation; this.budget = budget; startWork = budget?.Work ?? 0; }
        private ConditionalArgumentInputs(IReadOnlyList<GuardedRegionAnalysis> regions, PresenceConditions conditions, GuardedCallBudget budget, CancellationToken cancellation)
        { this.regions = regions; this.conditions = conditions; this.budget = budget; this.cancellation = cancellation; limit = int.MaxValue; }
        internal static IReadOnlyList<IncompleteSignatureCandidate>? Incomplete(IncompleteSignatureData data, PresenceConditions conditions, GuardedCallBudget budget, CancellationToken cancellation)
            => new ConditionalArgumentInputs(data.Regions, conditions, budget, cancellation).Incomplete(data);
        private IReadOnlyList<IncompleteSignatureCandidate>? Incomplete(IncompleteSignatureData data)
        {
            Tick(); var use = data.Region; var covered = conditions.False;
            var result = new List<IncompleteSignatureCandidate>();
            var prefix = data.Empty ? null : Simple(use, (HlslNode)data.Call.Elements[2]);
            if (!data.Empty && prefix == null) { return null; }
            foreach (var declaration in Names(use, (HlslToken)((HlslNode)data.Call.Elements[0]).Elements[0]))
            {
                Tick(); var active = And(use.Condition, declaration.Region.Condition); var feasible = Sat(active);
                if (feasible == false) { continue; }
                var signature = declaration.Symbol.FunctionSignature;
                if (declaration.Symbol.Kind != HlslSymbolKind.Function || Recursive(use, declaration, data.Function)
                    || signature == null || !signature.IsComplete) { return null; }
                covered = Or(covered, active);
                if (signature.Parameters.Count < 2) { continue; }
                if (prefix != null)
                {
                    var known = conditions.False; var mismatch = conditions.False;
                    foreach (var value in prefix)
                    {
                        Tick(); var overlap = And(active, value.Condition);
                        if (Sat(overlap) == false) { continue; }
                        var match = SupportedArgumentRules.Match(signature.Parameters[0], value.Type, Tick, value.IsReadOnlyExpression);
                        if (match == ArgumentApplicabilityKind.Unknown)
                        { match = new ContextualArrayIdentity(regions, Tick, budget!.Fact).Match(declaration, signature.Parameters[0], value); }
                        if (match == ArgumentApplicabilityKind.Unknown)
                        { match = new ContextualResourceIdentity(regions, Tick, budget!.Fact).Match(declaration, signature.Parameters[0], value); }
                        if (match == ArgumentApplicabilityKind.Unknown) { return null; }
                        if (match == ArgumentApplicabilityKind.KnownApplicable) { known = Or(known, overlap); }
                        else { mismatch = Or(mismatch, overlap); }
                    }
                    if (Sat(And(active, Not(Or(known, mismatch)))) != false || Sat(And(known, mismatch)) != false) { return null; }
                    active = known;
                }
                if (Sat(active) == false) { continue; }
                // Availability may remain symbolic: only proven-impossible candidates are
                // omitted. Signature/type knowledge and the residual coverage proof stay required.
                budget!.Candidate(); budget.Fact(); result.Add(new IncompleteSignatureCandidate(Overload(declaration, active), active));
            }
            return Sat(And(use.Condition, Not(covered))) == false ? result.AsReadOnly() : null;
        }
        private void Tick()
        {
            cancellation.ThrowIfCancellationRequested();
            if (extractionWork + relationWork >= limit) { throw new Exhausted(); }
            budget?.Tick(); extractionWork++; cancellation.ThrowIfCancellationRequested();
        }
        private PresenceCondition And(PresenceCondition a, PresenceCondition b) { Tick(); return conditions.And(a, b); }
        private PresenceCondition Or(PresenceCondition a, PresenceCondition b) { Tick(); return conditions.Or(a, b); }
        private PresenceCondition Not(PresenceCondition a) { Tick(); return conditions.Not(a); }
        private bool? Sat(PresenceCondition a) { Tick(); return conditions.IsSatisfiable(a, cancellation, 32); }
        private ParsedArgumentResult Result(ArgumentRelationExecution execution, ArgumentRelationCoverage coverage, IReadOnlyList<ArgumentApplicabilityFact> facts)
            => new ParsedArgumentResult(execution, coverage, facts, budget != null ? budget.Work - startWork - relationWork : extractionWork, relationWork, associations);

        // The region and call must be from this entry, not a reconstructed string or another arena.
        internal static ParsedArgumentResult Evaluate(GuardedDeclarations entry, PresenceConditions conditions,
            GuardedRegionAnalysis use, HlslNode call, int workLimit = 100000, CancellationToken cancellation = default,
            Action<int>? checkpoint = null)
        {
            if (workLimit < 0) { throw new ArgumentOutOfRangeException(nameof(workLimit)); }
            var bridge = new ConditionalArgumentInputs(entry, conditions, workLimit, cancellation, new GuardedCallBudget(cancellation, workLimit, checkpoint: checkpoint, preflightWorkLimit: true));
            try { return bridge.Run(use, call); }
            catch (Exhausted) { return bridge.Result(ArgumentRelationExecution.BudgetExceeded, ArgumentRelationCoverage.Unproven, Array.Empty<ArgumentApplicabilityFact>()); }
            catch (GuardedQueryBudgetException) { return bridge.Result(ArgumentRelationExecution.BudgetExceeded, ArgumentRelationCoverage.Unproven, Array.Empty<ArgumentApplicabilityFact>()); }
            catch (GuardedAnalysisException e) when (e.Status == GuardedAnalysisStatus.BudgetExceeded)
            { return bridge.Result(ArgumentRelationExecution.BudgetExceeded, ArgumentRelationCoverage.Unproven, Array.Empty<ArgumentApplicabilityFact>()); }
        }
        internal static ParsedArgumentResult EvaluateShared(GuardedDeclarations entry, PresenceConditions conditions,
            GuardedRegionAnalysis use, HlslNode call, GuardedCallBudget budget, CancellationToken cancellation)
            => new ConditionalArgumentInputs(entry, conditions, int.MaxValue, cancellation, budget).Run(use, call);
        internal static ParsedArgumentResult EvaluateReferences(GuardedDeclarations entry, PresenceConditions conditions,
            GuardedRegionAnalysis use, HlslNode call, GuardedCallBudget budget, CancellationToken cancellation)
        {
            var inputs = new ConditionalArgumentInputs(entry, conditions, int.MaxValue, cancellation, budget) { referenceRanking = true };
            return inputs.Run(use, call);
        }
        private ConditionalOverload Overload(CallDeclarationRef declaration, PresenceCondition active)
        {
            budget?.Fact();
            return new ConditionalOverload(declaration.Composition.Semantics, declaration.Symbol, active, declaration, Tick);
        }
        private ConditionalArgumentType Type(PresenceCondition active, HlslType? type, CallDeclarationRef? declaration = null, bool isReadOnlyExpression = false, BuiltinRuleIdentity? builtinRule = null)
        { budget?.Fact(); return new ConditionalArgumentType(active, type, declaration, isReadOnlyExpression, builtinRule); }
        private ParsedArgumentResult Run(GuardedRegionAnalysis use, HlslNode call)
        {
            bool owned = false;
            foreach (var region in regions)
            {
                Tick(); And(conditions.True, region.Condition);
                if (ReferenceEquals(region, use)) { owned = true; }
            }
            if (!owned) { throw new ArgumentException("Region is not owned by this entry.", nameof(use)); }
            bool found = false; HlslNode? enclosing = null;
            var pending = new Stack<(HlslNode Node, HlslNode? Function)>();
            pending.Push((use.Composition.Semantics.Parse.Root, null));
            while (pending.Count != 0)
            {
                Tick(); var item = pending.Pop();
                var function = item.Node.Kind == HlslNodeKind.Function ? item.Node : item.Function;
                if (ReferenceEquals(item.Node, call)) { found = true; enclosing = function; break; }
                foreach (var element in item.Node.Elements) { Tick(); if (element is HlslNode child) { pending.Push((child, function)); } }
            }
            if (!found) { throw new ArgumentException("Call is not owned by the region.", nameof(call)); }
            if (entry!.Status != GuardedAnalysisStatus.Accepted || !Call(call, out var name, out var expressions))
            { return Result(ArgumentRelationExecution.Accepted, ArgumentRelationCoverage.HasUnknown, Array.Empty<ArgumentApplicabilityFact>()); }
            var overloads = new List<ConditionalOverload>(); var covered = conditions.False; bool unknown = false;
            foreach (var declaration in Names(use, name!))
            {
                Tick(); var active = And(use.Condition, declaration.Region.Condition);
                if (Sat(active) == false) { continue; }
                if (declaration.Symbol.Kind != HlslSymbolKind.Function || Recursive(use, declaration, enclosing)) { unknown = true; continue; }
                overloads.Add(Overload(declaration, active));
                covered = Or(covered, active);
            }
            unknown |= Sat(And(use.Condition, Not(covered))) != false;
            var arguments = new List<IReadOnlyList<ConditionalArgumentType>>();
            foreach (var expression in expressions) { Tick(); arguments.Add(Expression(use, expression, enclosing, call)); }
            var relation = Relate(use.Condition, overloads, arguments);
            return Result(relation.Execution, unknown ? ArgumentRelationCoverage.HasUnknown : relation.Coverage, relation.Facts);
        }
        private ArgumentApplicabilityResult Relate(PresenceCondition domain, IReadOnlyList<ConditionalOverload> overloads,
            IReadOnlyList<IReadOnlyList<ConditionalArgumentType>> arguments)
        {
            Tick();
            if (referenceRanking) { return ReferenceNumericRanking.Evaluate(entry!, conditions, domain, overloads, arguments, budget!, cancellation); }
            int relationStart = budget?.Work ?? 0;
            try
            {
                var result = budget != null
                    ? ConditionalArgumentApplicability.EvaluateShared(conditions, domain, overloads, arguments, budget, cancellation, entry)
                    : ConditionalArgumentApplicability.Evaluate(conditions, domain, overloads, arguments, limit - extractionWork - relationWork, cancellation, entry);
                if (budget == null) { relationWork += result.Work; }
                associations += result.Associations;
                if (result.Execution != ArgumentRelationExecution.Accepted) { throw new Exhausted(); }
                return result;
            }
            finally
            {
                // Include partial nested relations even when the shared budget throws before
                // producing a result. Extraction remains the complementary query-local work.
                if (budget != null) { relationWork += budget.Work - relationStart; }
            }
        }
        private bool Call(HlslNode node, out HlslToken? name, out List<HlslNode> arguments)
            => CompleteCall(node, Tick, out name, out arguments);
        internal static bool CompleteCall(HlslNode node, Action tick, out HlslToken? name, out List<HlslNode> arguments)
        {
            tick(); name = null; arguments = new List<HlslNode>();
            if (node.Kind != HlslNodeKind.CallExpression || node.Elements.Count < 3 || !(node.Elements[0] is HlslNode callee)
                || callee.Kind != HlslNodeKind.NameExpression || callee.Elements.Count != 1
                || !(callee.Elements[0] is HlslToken identifier) || identifier.Kind != HlslTokenKind.Identifier || identifier.IsMissing
                || !(node.Elements[1] is HlslToken open) || open.Text != "(" || open.IsMissing
                || !(node.Elements[node.Elements.Count - 1] is HlslToken close) || close.Text != ")" || close.IsMissing) { return false; }
            name = identifier;
            for (int i = 2; i < node.Elements.Count - 1; i++)
            {
                tick();
                if (i % 2 == 0) { if (!(node.Elements[i] is HlslNode argument)) { return false; } arguments.Add(argument); }
                else if (!(node.Elements[i] is HlslToken comma) || comma.Text != "," || comma.IsMissing) { return false; }
            }
            return node.Elements.Count == 3 || node.Elements.Count % 2 == 0;
        }
        private bool Name(HlslNode node, out HlslToken? token)
        {
            Tick(); token = null;
            if (node.Kind != HlslNodeKind.NameExpression || node.Elements.Count != 1 || !(node.Elements[0] is HlslToken t)
                || t.Kind != HlslTokenKind.Identifier || t.IsMissing) { return false; }
            token = t; return true;
        }
        // Only binding-certified lexical names can open earlier declaration regions, exactly as
        // in the zero-argument experiment. Never search later regions or another entry by spelling.
        private List<CallDeclarationRef> Names(GuardedRegionAnalysis use, HlslToken name)
            => Names(regions, use, name, Tick, () => budget?.Fact());
        internal static List<CallDeclarationRef> Names(IReadOnlyList<GuardedRegionAnalysis> regions, GuardedRegionAnalysis use,
            HlslToken name, Action Tick, Action fact)
        {
            var result = new List<CallDeclarationRef>(); HlslBinding? binding = null;
            foreach (var b in use.Composition.Semantics.Bindings) { Tick(); if (b.Span.Equals(name.Span)) { binding = b; break; } }
            if (binding == null) { return result; }
            bool local = false;
            foreach (var symbol in binding.Candidates) { Tick(); if (!ReferenceEquals(symbol.Scope, use.Composition.Semantics.RootScope)) { local = true; } }
            foreach (var symbol in binding.Candidates)
            { Tick(); if (!local || !ReferenceEquals(symbol.Scope, use.Composition.Semantics.RootScope)) { fact(); result.Add(new CallDeclarationRef(use, symbol)); } }
            if (!local && (binding.Candidates.Count != 0 || binding.Reason == "Unresolved name"))
            {
                foreach (var region in regions)
                {
                    Tick(); if (region.Ordinal >= use.Ordinal) { continue; }
                    foreach (var symbol in region.Composition.Semantics.RootScope.Symbols)
                    { Tick(); if (symbol.Name == name.Text) { fact(); result.Add(new CallDeclarationRef(region, symbol)); } }
                }
            }
            return result;
        }
        private bool Recursive(GuardedRegionAnalysis use, CallDeclarationRef declaration, HlslNode? enclosing)
        {
            Tick(); return ReferenceEquals(use, declaration.Region) && enclosing != null
                && enclosing.Span.Start <= declaration.Symbol.Declaration.Start && declaration.Symbol.Declaration.End <= enclosing.Span.End;
        }
        private List<ConditionalArgumentType> Expression(GuardedRegionAnalysis use, HlslNode expression, HlslNode? enclosing, HlslNode containingCall, int depth = 0)
        {
            Tick();
            if (referenceRanking && depth > 16) { return new List<ConditionalArgumentType> { Type(use.Condition, null) }; }
            if (referenceRanking && expression.Kind == HlslNodeKind.ParenthesizedExpression && expression.Elements.Count == 3
                && expression.Elements[0] is HlslToken open && open.Text == "(" && !open.IsMissing
                && expression.Elements[1] is HlslNode inner && expression.Elements[2] is HlslToken close && close.Text == ")" && !close.IsMissing)
            { return Expression(use, inner, enclosing, containingCall, depth + 1); }
            var simple = Simple(use, expression);
            if (simple != null) { return simple; }
            var binary = referenceRanking ? ReferenceBinary(use, expression, enclosing, containingCall, depth) : Binary(use, expression);
            if (binary != null) { return binary; }
            var result = new List<ConditionalArgumentType>();
            // Exactly one nested call. Its arguments use Simple, never Expression: no recursive
            // AST evaluation, body traversal, or trusting the binder's single call expression type.
            if (!Call(expression, out var name, out var expressions)) { return Unknown(); }
            var arguments = new List<IReadOnlyList<ConditionalArgumentType>>();
            foreach (var argument in expressions) { Tick(); var value = Simple(use, argument); if (value == null) { return Unknown(); } arguments.Add(value); }
            var declarations = Names(use, name!);
            if (BuiltinEligible(use, name!, declarations))
            { return Normalize(use, containingCall, expression, expressions, arguments); }
            var overloads = new List<ConditionalOverload>();
            foreach (var declaration in declarations)
            {
                Tick();
                var active = And(use.Condition, declaration.Region.Condition);
                if (Sat(active) == false) { continue; }
                if (declaration.Symbol.Kind != HlslSymbolKind.Function || Recursive(use, declaration, enclosing)) { return Unknown(); }
                overloads.Add(Overload(declaration, active));
            }
            var relation = Relate(use.Condition, overloads, arguments);
            // Overlapping applicable declarations are deliberately unknown, even if return names agree.
            foreach (var fact in relation.Facts)
            {
                Tick(); if (fact.Kind == ArgumentApplicabilityKind.NoMatch) { continue; }
                var active = fact.Condition;
                foreach (var other in relation.Facts)
                {
                    Tick(); if (ReferenceEquals(fact, other) || other.Kind == ArgumentApplicabilityKind.NoMatch) { continue; }
                    active = And(active, Not(other.Condition));
                }
                var returnType = fact.Kind == ArgumentApplicabilityKind.KnownApplicable ? fact.Overload.Symbol.FunctionSignature!.ReturnType : null;
                if (referenceRanking && returnType != null && (fact.Overload.Declaration == null || !Certified(fact.Overload.Declaration, returnType))) { returnType = null; }
                result.Add(Type(active, returnType, fact.Overload.Declaration));
            }
            // Uncovered/ambiguous regions remain gaps, interpreted as Unknown by the relation.
            return result;
            List<ConditionalArgumentType> Unknown() => new List<ConditionalArgumentType> { Type(use.Condition, null) };
        }
        // Whole-use absence proof: SAT-Unknown and any possible real binding forbid fallback.
        // This is deliberately stricter than computing a conditional builtin residual.
        private bool BuiltinEligible(GuardedRegionAnalysis use, HlslToken name, List<CallDeclarationRef> declarations)
        {
            Tick(); if (name.Text != "normalize") { return false; }
            HlslBinding? binding = null;
            foreach (var candidate in use.Composition.Semantics.Bindings)
            { Tick(); if (candidate.Span.Equals(name.Span)) { binding = candidate; break; } }
            if (binding == null || binding.Reason != "Unresolved name" || binding.Candidates.Count != 0) { return false; }
            foreach (var declaration in declarations)
            {
                Tick(); if (Sat(And(use.Condition, declaration.Region.Condition)) != false) { return false; }
            }
            // Inspect actual root symbols as well as the binder outcome. Never interpret an
            // unresolved lexical binding as proof that a visible real function does not exist.
            foreach (var symbol in use.Composition.Semantics.RootScope.Symbols)
            {
                Tick();
                if (symbol.Name == name.Text && (symbol.Kind == HlslSymbolKind.Function || symbol.Declaration.End <= name.Span.Start)
                    && Sat(use.Condition) != false) { return false; }
            }
            return true;
        }
        private bool OriginalCall(GuardedRegionAnalysis use, HlslNode call)
        {
            foreach (var mapped in use.Composition.Map) { Tick(); }
            Tick(); var original = use.Composition.Original(call.Span);
            return budget != null && original.HasValue
                && SignatureCallSiteLocator.Validate(use.Composition, call, original.Value.Uri, original.Value.Source, budget);
        }
        private List<ConditionalArgumentType> Normalize(GuardedRegionAnalysis use, HlslNode containingCall, HlslNode call,
            List<HlslNode> expressions, List<IReadOnlyList<ConditionalArgumentType>> arguments)
        {
            Tick();
            var result = new List<ConditionalArgumentType>();
            // Certify both actual calls: an ordinary nested call must not launder a mapped
            // containing callee. This extra requirement applies only to new builtin evidence.
            if (expressions.Count != 1 || budget == null
                || !OriginalCall(use, containingCall) || !OriginalCall(use, call))
            { result.Add(Type(use.Condition, null, isReadOnlyExpression: true)); return result; }
            var syntax = new OwnedDeclaredTypeSyntax(entry!, Tick);
            foreach (var value in arguments[0])
            {
                Tick(); budget.Fact(); associations++;
                var active = And(use.Condition, value.Condition);
                if (Sat(active) == false) { continue; }
                // Reuse the owned variable/parameter slot certificate, including the receiver
                // slot for swizzles. Literal/computed declaration-free inputs cannot qualify.
                var identity = value.Declaration == null ? null : ArithmeticIdentity(expressions[0], value, syntax);
                var rule = BuiltinRuleIdentity.Normalize(identity, Tick);
                result.Add(Type(active, rule?.Result(Tick), isReadOnlyExpression: true, builtinRule: rule));
            }
            return result;
        }
        private bool Certified(CallDeclarationRef declaration, HlslType type)
        {
            var syntax = new OwnedDeclaredTypeSyntax(entry!, Tick);
            var slot = syntax.Slot(declaration, type, null);
            return slot != null && syntax.PlainTypeName(slot)?.Text == type.Name;
        }
        // References-only +,-,* with HLSL Expr.conv float/half promotion on equal
        // widths or scalar/vector pairs. No mixed-width vectors, division or constructors.
        private List<ConditionalArgumentType>? ReferenceBinary(GuardedRegionAnalysis use, HlslNode expression,
            HlslNode? enclosing, HlslNode containingCall, int depth)
        {
            if (expression.Kind != HlslNodeKind.BinaryExpression || expression.Elements.Count != 3
                || expression.Elements[0] is not HlslNode left || expression.Elements[2] is not HlslNode right
                || expression.Elements[1] is not HlslToken op || op.IsMissing || op.Text is not ("+" or "-" or "*")) { return null; }
            var result = new List<ConditionalArgumentType>();
            var leftValues = Expression(use, left, enclosing, containingCall, depth + 1);
            var rightValues = Expression(use, right, enclosing, containingCall, depth + 1);
            foreach (var a in leftValues)
            foreach (var b in rightValues)
            {
                Tick(); budget!.Fact();
                var active = And(a.Condition, b.Condition);
                if (Sat(active) == false) { continue; }
                var x = ReferenceNumericIdentity.Classify(a.Type, Tick);
                var y = ReferenceNumericIdentity.Classify(b.Type, Tick);
                HlslType? type = null;
                if (x != null && y != null)
                {
                    if (x == "int" && y == "int") { type = HlslNumericTypes.Create(HlslNumericBase.Int, 1); }
                    else if ((x == "float" || x == "int") && (y == "float" || y == "int")) { type = HlslNumericTypes.Create(HlslNumericBase.Float, 1); }
                    else if (ReferenceNumericIdentity.Family(x) is string xFamily && ReferenceNumericIdentity.Family(y) is string yFamily)
                    {
                        int xWidth = ReferenceNumericIdentity.Width(x), yWidth = ReferenceNumericIdentity.Width(y);
                        if (xWidth == yWidth || xWidth == 1 || yWidth == 1)
                        {
                            var family = xFamily == "float" || yFamily == "float" ? HlslNumericBase.Float : HlslNumericBase.Half;
                            type = HlslNumericTypes.Create(family, Math.Max(xWidth, yWidth));
                        }
                    }
                }
                result.Add(Type(active, type, isReadOnlyExpression: true));
            }
            return result;
        }
        // Exactly one binary node; Simple deliberately cannot recurse into either operand.
        private List<ConditionalArgumentType>? Binary(GuardedRegionAnalysis use, HlslNode expression)
        {
            Tick();
            if (expression.Kind != HlslNodeKind.BinaryExpression || expression.Elements.Count != 3
                || !(expression.Elements[0] is HlslNode left) || !(expression.Elements[2] is HlslNode right)
                || !(expression.Elements[1] is HlslToken op) || op.IsMissing
                || op.Kind != HlslTokenKind.Operator
                || (op.Text != "+" && op.Text != "-" && op.Text != "*" && op.Text != "/")) { return null; }
            var leftValues = Simple(use, left); var rightValues = Simple(use, right);
            if (leftValues == null || rightValues == null)
            { return new List<ConditionalArgumentType> { Type(use.Condition, null, isReadOnlyExpression: true) }; }
            var result = new List<ConditionalArgumentType>();
            var syntax = new OwnedDeclaredTypeSyntax(entry!, Tick);
            foreach (var leftValue in leftValues)
            foreach (var rightValue in rightValues)
            {
                // Charge association state before any pair materialization, including impossible pairs.
                Tick(); budget?.Fact(); associations++;
                var active = And(And(use.Condition, leftValue.Condition), rightValue.Condition);
                if (Sat(active) == false) { continue; }
                var leftIdentity = ArithmeticIdentity(left, leftValue, syntax);
                var rightIdentity = ArithmeticIdentity(right, rightValue, syntax);
                Tick(); HlslType? type = null;
                if ((leftIdentity == "int" || leftIdentity == "float") && (rightIdentity == "int" || rightIdentity == "float"))
                { type = HlslNumericTypes.Create(leftIdentity == "int" && rightIdentity == "int" ? HlslNumericBase.Int : HlslNumericBase.Float, 1); }
                result.Add(Type(active, type, isReadOnlyExpression: true));
            }
            // Missing operand coverage remains a gap, never a guessed result or declaration identity.
            return result;
        }
        private string? ArithmeticIdentity(HlslNode operand, ConditionalArgumentType value, OwnedDeclaredTypeSyntax syntax)
        {
            Tick();
            if (value.Declaration == null)
            {
                // Only Simple's strictly validated numeric literals lack a declaration here.
                // Declaration-free computed evidence must never bypass syntax certification.
                return operand.Kind == HlslNodeKind.LiteralExpression
                    ? SupportedArgumentRules.ClassifyExactIdentity(value.Type, Tick) : null;
            }
            var symbol = value.Declaration.Symbol;
            if (symbol.Kind != HlslSymbolKind.Variable && symbol.Kind != HlslSymbolKind.Parameter) { return null; }
            // Swizzle facts carry a projected type. Certify the original receiver's actual slot,
            // then classify the projection independently; do not attach that slot to the result.
            var slot = syntax.Slot(value.Declaration, symbol.Type, null);
            if (slot == null) { return null; }
            var name = syntax.PlainTypeName(slot);
            Tick();
            return name != null && name.Text == symbol.Type.Name
                ? SupportedArgumentRules.ClassifyExactIdentity(value.Type, Tick) : null;
        }
        private HlslType? Swizzle(HlslType receiver, string member)
        {
            var identity = referenceRanking ? ReferenceNumericIdentity.Classify(receiver, Tick) : SupportedArgumentRules.ClassifyExactIdentity(receiver, Tick);
            if (receiver.Kind != HlslTypeKind.Vector || identity == null || member.Length < 1 || member.Length > 4) { return null; }
            int width = identity[identity.Length - 1] - '0';
            string alphabet = "xyzw".IndexOf(member[0]) >= 0 ? "xyzw" : "rgba";
            foreach (char component in member)
            {
                Tick(); int index = alphabet.IndexOf(component);
                if (index < 0 || index >= width) { return null; }
            }
            if (identity.StartsWith("half", StringComparison.Ordinal))
            { return HlslNumericTypes.Create(HlslNumericBase.Half, member.Length); }
            Tick(); return HlslNumericTypes.Create(identity[0] == 'i' ? HlslNumericBase.Int : HlslNumericBase.Float, member.Length);
        }
        private List<ConditionalArgumentType>? Simple(GuardedRegionAnalysis use, HlslNode expression)
        {
            Tick(); var result = new List<ConditionalArgumentType>();
            if (expression.Kind == HlslNodeKind.LiteralExpression && expression.Elements.Count == 1
                && expression.Elements[0] is HlslToken literal && literal.Kind == HlslTokenKind.Number && !literal.IsMissing)
            {
                // Binder's numeric classification does not model suffixes/hex; accept only decimal
                // digits and a single decimal point, not an accidental uint/double-to-int conversion.
                int points = 0; bool digit = false;
                foreach (char c in literal.Text) { Tick(); if (c == '.') { if (++points > 1) { return null; } } else if (c >= '0' && c <= '9') { digit = true; } else { return null; } }
                if (!digit) { return null; }
                Tick(); if (use.Composition.Semantics.ExpressionTypes.TryGetValue(expression, out var type)) { result.Add(Type(use.Condition, type)); }
                return result;
            }
            if (expression.Kind == HlslNodeKind.MemberExpression && expression.Elements.Count == 3
                && expression.Elements[0] is HlslNode receiver && Name(receiver, out var receiverName)
                && expression.Elements[1] is HlslToken dot && dot.Text == "." && !dot.IsMissing
                && expression.Elements[2] is HlslToken member && member.Kind == HlslTokenKind.Identifier && !member.IsMissing)
            {
                foreach (var declaration in Names(use, receiverName!))
                {
                    Tick(); var symbol = declaration.Symbol;
                    var type = symbol.Kind == HlslSymbolKind.Variable || symbol.Kind == HlslSymbolKind.Parameter
                        ? (!referenceRanking || Certified(declaration, symbol.Type) ? Swizzle(symbol.Type, member.Text) : null) : null;
                    result.Add(Type(And(use.Condition, declaration.Region.Condition), type, declaration, true));
                }
                return result;
            }
            if (!Name(expression, out var name)) { return null; }
            foreach (var declaration in Names(use, name!))
            {
                Tick(); var symbol = declaration.Symbol;
                result.Add(Type(And(use.Condition, declaration.Region.Condition),
                    symbol.Kind == HlslSymbolKind.Variable || symbol.Kind == HlslSymbolKind.Parameter
                        ? (!referenceRanking || Certified(declaration, symbol.Type) ? symbol.Type : null) : null, declaration));
            }
            return result;
        }
    }
}
