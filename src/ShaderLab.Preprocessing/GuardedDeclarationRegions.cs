using System;
using System.Collections.Generic;
using System.Threading;

namespace ShaderLab.Preprocessing
{
    public sealed class GuardedDeclarationRegions
    {
        private GuardedDeclarationRegions(List<ConditionalOutputFragment> regions, List<string> limitations)
        { Regions = regions.AsReadOnly(); Limitations = limitations.AsReadOnly(); }
        public IReadOnlyList<ConditionalOutputFragment> Regions { get; }
        public IReadOnlyList<string> Limitations { get; }
        /// <summary>Lexical candidate regions only; expanded syntax must pass a separate completeness gate.</summary>
        public static GuardedDeclarationRegions Build(ConditionalOutput output, CancellationToken cancellation = default)
        {
            var regions = new List<ConditionalOutputFragment>(); var limitations = new List<string>();
            foreach (var fragment in output.Fragments)
            {
                cancellation.ThrowIfCancellationRequested();
                var tokens = new List<MacroToken>(); int braces = 0, parentheses = 0, brackets = 0;
                bool invalid = false;
                foreach (var token in fragment.Tokens)
                {
                    cancellation.ThrowIfCancellationRequested(); tokens.Add(token);
                    if (tokens.Count > 16384) { limitations.Add("Declaration region token budget exceeded."); invalid = true; break; }
                    if (token.Text == "{") { braces++; }
                    else if (token.Text == "}") { braces--; }
                    else if (token.Text == "(") { parentheses++; }
                    else if (token.Text == ")") { parentheses--; }
                    else if (token.Text == "[") { brackets++; }
                    else if (token.Text == "]") { brackets--; }
                    if (braces < 0 || parentheses < 0 || brackets < 0 || braces > 64 || parentheses > 64 || brackets > 64)
                    { invalid = true; break; }
                    // A closing brace may terminate a function, but also a struct, cbuffer,
                    // or initializer. Keep it until a semicolon or end of this fragment;
                    // the parser can handle consecutive complete declarations together.
                    if (token.Text == ";" && braces == 0 && parentheses == 0 && brackets == 0)
                    {
                        if (regions.Count >= 16384) { limitations.Add("Declaration region count budget exceeded."); invalid = true; break; }
                        regions.Add(new ConditionalOutputFragment(fragment.Condition, tokens.AsReadOnly(), fragment.IncludeInstance, fragment.MacroVersion));
                        tokens = new List<MacroToken>();
                    }
                }
                if (!invalid && tokens.Count > 0 && braces == 0 && parentheses == 0 && brackets == 0 && tokens[tokens.Count - 1].Text == "}")
                {
                    if (regions.Count >= 16384) { limitations.Add("Declaration region count budget exceeded."); break; }
                    regions.Add(new ConditionalOutputFragment(fragment.Condition, tokens.AsReadOnly(), fragment.IncludeInstance, fragment.MacroVersion));
                }
                else if (invalid || tokens.Count != 0)
                { limitations.Add("Conditional or macro syntax crosses a declaration region boundary at " + fragment.IncludeInstance + ": " + string.Join(" ", System.Linq.Enumerable.Take(System.Linq.Enumerable.Select(tokens, t => t.Text), 16))); }
                if (limitations.Count >= 64) { break; }
            }
            return new GuardedDeclarationRegions(regions, limitations);
        }
    }
}
