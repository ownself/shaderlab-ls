using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Text;

namespace ShaderLab.Preprocessing
{
    public enum ProgramKeywordInventoryStatus { CertifiedUnconditional, CertifiedConditional, Fallback, Invalid, BudgetExceeded }
    public sealed record ProgramKeywordDirective(int Segment, TextSpan Span, IReadOnlyList<string> Words, bool Conditional);
    /// <summary>Syntax-only host keyword inventory; never determines execution or include metadata.</summary>
    public sealed class ProgramKeywordInventory
    {
        private ProgramKeywordInventory(ProgramKeywordInventoryStatus status, List<ProgramKeywordDirective> directives, long inputUnits, bool hasDependencies)
        { Status = status; Directives = directives.AsReadOnly(); InputUnits = inputUnits; HasDependencies = hasDependencies; }
        public ProgramKeywordInventoryStatus Status { get; }
        public IReadOnlyList<ProgramKeywordDirective> Directives { get; }
        public long InputUnits { get; }
        public bool HasDependencies { get; }
        public static bool IsKeywordVariantPragma(string head)
        {
            if (string.IsNullOrEmpty(head)) { return false; }
            foreach (string family in new[] { "multi_compile", "shader_feature", "dynamic_branch" })
            {
                if (!head.StartsWith(family, StringComparison.Ordinal)) { continue; }
                string rest = head.Substring(family.Length);
                if (rest.StartsWith("_local", StringComparison.Ordinal)) { rest = rest.Substring(6); }
                if (rest is "" or "_vertex" or "_fragment" or "_hull" or "_domain" or "_geometry" or "_raytracing")
                { return true; }
            }
            return false;
        }
        public static ProgramKeywordInventory Read(HlslSource[] sources, DefineContinuationPolicy policy, CancellationToken token)
        {
            var groups = new List<ProgramKeywordDirective>();
            long input = 0; int count = 0; bool conditional = false, dependencies = false, hasIncludeWithPragmas = false;
            ProgramKeywordInventory Result(ProgramKeywordInventoryStatus status) => new(status, groups, input, dependencies);
            for (int segment = 0; segment < sources.Length; segment++)
            {
                token.ThrowIfCancellationRequested();
                var source = sources[segment]; input += source.ContentSpan.Length;
                if (input > 8 * 1024 * 1024) { return Result(ProgramKeywordInventoryStatus.BudgetExceeded); }
                var directives = ConditionalDirective.Read(source, "metadata-inventory", token, out _, out var status, policy);
                if (status != GuardedAnalysisStatus.Accepted) { return Result(ProgramKeywordInventoryStatus.Fallback); }
                int depth = 0;
                foreach (var directive in directives)
                {
                    token.ThrowIfCancellationRequested();
                    if (++count > 4096) { return Result(ProgramKeywordInventoryStatus.BudgetExceeded); }
                    dependencies |= directive.Name is "include" or "include_with_pragmas";
                    if (directive.Name == "include_with_pragmas") { hasIncludeWithPragmas = true; }
                    if (directive.Name is "if" or "ifdef" or "ifndef") { depth++; }
                    else if (directive.Name == "endif") { if (--depth < 0) { return Result(ProgramKeywordInventoryStatus.Fallback); } }
                    else if (directive.Name is "else" or "elif") { if (depth == 0) { return Result(ProgramKeywordInventoryStatus.Fallback); } }
                    if (directive.Name != "pragma") { continue; }
                    var words = MacroEnvironment.Tokenize(directive.Arguments, "metadata-inventory", token).Select(t => t.Text).ToArray();
                    if (words.Length == 0 || !IsKeywordVariantPragma(words[0])) { continue; }
                    conditional |= depth != 0;
                    if (words.Length < 2 || words.Length > 129) { return Result(ProgramKeywordInventoryStatus.Invalid); }
                    if (groups.Count >= 128) { return Result(ProgramKeywordInventoryStatus.BudgetExceeded); }
                    groups.Add(new ProgramKeywordDirective(segment, directive.Token.Span, Array.AsReadOnly(words), depth != 0));
                }
                // The execution engine starts each host segment with its own conditional stack.
                if (depth != 0) { return Result(ProgramKeywordInventoryStatus.Fallback); }
            }
            if (hasIncludeWithPragmas) { return Result(ProgramKeywordInventoryStatus.Fallback); }
            return Result(conditional ? ProgramKeywordInventoryStatus.CertifiedConditional : ProgramKeywordInventoryStatus.CertifiedUnconditional);
        }
    }
}
