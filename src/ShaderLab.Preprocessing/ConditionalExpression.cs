using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;

namespace ShaderLab.Preprocessing
{
    /// <summary>Bounded integer expression evaluator. null means unknown, not false.</summary>
    public static class ConditionalExpression
    {
        public static bool? Evaluate(string expression, MacroEnvironment environment, bool undefinedIsZero = false, CancellationToken cancellation = default)
        {
            try
            {
                var input = MacroEnvironment.Tokenize(expression, "condition", cancellation);
                List<MacroToken> substituted = new List<MacroToken>();
                for (int i = 0; i < input.Count; i++)
                {
                    cancellation.ThrowIfCancellationRequested();
                    MacroToken token = input[i];
                    if (token.Text != "defined")
                    { substituted.Add(environment.IsExplicitlyUndefined(token.Text) ? new MacroToken("0", token.Uri, token.Span) : token); continue; }
                    bool parenthesized = i + 1 < input.Count && input[i + 1].Text == "(";
                    if (parenthesized) { i++; }
                    if (++i >= input.Count || !MacroEnvironment.Identifier(input[i].Text)) { return null; }
                    string name = input[i].Text;
                    if (parenthesized && (++i >= input.Count || input[i].Text != ")")) { return null; }
                    string value = environment.IsDefined(name) ? "1" : undefinedIsZero || environment.IsExplicitlyUndefined(name) ? "0" : "@unknown-defined";
                    substituted.Add(new MacroToken(value, token.Uri, token.Span));
                }
                var expanded = environment.Expand(substituted, cancellation, 10000);
                if (expanded.Limitations.Count != 0 || expanded.Tokens.Count > 4096) { return null; }
                var normalized = expanded.Tokens.Select(t => environment.IsExplicitlyUndefined(t.Text) ? new MacroToken("0", t.Uri, t.Span) : t).ToList();
                var parser = new Parser(normalized, undefinedIsZero, cancellation);
                long? result = parser.Expression(0, 0);
                return parser.Complete && result.HasValue ? result.Value != 0 : null;
            }
            catch (ArgumentException) { return null; }
        }
        private sealed class Parser
        {
            private readonly IReadOnlyList<MacroToken> tokens; private readonly bool zero; private readonly CancellationToken cancellation;
            private int position;
            public Parser(IReadOnlyList<MacroToken> tokens, bool zero, CancellationToken cancellation) { this.tokens = tokens; this.zero = zero; this.cancellation = cancellation; }
            public bool Complete { get { return position == tokens.Count; } }
            private bool Take(string text) { if (position < tokens.Count && tokens[position].Text == text) { position++; return true; } return false; }
            public long? Expression(int minimum, int depth)
            {
                cancellation.ThrowIfCancellationRequested();
                if (depth > 64 || position == tokens.Count) { return null; }
                long? left;
                if (Take("!")) { var x = Expression(11, depth + 1); left = x.HasValue ? x == 0 ? 1 : 0 : null; }
                else if (Take("~")) { left = ~Expression(11, depth + 1); }
                else if (Take("-")) { left = unchecked(-Expression(11, depth + 1)); }
                else if (Take("+")) { left = Expression(11, depth + 1); }
                else if (Take("(")) { left = Expression(0, depth + 1); if (!Take(")")) { position = tokens.Count + 1; return null; } }
                else
                {
                    string text = tokens[position++].Text; string digits = text.TrimEnd('u', 'U', 'l', 'L');
                    if (digits.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) { left = long.TryParse(digits.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out long hex) ? hex : null; }
                    else if (digits.Length > 1 && digits[0] == '0' && digits.All(c => c >= '0' && c <= '7'))
                    { long octal = 0; foreach (char c in digits) { octal = unchecked(octal * 8 + c - '0'); } left = octal; }
                    else if (long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out long number)) { left = number; }
                    else { left = zero && MacroEnvironment.Identifier(text) ? 0 : null; }
                }
                while (position < tokens.Count)
                {
                    string op = tokens[position].Text; int precedence = Precedence(op);
                    if (precedence < minimum) { break; }
                    position++; long? right = Expression(precedence + 1, depth + 1);
                    if (op == "&&") { left = left == 0 || right == 0 ? 0 : left.HasValue && right.HasValue ? 1 : null; continue; }
                    if (op == "||") { left = left.HasValue && left != 0 || right.HasValue && right != 0 ? 1 : left == 0 && right == 0 ? 0 : null; continue; }
                    if (!left.HasValue || !right.HasValue) { left = null; continue; }
                    long a = left.Value, b = right.Value;
                    left = op switch {
                        "+" => unchecked(a + b), "-" => unchecked(a - b), "*" => unchecked(a * b),
                        "/" => b == 0 || a == long.MinValue && b == -1 ? null : a / b,
                        "%" => b == 0 || a == long.MinValue && b == -1 ? null : a % b,
                        "<<" => b < 0 || b >= 64 ? null : a << (int)b, ">>" => b < 0 || b >= 64 ? null : a >> (int)b,
                        "<" => a < b ? 1 : 0, ">" => a > b ? 1 : 0, "<=" => a <= b ? 1 : 0, ">=" => a >= b ? 1 : 0,
                        "==" => a == b ? 1 : 0, "!=" => a != b ? 1 : 0, "&" => a & b, "|" => a | b, "^" => a ^ b, _ => null };
                }
                return left;
            }
            private static int Precedence(string op)
            { return op switch { "||" => 0, "&&" => 1, "|" => 2, "^" => 3, "&" => 4, "==" or "!=" => 5, "<" or ">" or "<=" or ">=" => 6, "<<" or ">>" => 7, "+" or "-" => 8, "*" or "/" or "%" => 9, _ => -1 }; }
        }
    }
}
