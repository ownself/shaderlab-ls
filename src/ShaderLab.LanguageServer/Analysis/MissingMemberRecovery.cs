using System.Collections.Generic;
using System.Threading;
using ShaderLab.Syntax.Hlsl;

namespace ShaderLab.LanguageServer.Analysis
{
    // Classification only: never removes diagnostics or upgrades ordinary analysis.
    internal static class MissingMemberRecovery
    {
        internal static HlslNode? Find(HlslParseResult parse, CancellationToken cancellation, int maximumWork = 100000)
        {
            cancellation.ThrowIfCancellationRequested();
            if (parse.Lex.Diagnostics.Count != 0 || parse.Diagnostics.Count != 1) { return null; }
            var diagnostic = parse.Diagnostics[0];
            if (diagnostic.Code != HlslDiagnosticCode.ExpectedToken || diagnostic.Message != "Expected 'member'.") { return null; }
            var pending = new Stack<(HlslNode Node, HlslNode? Parent, bool InFunction)>();
            pending.Push((parse.Root, null, false)); HlslNode? found = null; int missing = 0, work = 0;
            void Tick()
            {
                cancellation.ThrowIfCancellationRequested();
                if (++work > maximumWork) { throw new GuardedQueryBudgetException("Missing-member classification work budget exceeded."); }
            }
            while (pending.Count != 0)
            {
                Tick(); var current = pending.Pop();
                foreach (var element in current.Node.Elements)
                {
                    Tick();
                    if (element is HlslToken token && token.IsMissing) { missing++; }
                    if (element is HlslNode child) { pending.Push((child, current.Node, current.InFunction || current.Node.Kind == HlslNodeKind.Function)); }
                }
                if (current.Node.Kind == HlslNodeKind.MemberExpression)
                {
                    var elements = current.Node.Elements;
                    if (elements.Count == 3 && elements[0] is HlslNode receiver && receiver.Kind == HlslNodeKind.NameExpression
                        && receiver.Elements.Count == 1 && receiver.Elements[0] is HlslToken name && !name.IsMissing && name.Kind == HlslTokenKind.Identifier
                        && elements[1] is HlslToken dot && !dot.IsMissing && dot.Text == "."
                        && elements[2] is HlslToken member && member.IsMissing && member.Text == "member"
                        && current.InFunction && current.Parent != null
                        && (current.Parent.Kind == HlslNodeKind.ReturnStatement || current.Parent.Kind == HlslNodeKind.ExpressionStatement))
                    {
                        HlslToken? semicolon = null;
                        foreach (var element in current.Parent.Elements) { Tick(); if (element is HlslToken token) { semicolon = token; } }
                        if (semicolon != null && !semicolon.IsMissing && semicolon.Text == ";" && semicolon.Span.Start == member.Span.Start
                            && diagnostic.Span.Equals(semicolon.Span))
                        { if (found != null) { return null; } found = current.Node; }
                    }
                }
            }
            return missing == 1 ? found : null;
        }
    }
}
