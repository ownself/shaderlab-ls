using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace ShaderLab.Preprocessing
{
    public sealed class ConditionalMacroBinding
    {
        internal ConditionalMacroBinding(PresenceCondition condition, MacroDefinition? definition)
        { Condition = condition; Definition = definition; }
        public PresenceCondition Condition { get; }
        // null means explicit undef, not an unconfigured external macro.
        public MacroDefinition? Definition { get; }
    }
    /// <summary>One shared macro table; conditional writes mask only overlapping previous bindings.</summary>
    public sealed class ConditionalMacroBindings
    {
        private readonly PresenceConditions conditions;
        private readonly Dictionary<string, List<ConditionalMacroBinding>> bindings = new Dictionary<string, List<ConditionalMacroBinding>>(StringComparer.Ordinal);
        private readonly int maximumAlternatives;
        private readonly List<(string Name, ConditionalMacroBinding Binding)> history = new List<(string, ConditionalMacroBinding)>();
        private readonly Dictionary<string, List<(int Index, ConditionalMacroBinding Binding, ConditionalMacroBinding[] Single)>> historyByName = new Dictionary<string, List<(int, ConditionalMacroBinding, ConditionalMacroBinding[])>>(StringComparer.Ordinal);
        public int Version { get { return history.Count; } }
        internal bool Uses(PresenceConditions arena) { return ReferenceEquals(conditions, arena); }
        public ConditionalMacroBindings(PresenceConditions conditions, int maximumAlternatives = 128)
        {
            this.conditions = conditions ?? throw new ArgumentNullException(nameof(conditions));
            if (maximumAlternatives < 1) { throw new ArgumentOutOfRangeException(nameof(maximumAlternatives)); }
            this.maximumAlternatives = maximumAlternatives;
        }
        public void Define(MacroDefinition definition, PresenceCondition active, CancellationToken cancellation = default)
        { Write(definition.Name.Text, definition, active, cancellation); }
        public void Undefine(string name, PresenceCondition active, CancellationToken cancellation = default)
        { Write(name, null, active, cancellation); }
        private void Write(string name, MacroDefinition? definition, PresenceCondition active, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!MacroEnvironment.Identifier(name)) { throw new ArgumentException("Invalid macro name.", nameof(name)); }
            // Also validates arena ownership, even for an empty table.
            var inactive = conditions.Not(active);
            if (ReferenceEquals(active, conditions.False)) { return; }
            var next = new List<ConditionalMacroBinding>();
            if (bindings.TryGetValue(name, out var previous))
            {
                foreach (var binding in previous)
                {
                    cancellation.ThrowIfCancellationRequested();
                    var remaining = conditions.And(binding.Condition, inactive);
                    if (!ReferenceEquals(remaining, conditions.False)) { next.Add(new ConditionalMacroBinding(remaining, binding.Definition)); }
                }
            }
            next.Add(new ConditionalMacroBinding(active, definition));
            if (next.Count > maximumAlternatives) { throw new GuardedAnalysisException(GuardedAnalysisStatus.BudgetExceeded, "Conditional macro alternative budget exceeded."); }
            cancellation.ThrowIfCancellationRequested();
            if (history.Count >= 16384) { throw new GuardedAnalysisException(GuardedAnalysisStatus.BudgetExceeded, "Conditional macro history budget exceeded."); }
            int historyIndex = history.Count;
            var recorded = new ConditionalMacroBinding(active, definition);
            history.Add((name, recorded));
            if (!historyByName.TryGetValue(name, out var nameEntries))
            {
                nameEntries = new List<(int, ConditionalMacroBinding, ConditionalMacroBinding[])>(1);
                historyByName[name] = nameEntries;
            }
            nameEntries.Add((historyIndex, recorded, new[] { recorded }));
            bindings[name] = next;
        }
        public IReadOnlyList<ConditionalMacroBinding> AtVersion(string name, int version, CancellationToken cancellation = default)
        {
            if (version < 0 || version > history.Count) { throw new ArgumentOutOfRangeException(nameof(version)); }
            cancellation.ThrowIfCancellationRequested();
            if (version == 0 || !historyByName.TryGetValue(name, out var entries)) { return Array.Empty<ConditionalMacroBinding>(); }
            int end = entries.Count - 1;
            while (end >= 0 && entries[end].Index >= version) { end--; }
            if (end < 0) { return Array.Empty<ConditionalMacroBinding>(); }
            if (end == 0) { return entries[0].Single; }
            var result = new List<ConditionalMacroBinding>(); var remaining = conditions.True;
            for (int i = end; i >= 0; i--)
            {
                cancellation.ThrowIfCancellationRequested();
                var binding = entries[i].Binding; var active = conditions.And(remaining, binding.Condition);
                if (!ReferenceEquals(active, conditions.False)) { result.Add(new ConditionalMacroBinding(active, binding.Definition)); }
                remaining = conditions.And(remaining, conditions.Not(binding.Condition));
                if (ReferenceEquals(remaining, conditions.False)) { break; }
                if (result.Count > maximumAlternatives) { throw new GuardedAnalysisException(GuardedAnalysisStatus.BudgetExceeded, "Conditional macro alternative budget exceeded."); }
            }
            return result.AsReadOnly();
        }
        public IReadOnlyList<ConditionalMacroBinding> Get(string name)
        { return bindings.TryGetValue(name, out var values) ? values.AsReadOnly() : Array.Empty<ConditionalMacroBinding>(); }
        public PresenceCondition UnknownRegion(string name)
        {
            var covered = conditions.False;
            foreach (var binding in Get(name)) { covered = conditions.Or(covered, binding.Condition); }
            return conditions.Not(covered);
        }
    }
}
