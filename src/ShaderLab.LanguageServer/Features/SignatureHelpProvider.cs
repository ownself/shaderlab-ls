using System;
using System.Collections.Generic;
using System.Threading;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.LanguageServer.Protocol;
using ShaderLab.Preprocessing;
using ShaderLab.Semantics;

namespace ShaderLab.LanguageServer.Features
{
    public static class SignatureHelpProvider
    {
        public static SignatureHelpResult? Build(DocumentAnalysis analysis, int offset, CancellationToken cancellation = default)
            => Build(analysis, offset, cancellation, new GuardedCallBudget(cancellation));

        internal static SignatureHelpResult? Build(DocumentAnalysis analysis, int offset, CancellationToken cancellation, GuardedCallBudget budget)
        {
            // Same-document routes only: no reverse header discovery and no compatibility fallback.
            var routes = new List<RoutedHlslEntry>(); RoutedHlslEntry? owner = null;
            foreach (var route in analysis.RoutedEntries)
            {
                budget.Tick();
                if (route.Span.Start <= offset && offset <= route.Span.End) { if (owner != null) { return null; } owner = route; }
                if (route.ContainsSourceOffset(offset, budget.Tick)) { routes.Add(route); }
            }
            if (owner != null) { routes.Clear(); routes.Add(owner); }
            if (routes.Count == 0) { return null; }
            if (routes.Count > 32) { throw new GuardedQueryBudgetException("Signature help consumer budget exceeded."); }
            var result = new SignatureHelpResult(); int? parameter = null; bool validParameter = true;
            foreach (var route in routes)
            {
                budget.Tick();
                var query = SignatureCandidates.Query(route, analysis.Document.Uri, analysis.Source, offset, budget, cancellation);
                if (query.Execution == SignatureLocationStatus.BudgetExceeded) { throw new GuardedQueryBudgetException("Signature help budget exceeded."); }
                if (query.Execution != SignatureLocationStatus.Located || query.Coverage != ArgumentRelationCoverage.Complete
                    || query.State != SignatureCandidateState.KnownCandidates) { return null; }
                if (parameter.HasValue && parameter != query.ActiveParameter) { validParameter = false; }
                parameter = query.ActiveParameter;
                var display = new List<IncompleteSignatureCandidate>();
                if (query.Kind == SignatureCandidateKind.IncompleteSlots)
                { foreach (var candidate in query.IncompleteCandidates) { budget.Tick(); display.Add(candidate); } }
                else { foreach (var fact in query.Candidates) { budget.Tick(); display.Add(new IncompleteSignatureCandidate(fact.Overload, fact.Condition)); } }
                foreach (var fact in display)
                {
                    budget.Tick(); var declaration = fact.Overload.Declaration!; var signature = declaration.Symbol.FunctionSignature!;
                    var item = new SignatureInformation(); var labels = new List<string>();
                    foreach (var p in signature.Parameters)
                    {
                        budget.Tick(); var modifiers = new List<string>();
                        foreach (string modifier in p.Modifiers) { budget.Tick(); modifiers.Add(modifier); }
                        string typeLabel = p.Type.Kind == HlslTypeKind.Array && p.Type.ArrayDimension?.ConstantExtent is int extent
                            ? p.Type.ElementType!.Name + "[" + extent + "]" : p.Type.Name;
                        if (p.Type.Kind == HlslTypeKind.Resource && p.Type.Name == "Texture2D"
                            && p.Type.ResourceSyntax?.ArgumentKind == HlslResourceArgumentKind.CertifiedNumeric
                            && p.Type.ResourceSyntax.NumericArgument?.Token.Text == "float4")
                        { budget.Tick(); typeLabel = "Texture2D<float4>"; }
                        string label = (modifiers.Count == 0 ? "" : string.Join(" ", modifiers) + " ") + typeLabel + (p.Symbol == null ? "" : " " + p.Symbol.Name);
                        Charge(label, budget); labels.Add(label); item.Parameters.Add(new ParameterInformation { Label = label });
                    }
                    var returns = new List<string>();
                    foreach (string modifier in signature.ReturnModifiers) { budget.Tick(); returns.Add(modifier); }
                    item.Label = (returns.Count == 0 ? "" : string.Join(" ", returns) + " ") + signature.ReturnType.Name + " " + declaration.Symbol.Name
                        + "(" + string.Join(", ", labels) + ") — candidate; overload/variant not selected";
                    var originToken = declaration.Composition.FindOriginToken(declaration.Symbol.Declaration.Start, budget.Tick);
                    string? origin = originToken == null ? null : originToken.Uri + "@" + originToken.Span.Start;
                    if (origin == null) { return null; }
                    item.Documentation = (query.Kind == SignatureCandidateKind.IncompleteSlots
                        ? "Candidate; incomplete arguments; overload/variant not selected. Known prefix checked by supported finite argument rules; empty slots are not applicability evidence. "
                        : "Candidate; overload/variant not selected. Supported finite argument applicability; conditional availability retained. ")
                        + "Original declaration: " + origin + "; consumer " + route.Span.Start + "; region " + declaration.Region.Ordinal
                        + "; declaration " + declaration.Symbol.Declaration.Start + "; entry-local applicability condition #" + fact.Condition.Id
                        + ". Supported exact identities and scalar int-to-float input conversion. Complete arguments additionally allow one shallow scalar int/float +, -, * or / expression with simple operands (int/int stays int, otherwise float); this is finite result typing, not constant evaluation or general expression inference. No best-overload ranking; other conversions are not modeled.";
                    Charge(item.Label, budget); Charge(item.Documentation, budget);
                    if (!parameter.HasValue || parameter.Value < 0 || parameter.Value >= item.Parameters.Count) { validParameter = false; }
                    result.Signatures.Add(item);
                }
            }
            // Insertion order follows actual consumer, owned region and declaration order, never ranking.
            budget.Tick(); if (validParameter) { result.ActiveParameter = parameter; }
            return result;
        }
        private static void Charge(string text, GuardedCallBudget budget)
        { foreach (char c in text) { budget.Tick(); } }
    }
}
