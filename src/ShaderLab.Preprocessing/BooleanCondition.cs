using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace ShaderLab.Preprocessing
{
    /// <summary>Small propositional fragment after macro expansion; unsupported integer syntax stays unknown.</summary>
    internal sealed class BooleanCondition
    {
        private readonly HashSet<string> dependencies = new HashSet<string>(StringComparer.Ordinal);
        private bool incompleteDependencies;
        internal bool DependsOn(string name) { return incompleteDependencies || dependencies.Contains(name); }
        private readonly string operation;
        private readonly BooleanCondition? left;
        private readonly BooleanCondition? right;
        private BooleanCondition(string operation, BooleanCondition? left = null, BooleanCondition? right = null)
        { this.operation = operation; this.left = left; this.right = right; }
        internal IEnumerable<string> Names()
        {
            if (left == null) { if (operation != "0" && operation != "1") { yield return operation; } yield break; }
            foreach (string name in left.Names()) { yield return name; }
            if (right != null) { foreach (string name in right.Names()) { yield return name; } }
        }
        internal bool Evaluate(IReadOnlyDictionary<string, bool> values)
        {
            if (operation == "!") { return !left!.Evaluate(values); }
            if (operation == "&&") { return left!.Evaluate(values) && right!.Evaluate(values); }
            if (operation == "||") { return left!.Evaluate(values) || right!.Evaluate(values); }
            return operation == "1" || operation != "0" && values[operation];
        }
        internal static BooleanCondition? Parse(string expression, MacroEnvironment environment, bool undefinedIsZero, CancellationToken cancellation)
        {
            try
            {
                var raw = MacroEnvironment.Tokenize(expression, "condition", cancellation);
                var input = new List<MacroToken>();
                for (int i = 0; i < raw.Count; i++)
                {
                    cancellation.ThrowIfCancellationRequested();
                    var token = raw[i];
                    if (token.Text != "defined") { input.Add(token); continue; }
                    bool bracket = i + 1 < raw.Count && raw[i + 1].Text == "(";
                    if (bracket) { i++; }
                    if (++i >= raw.Count || !MacroEnvironment.Identifier(raw[i].Text)) { return null; }
                    string name = raw[i].Text;
                    if (bracket && (++i >= raw.Count || raw[i].Text != ")")) { return null; }
                    string atom = environment.IsDefined(name) ? "1" : undefinedIsZero || environment.IsExplicitlyUndefined(name) ? "0" : "@defined:" + name;
                    input.Add(new MacroToken(atom, token.Uri, token.Span));
                }
                var observed = new HashSet<string>(StringComparer.Ordinal);
                var previousObserver = environment.ObservedExpansionNames;
                MacroExpansionResult expanded;
                try
                {
                    environment.ObservedExpansionNames = observed;
                    expanded = environment.Expand(input, cancellation, 10000);
                }
                finally { environment.ObservedExpansionNames = previousObserver; }
                if (expanded.Limitations.Count != 0 || expanded.Tokens.Count > 256) { return null; }
                var tokens = expanded.Tokens.Select(t => environment.IsExplicitlyUndefined(t.Text) || undefinedIsZero && MacroEnvironment.Identifier(t.Text) ? "0" : t.Text).ToList();
                int position = 0;
                BooleanCondition? Read(int minimum, int depth)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (depth > 32 || position >= tokens.Count) { return null; }
                    string token = tokens[position++]; BooleanCondition? result;
                    if (token == "!") { var operand = Read(2, depth + 1); result = operand == null ? null : new BooleanCondition("!", operand); }
                    else if (token == "(")
                    { result = Read(0, depth + 1); if (position >= tokens.Count || tokens[position++] != ")") { return null; } }
                    else if (token == "0" || token == "1" || MacroEnvironment.Identifier(token) || token.StartsWith("@defined:", StringComparison.Ordinal)) { result = new BooleanCondition(token); }
                    else { return null; }
                    while (result != null && position < tokens.Count)
                    {
                        string op = tokens[position]; int precedence = op == "||" ? 0 : op == "&&" ? 1 : -1;
                        if (precedence < minimum) { break; }
                        position++; var operand = Read(precedence + 1, depth + 1);
                        if (operand == null) { return null; }
                        result = new BooleanCondition(op, result, operand);
                    }
                    return result;
                }
                var condition = Read(0, 0);
                if (position != tokens.Count || condition == null) { return null; }
                condition.dependencies.UnionWith(observed);
                // Raw operands include defined names and unexpanded function arguments.
                // Expanded provenance includes aliases consumed during rescanning.
                foreach (var token in raw.Concat(expanded.Tokens))
                {
                    if (token.Origins.Count >= 64) { condition.incompleteDependencies = true; }
                    if (MacroEnvironment.Identifier(token.Text)) { condition.dependencies.Add(token.Text); }
                    foreach (var origin in token.Origins)
                    {
                        condition.dependencies.Add(origin.Definition.Text);
                        if (MacroEnvironment.Identifier(origin.Call.Text)) { condition.dependencies.Add(origin.Call.Text); }
                    }
                }
                return condition;
            }
            catch (ArgumentException) { return null; }
        }
    }
}
