using System;
using System.Collections.Generic;
using System.Threading;

namespace ShaderLab.Preprocessing
{
    /// <summary>Immutable shared Boolean DAG. Identity is local to its owning condition arena.</summary>
    public sealed class PresenceCondition
    {
        internal PresenceCondition(int id, string operation, PresenceCondition? left, PresenceCondition? right)
        { Id = id; Operation = operation; Left = left; Right = right; }
        public int Id { get; }
        public string Operation { get; }
        public PresenceCondition? Left { get; }
        public PresenceCondition? Right { get; }
    }

    /// <summary>Per-analysis arena, not a global cache. No variant enumeration.</summary>
    public sealed class PresenceConditions
    {
        private readonly Dictionary<(string, int, int), PresenceCondition> nodes = new Dictionary<(string, int, int), PresenceCondition>();
        private readonly int maximumNodes;
        public PresenceConditions(int maximumNodes = 16384)
        {
            if (maximumNodes < 2) { throw new ArgumentOutOfRangeException(nameof(maximumNodes)); }
            this.maximumNodes = maximumNodes;
            False = Intern("false", null, null); True = Intern("true", null, null);
        }
        public PresenceCondition False { get; }
        public PresenceCondition True { get; }
        public int Count { get { return nodes.Count; } }
        private PresenceCondition Intern(string operation, PresenceCondition? left, PresenceCondition? right)
        {
            var key = (operation, left?.Id ?? -1, right?.Id ?? -1);
            if (nodes.TryGetValue(key, out PresenceCondition? old)) { return old; }
            if (nodes.Count >= maximumNodes) { throw new GuardedAnalysisException(GuardedAnalysisStatus.BudgetExceeded, "Presence condition node budget exceeded."); }
            var result = new PresenceCondition(nodes.Count, operation, left, right); nodes.Add(key, result); return result;
        }
        private void Check(PresenceCondition condition)
        {
            if (!nodes.TryGetValue((condition.Operation, condition.Left?.Id ?? -1, condition.Right?.Id ?? -1), out var owned) || !ReferenceEquals(owned, condition))
            { throw new ArgumentException("Condition belongs to another analysis.", nameof(condition)); }
        }
        public PresenceCondition Atom(string identity)
        {
            if (string.IsNullOrEmpty(identity)) { throw new ArgumentException("Expected stable predicate identity.", nameof(identity)); }
            return Intern("atom:" + identity, null, null);
        }
        public PresenceCondition Not(PresenceCondition condition)
        {
            Check(condition);
            if (ReferenceEquals(condition, True)) { return False; }
            if (ReferenceEquals(condition, False)) { return True; }
            if (condition.Operation == "not") { return condition.Left!; }
            return Intern("not", condition, null);
        }
        public PresenceCondition And(PresenceCondition left, PresenceCondition right) { return Combine(left, right, true); }
        public PresenceCondition Or(PresenceCondition left, PresenceCondition right) { return Combine(left, right, false); }
        private PresenceCondition Combine(PresenceCondition left, PresenceCondition right, bool conjunction)
        {
            Check(left); Check(right);
            var absorbing = conjunction ? False : True; var identity = conjunction ? True : False;
            if (ReferenceEquals(left, absorbing) || ReferenceEquals(right, absorbing)) { return absorbing; }
            if (ReferenceEquals(left, identity)) { return right; }
            if (ReferenceEquals(right, identity) || ReferenceEquals(left, right)) { return left; }
            if (left.Operation == "not" && ReferenceEquals(left.Left, right) || right.Operation == "not" && ReferenceEquals(right.Left, left)) { return absorbing; }
            if (left.Id > right.Id) { var temporary = left; left = right; right = temporary; }
            return Intern(conjunction ? "and" : "or", left, right);
        }
        public IReadOnlyList<string> AtomIdentities(PresenceCondition condition, int maximum = 64)
        {
            Check(condition); var result = new List<string>(); var seen = new HashSet<int>(); var pending = new Stack<PresenceCondition>(); pending.Push(condition);
            while (pending.Count != 0 && result.Count < maximum)
            {
                var node = pending.Pop(); if (!seen.Add(node.Id)) { continue; }
                if (node.Left != null) { pending.Push(node.Left); if (node.Right != null) { pending.Push(node.Right); } }
                else if (!ReferenceEquals(node, True) && !ReferenceEquals(node, False)) { result.Add(node.Operation.Substring(5)); }
            }
            return result.AsReadOnly();
        }
        // Optional query-local accounting observes encoding/solver work without changing the
        // ordinary solver's limits or result. Callback exceptions deliberately escape.
        public bool? IsSatisfiable(PresenceCondition condition, CancellationToken cancellation = default, int maximumAtoms = 8, Action? queryWork = null)
        {
            if (maximumAtoms < 1 || maximumAtoms > 64) { throw new ArgumentOutOfRangeException(nameof(maximumAtoms)); }
            Check(condition);
            queryWork?.Invoke();
            if (ReferenceEquals(condition, False)) { return false; }
            if (ReferenceEquals(condition, True)) { return true; }
            return PresenceSatisfiability.Check(condition, cancellation, maximumAtoms, queryWork);
        }

        public bool? Evaluate(PresenceCondition condition, Func<string, bool?> atom, CancellationToken cancellation = default)
        {
            Check(condition); var values = new Dictionary<int, bool?>();
            // Children are created before parents: evaluate iteratively to avoid call-stack depth limits.
            var pending = new Stack<(PresenceCondition Node, bool Ready)>(); pending.Push((condition, false));
            while (pending.Count != 0)
            {
                cancellation.ThrowIfCancellationRequested(); var item = pending.Pop(); var node = item.Node;
                if (values.ContainsKey(node.Id)) { continue; }
                if (!item.Ready && node.Left != null)
                {
                    pending.Push((node, true));
                    if (node.Right != null) { pending.Push((node.Right, false)); }
                    pending.Push((node.Left, false)); continue;
                }
                bool? value;
                if (ReferenceEquals(node, True)) { value = true; }
                else if (ReferenceEquals(node, False)) { value = false; }
                else if (node.Left == null) { value = atom(node.Operation.Substring(5)); }
                else
                {
                    bool? left = values[node.Left.Id]; bool? right = node.Right == null ? null : values[node.Right.Id];
                    value = node.Operation == "not" ? !left : node.Operation == "and" ? left == false || right == false ? false : left == true && right == true ? true : null
                        : left == true || right == true ? true : left == false && right == false ? false : null;
                }
                values.Add(node.Id, value);
            }
            return values[condition.Id];
        }
    }
}
