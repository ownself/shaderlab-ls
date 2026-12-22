using System;
using System.Collections.Generic;
using System.Threading;

namespace ShaderLab.Preprocessing
{
    public sealed class ConditionalOutputFragment
    {
        internal ConditionalOutputFragment(PresenceCondition condition, IReadOnlyList<MacroToken> tokens, string includeInstance, int macroVersion)
        { Condition = condition; Tokens = tokens; IncludeInstance = includeInstance; MacroVersion = macroVersion; }
        public int MacroVersion { get; }
        public PresenceCondition Condition { get; }
        public IReadOnlyList<MacroToken> Tokens { get; }
        // Same file included at different positions/environments need not have the same identity.
        public string IncludeInstance { get; }
    }
    /// <summary>Ordered guarded fragments. This is not a flattened HLSL program.</summary>
    public sealed class ConditionalOutput
    {
        private readonly PresenceConditions conditions;
        private readonly List<ConditionalOutputFragment> fragments = new List<ConditionalOutputFragment>();
        private readonly int maximumTokens;
        private int tokens;
        private int events;
        internal void ChargeEvent(CancellationToken cancellation)
        { cancellation.ThrowIfCancellationRequested(); if (++events > 16384) { throw new GuardedAnalysisException(GuardedAnalysisStatus.BudgetExceeded, "Conditional output event budget exceeded."); } }
        public ConditionalOutput(PresenceConditions conditions, int maximumTokens = 100000)
        {
            this.conditions = conditions ?? throw new ArgumentNullException(nameof(conditions));
            if (maximumTokens < 1) { throw new ArgumentOutOfRangeException(nameof(maximumTokens)); }
            this.maximumTokens = maximumTokens;
        }
        public IReadOnlyList<ConditionalOutputFragment> Fragments { get { return fragments.AsReadOnly(); } }
        public void Append(PresenceCondition condition, IEnumerable<MacroToken> source, string includeInstance, CancellationToken cancellation = default, int macroVersion = 0)
        {
            cancellation.ThrowIfCancellationRequested();
            if (macroVersion < 0) { throw new ArgumentOutOfRangeException(nameof(macroVersion)); }
            conditions.And(condition, conditions.True); // Ownership validation.
            if (ReferenceEquals(condition, conditions.False)) { return; }
            if (fragments.Count >= 16384) { throw new GuardedAnalysisException(GuardedAnalysisStatus.BudgetExceeded, "Conditional output fragment budget exceeded."); }
            var copy = new List<MacroToken>();
            foreach (var token in source)
            {
                cancellation.ThrowIfCancellationRequested();
                if (tokens + copy.Count >= maximumTokens) { throw new GuardedAnalysisException(GuardedAnalysisStatus.BudgetExceeded, "Conditional output token budget exceeded."); }
                copy.Add(token);
            }
            if (copy.Count == 0) { return; }
            cancellation.ThrowIfCancellationRequested();
            tokens += copy.Count;
            ChargeEvent(cancellation);
            fragments.Add(new ConditionalOutputFragment(condition, copy.AsReadOnly(), includeInstance, macroVersion));
        }
    }
}
