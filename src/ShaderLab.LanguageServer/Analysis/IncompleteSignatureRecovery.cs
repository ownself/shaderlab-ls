using System;
using System.Collections.Generic;
using ShaderLab.Syntax.Hlsl;

namespace ShaderLab.LanguageServer.Analysis
{
    // Original syntax only; never an ordinary accepted semantic view.
    internal sealed class IncompleteSignatureData
    {
        internal IncompleteSignatureData(IReadOnlyList<GuardedRegionAnalysis> regions, GuardedRegionAnalysis region, HlslNode statement, HlslNode call, HlslNode function)
        { Regions = regions; Region = region; Statement = statement; Call = call; Function = function; }
        internal IReadOnlyList<GuardedRegionAnalysis> Regions { get; }
        internal GuardedRegionAnalysis Region { get; }
        internal HlslNode Statement { get; }
        internal HlslNode Call { get; }
        internal HlslNode Function { get; }
        internal bool Empty => ((HlslNode)Call.Elements[2]).Kind == HlslNodeKind.Unknown;
    }
    internal static class IncompleteSignatureRecovery
    {
        internal static IncompleteSignatureData? Find(GuardedRegionAnalysis region, IReadOnlyList<GuardedRegionAnalysis> regions, Action tick)
        {
            var parse = region.Composition.Semantics.Parse;
            if (parse.Lex.Diagnostics.Count != 0 || parse.Diagnostics.Count > 1) { return null; }
            // Constant-time diagnostic gate: unrelated errors (especially missing-member
            // completion) must retain their existing classifier and budget contract.
            if (parse.Diagnostics.Count == 1 && (parse.Diagnostics[0].Code != HlslDiagnosticCode.ExpectedToken
                || parse.Diagnostics[0].Message != "Expected expression.")) { return null; }
            IncompleteSignatureData? found = null; int unknown = 0;
            var pending = new Stack<(HlslNode Node, HlslNode? Parent, HlslNode? Function)>();
            pending.Push((parse.Root, null, null));
            while (pending.Count != 0)
            {
                tick(); var item = pending.Pop(); var node = item.Node;
                if (node.Kind == HlslNodeKind.Unknown) { unknown++; }
                foreach (var element in node.Elements)
                {
                    tick(); if (element is HlslToken token && token.IsMissing) { return null; }
                    if (element is HlslNode child) { pending.Push((child, node, node.Kind == HlslNodeKind.Function ? node : item.Function)); }
                }
                if (node.Kind != HlslNodeKind.CallExpression || node.Elements.Count != 5
                    || !(node.Elements[0] is HlslNode callee) || callee.Kind != HlslNodeKind.NameExpression || callee.Elements.Count != 1
                    || !(callee.Elements[0] is HlslToken name) || name.Kind != HlslTokenKind.Identifier
                    || !(node.Elements[1] is HlslToken open) || open.Text != "("
                    || !(node.Elements[2] is HlslNode prefix)
                    || !(node.Elements[3] is HlslToken comma) || comma.Text != ","
                    || !(node.Elements[4] is HlslToken close) || close.Text != ")") { continue; }
                if (found != null || item.Function == null || item.Parent == null
                    || (item.Parent.Kind != HlslNodeKind.ExpressionStatement && item.Parent.Kind != HlslNodeKind.ReturnStatement)
                    || !(item.Parent.Elements[item.Parent.Elements.Count - 1] is HlslToken semi) || semi.Text != ";") { return null; }
                bool empty = prefix.Kind == HlslNodeKind.Unknown && prefix.Elements.Count == 0;
                if (!empty && prefix.Kind != HlslNodeKind.NameExpression && prefix.Kind != HlslNodeKind.LiteralExpression) { return null; }
                if (empty ? parse.Diagnostics.Count != 1 || parse.Diagnostics[0].Code != HlslDiagnosticCode.ExpectedToken
                    || parse.Diagnostics[0].Message != "Expected expression." || !parse.Diagnostics[0].Span.Equals(comma.Span)
                    : parse.Diagnostics.Count != 0) { return null; }
                found = new IncompleteSignatureData(regions, region, item.Parent, node, item.Function);
            }
            return found != null && unknown == (found.Empty ? 1 : 0) ? found : null;
        }
    }
}
