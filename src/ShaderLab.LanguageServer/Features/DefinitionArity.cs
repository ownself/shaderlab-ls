using System.Collections.Generic;
using System.Linq;
using System.Threading;
using ShaderLab.Semantics;
using ShaderLab.Syntax.Hlsl;

namespace ShaderLab.LanguageServer.Features;

// Definition-only negative filter. Never selects a best overload or supplies types.
internal static class DefinitionArity
{
    internal static bool Keep(HlslSemanticResult semantics, int offset, HlslSymbol symbol, CancellationToken cancellation)
    {
        if (symbol.Kind != HlslSymbolKind.Function || symbol.FunctionSignature?.IsComplete != true) return true;
        var pending = new Stack<HlslNode>(); pending.Push(semantics.Parse.Root);
        int work = 0;
        while (pending.Count > 0)
        {
            cancellation.ThrowIfCancellationRequested();
            if (++work > 10000) return true;
            var node = pending.Pop();
            if (!node.Span.Contains(offset)) continue;
            if (node.Kind == HlslNodeKind.CallExpression && node.Elements.FirstOrDefault() is HlslNode callee && callee.Kind == HlslNodeKind.NameExpression && callee.Span.Contains(offset))
            {
                var tokens = node.Elements.OfType<HlslToken>().ToList();
                if (tokens.Any(t => t.IsMissing) || tokens.FirstOrDefault()?.Text != "(" || tokens.LastOrDefault()?.Text != ")") return true;
                var nested = new Stack<HlslNode>(); nested.Push(node);
                while (nested.Count > 0)
                {
                    cancellation.ThrowIfCancellationRequested(); if (++work > 10000) return true;
                    var part = nested.Pop();
                    if (part.Kind == HlslNodeKind.Unknown || part.Elements.OfType<HlslToken>().Any(t => t.IsMissing || t.Kind is HlslTokenKind.Bad or HlslTokenKind.Directive)) return true;
                    foreach (var child in part.Elements.OfType<HlslNode>()) nested.Push(child);
                }
                int arguments = node.Elements.OfType<HlslNode>().Count() - 1;
                if (tokens.Count(t => t.Text == ",") != System.Math.Max(0, arguments - 1)) return true;
                return arguments == symbol.FunctionSignature.Parameters.Count;
            }
            foreach (var child in node.Elements.OfType<HlslNode>()) pending.Push(child);
        }
        return true;
    }
}
