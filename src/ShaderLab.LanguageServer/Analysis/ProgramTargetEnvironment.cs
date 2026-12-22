using System.Collections.Generic;
using System.Linq;
using System.Threading;
using ShaderLab.Syntax.Hlsl;

namespace ShaderLab.LanguageServer.Analysis
{
    // Unity target is a compiler input, not a textual define at the pragma's position.
    internal static class ProgramTargetEnvironment
    {
        internal static int? Target(IEnumerable<HlslSource> segments, CancellationToken token, out bool hasIncludes)
        {
            int? target = null; bool unsafeTarget = false; hasIncludes = false;
            foreach (var source in segments)
            {
                token.ThrowIfCancellationRequested();
                var lex = HlslLexer.Lex(source, token);
                if (lex.Diagnostics.Count != 0) { unsafeTarget = true; }
                int depth = 0;
                foreach (var directive in lex.Directives)
                {
                    token.ThrowIfCancellationRequested();
                    if (directive.Name is "if" or "ifdef" or "ifndef") { depth++; }
                    if (directive.Name == "endif") { depth--; }
                    if (directive.Name == "include") { hasIncludes = true; }
                    if (directive.Name == "include_with_pragmas") { unsafeTarget = true; }
                    if (directive.Name != "pragma") { continue; }
                    string text = source.Document.Text.Substring(directive.ArgumentsSpan.Start, directive.ArgumentsSpan.Length);
                    // Continuations are deliberately not interpreted by this bounded metadata reader.
                    if (text.Contains('\\')) { unsafeTarget = true; continue; }
                    var args = HlslLexer.Lex(new ShaderLab.Text.TextSnapshot(text, 0), token);
                    var words = args.Tokens.Where(t => t.Kind != HlslTokenKind.EndOfFile).Select(t => t.Text).ToArray();
                    if (words.Length == 0) { continue; }
                    // Unknown compiler directives may raise effective requirements too.
                    if (words[0] != "target")
                    {
                        if (words[0] is not ("vertex" or "fragment" or "multi_compile" or "shader_feature" or "multi_compile_instancing")) { unsafeTarget = true; }
                        continue;
                    }
                    int? value = words.Length == 2 ? words[1] switch
                    { "2.0" => 20, "2.5" => 25, "3.0" => 30, "3.5" => 35, "4.0" => 40, "4.5" => 45, "4.6" => 46, "5.0" => 50, _ => null } : null;
                    if (depth != 0 || value == null || target != null && target != value || args.Diagnostics.Count != 0) { unsafeTarget = true; }
                    target = value;
                }
                if (depth != 0) { unsafeTarget = true; }
            }
            return unsafeTarget ? null : target;
        }
        internal static bool HasModifier(HlslSource source, CancellationToken token)
        {
            var lex = HlslLexer.Lex(source, token);
            // Dependency pragmas are not interpreted here: any pragma prevents target inference.
            return lex.Diagnostics.Count != 0 || lex.Directives.Any(d => d.Name is "pragma" or "include_with_pragmas");
        }
    }
}
