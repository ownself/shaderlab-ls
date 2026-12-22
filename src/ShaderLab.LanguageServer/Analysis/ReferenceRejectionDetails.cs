using System.Collections.Generic;
using ShaderLab.Preprocessing;
using ShaderLab.Text;
namespace ShaderLab.LanguageServer.Analysis
{
    internal sealed record ReferenceRejectionDetail(string Stage, string Reason, string? Uri = null, TextSpan? Span = null, string? FailureKind = null, string? Condition = null);
    internal sealed class ReferenceRejectionDetails
    {
        internal List<ReferenceRejectionDetail> Items { get; } = new();
        internal void AddRange(IEnumerable<ReferenceRejectionDetail> details)
        {
            foreach (var detail in details)
            {
                if (Items.Count >= 16) { break; }
                if (!Items.Contains(detail)) { Items.Add(detail); }
            }
        }
        // Failure messages and expression atom identities can contain source text: never expose them.
        internal void Add(ConditionalFailureEvent failure)
        {
            int remaining = 32;
            string Present(PresenceCondition node)
            {
                if (--remaining < 0) { return "…"; }
                if (node.Operation == "true" || node.Operation == "false") { return node.Operation; }
                if (node.Operation == "not") { return "!(" + Present(node.Left!) + ")"; }
                if (node.Operation == "and" || node.Operation == "or")
                { return "(" + Present(node.Left!) + (node.Operation == "and" ? " && " : " || ") + Present(node.Right!) + ")"; }
                const string prefix = "atom:external-defined:";
                if (node.Operation.StartsWith(prefix, System.StringComparison.Ordinal))
                {
                    string name = node.Operation[prefix.Length..];
                    if (name.Length <= 64 && System.Text.RegularExpressions.Regex.IsMatch(name, "^[A-Za-z_][A-Za-z0-9_]*$"))
                    { return "defined(" + name + ")"; }
                }
                return "predicate#" + node.Id;
            }
            string condition = Present(failure.Condition);
            var item = new ReferenceRejectionDetail("preprocessing", "Conditional domain excluded", failure.Uri,
                failure.Span, failure.Kind.ToString(), condition.Length > 256 ? condition[..255] + "…" : condition);
            if (Items.Count < 16 && !Items.Contains(item)) { Items.Add(item); }
        }
        internal void Add(GuardedRejectionDetail detail)
        {
            var item = new ReferenceRejectionDetail(detail.Stage, detail.Reason.Length > 256 ? detail.Reason[..256] : detail.Reason,
                detail.Uri, detail.Span);
            if (Items.Count < 16 && !Items.Contains(item)) { Items.Add(item); }
        }
        internal void AddSourceAdmission(int measured, int limit) =>
            Add("sourceAdmission", "Source UTF-16 units=" + measured + ", limit=" + limit + "; source exceeds configured admission limit.");
        internal void Add(string stage, string reason)
        {
            var item = new ReferenceRejectionDetail(stage, reason.Length > 256 ? reason[..256] : reason);
            if (Items.Count < 16 && !Items.Contains(item)) { Items.Add(item); }
        }
    }
}
