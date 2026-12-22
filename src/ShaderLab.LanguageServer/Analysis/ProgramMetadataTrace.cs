using System;
using System.Collections.Generic;
using System.Threading;
using ShaderLab.Preprocessing;

namespace ShaderLab.LanguageServer.Analysis
{
    // Exact ordinal identities, not hashes. Shared strings are charged once across
    // both passes; each retained record is charged eight32-bit fields (16 UTF-16 units).
    internal sealed class ProgramMetadataTrace
    {
        internal const int MaximumEvents = 16384;
        internal const int MaximumUnits = 2 * 1024 * 1024;
        internal const long MaximumInputUnits = 8 * 1024 * 1024;
        internal sealed class BudgetExceeded : ArgumentException
        {
            internal BudgetExceeded(string message) : base(message) { }
        }
        internal readonly record struct Item(int Uri, int Start, int Length, int Instance, int Name, int Path, bool Active, bool WithPragmas);
        private readonly Dictionary<string, int> strings = new(StringComparer.Ordinal);
        private readonly CancellationToken token;
        private readonly int maximumEvents, maximumUnits;
        internal int Events { get; private set; }
        internal long StringUnits { get; private set; }
        internal long RecordUnits => (long)Events * 16;
        internal long InputUnits { get; private set; }
        // Measurement only: v4's duplicated textual payload, never retained.
        internal long RepeatedUnits { get; private set; }
        internal ProgramMetadataTrace(CancellationToken token, int maximumEvents = MaximumEvents, int maximumUnits = MaximumUnits)
        { this.token = token; this.maximumEvents = maximumEvents; this.maximumUnits = maximumUnits; }
        internal string Counters(string stage, int pass) => "Editor metadata budget: stage=" + stage + ",pass=" + pass
            + ",events=" + Events + "/" + maximumEvents + ",strings=" + strings.Count + ",stringUnits=" + StringUnits
            + ",recordUnits=" + RecordUnits + ",limit=" + maximumUnits + ",input=" + InputUnits + "/" + MaximumInputUnits;
        private int Intern(string value, int pass)
        {
            token.ThrowIfCancellationRequested();
            if (strings.TryGetValue(value, out int id)) { return id; }
            StringUnits += value.Length;
            if (StringUnits + RecordUnits > maximumUnits) { throw new BudgetExceeded(Counters("trace", pass)); }
            id = strings.Count; strings.Add(value, id); return id;
        }
        internal void ChargeInventory(long units)
        {
            token.ThrowIfCancellationRequested();
            InputUnits += units;
            if (InputUnits > MaximumInputUnits) { throw new BudgetExceeded(Counters("inventory", 0)); }
        }
        internal Item Add(GuardedDirectiveObservation observation, bool active, int pass)
        {
            token.ThrowIfCancellationRequested();
            Events++;
            if (observation.Name == "source") { InputUnits += observation.Span.Length; }
            if (Events > maximumEvents) { throw new BudgetExceeded(Counters("events", pass)); }
            if (InputUnits > MaximumInputUnits) { throw new BudgetExceeded(Counters("input", pass)); }
            if (StringUnits + RecordUnits > maximumUnits) { throw new BudgetExceeded(Counters("trace", pass)); }
            string path = observation.Name == "resolvedInclude" ? observation.Argument : "";
            RepeatedUnits += observation.Uri.Length + observation.Instance.Length + observation.Name.Length + path.Length
                + observation.Span.Start.ToString(System.Globalization.CultureInfo.InvariantCulture).Length
                + observation.Span.Length.ToString(System.Globalization.CultureInfo.InvariantCulture).Length
                + 8 + (active ? 4 : 5) + (observation.WithPragmas ? 4 : 5) + (path.Length == 0 ? 0 : 1);
            return new Item(Intern(observation.Uri, pass), observation.Span.Start, observation.Span.Length,
                Intern(observation.Instance, pass), Intern(observation.Name, pass), Intern(path, pass), active, observation.WithPragmas);
        }
        internal bool Same(IReadOnlyList<Item> baseline, IReadOnlyList<Item> validation)
        {
            token.ThrowIfCancellationRequested();
            if (baseline.Count != validation.Count) { return false; }
            for (int i = 0; i < baseline.Count; i++) { token.ThrowIfCancellationRequested(); if (baseline[i] != validation[i]) { return false; } }
            return true;
        }
    }
}
