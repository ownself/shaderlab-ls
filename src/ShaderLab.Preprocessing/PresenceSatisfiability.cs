using System;
using System.Collections.Generic;
using System.Threading;

namespace ShaderLab.Preprocessing
{
    /// <summary>Bounded Tseitin encoding and unit propagation; unknown on work exhaustion.</summary>
    internal static class PresenceSatisfiability
    {
        internal static bool? Check(PresenceCondition root, CancellationToken cancellation, int maximumAtoms, Action? queryWork = null)
        {
            var clauses = new List<int[]>(); var ids = new Dictionary<int, int>();
            var pending = new Stack<PresenceCondition>(); pending.Push(root); int atoms = 0;
            void ChargeClause(int[] clause)
            {
                queryWork?.Invoke();
                if (queryWork != null) { foreach (int literal in clause) { queryWork(); } }
                clauses.Add(clause);
            }
            int Id(PresenceCondition node)
            { queryWork?.Invoke(); if (!ids.TryGetValue(node.Id, out int id)) { id = ids.Count + 1; ids.Add(node.Id, id); } return id; }
            var seen = new HashSet<int>();
            while (pending.Count != 0)
            {
                cancellation.ThrowIfCancellationRequested(); queryWork?.Invoke(); var node = pending.Pop();
                if (!seen.Add(node.Id)) { continue; }
                int value = Id(node);
                if (node.Operation == "true") { ChargeClause(new[] { value }); }
                else if (node.Operation == "false") { ChargeClause(new[] { -value }); }
                else if (node.Left == null) { if (++atoms > maximumAtoms) { return null; } }
                else
                {
                    int left = Id(node.Left); pending.Push(node.Left);
                    if (node.Operation == "not")
                    { ChargeClause(new[] { -value, -left }); ChargeClause(new[] { value, left }); }
                    else
                    {
                        int right = Id(node.Right!); pending.Push(node.Right!);
                        if (node.Operation == "and")
                        { ChargeClause(new[] { -value, left }); ChargeClause(new[] { -value, right }); ChargeClause(new[] { value, -left, -right }); }
                        else
                        { ChargeClause(new[] { value, -left }); ChargeClause(new[] { value, -right }); ChargeClause(new[] { -value, left, right }); }
                    }
                }
            }
            ChargeClause(new[] { Id(root) }); int work = 0;
            bool? Search(sbyte[] assignment, int depth)
            {
                cancellation.ThrowIfCancellationRequested(); queryWork?.Invoke();
                if (depth > maximumAtoms) { return null; }
                bool changed;
                do
                {
                    queryWork?.Invoke(); changed = false;
                    foreach (var clause in clauses)
                    {
                        queryWork?.Invoke();
                        if (++work > 200000) { return null; }
                        cancellation.ThrowIfCancellationRequested();
                        bool satisfied = false; int unknown = 0, last = 0;
                        foreach (int literal in clause)
                        {
                            queryWork?.Invoke();
                            sbyte value = assignment[Math.Abs(literal)];
                            if (value == 0) { unknown++; last = literal; }
                            else if (value == (literal > 0 ? 1 : -1)) { satisfied = true; break; }
                        }
                        if (satisfied) { continue; }
                        if (unknown == 0) { return false; }
                        if (unknown == 1) { assignment[Math.Abs(last)] = (sbyte)(last > 0 ? 1 : -1); changed = true; }
                    }
                } while (changed);
                int choice = 0;
                foreach (var clause in clauses)
                {
                    queryWork?.Invoke(); bool satisfied = false;
                    foreach (int literal in clause) { queryWork?.Invoke(); if (assignment[Math.Abs(literal)] == (literal > 0 ? 1 : -1)) { satisfied = true; break; } }
                    if (satisfied) { continue; }
                    foreach (int literal in clause) { queryWork?.Invoke(); if (assignment[Math.Abs(literal)] == 0) { choice = Math.Abs(literal); break; } }
                    if (choice != 0) { break; }
                }
                if (choice == 0) { return true; }
                if (queryWork != null) { foreach (sbyte value in assignment) { queryWork(); } }
                var fork = (sbyte[])assignment.Clone(); fork[choice] = -1; bool? first = Search(fork, depth + 1);
                if (first == true) { return true; }
                assignment[choice] = 1; bool? second = Search(assignment, depth + 1);
                return second == true ? true : first == false && second == false ? false : null;
            }
            return Search(new sbyte[ids.Count + 1], 0);
        }
    }
}
