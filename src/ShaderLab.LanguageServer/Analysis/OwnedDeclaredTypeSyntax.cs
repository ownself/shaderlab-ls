using System;
using System.Collections.Generic;
using ShaderLab.Semantics;
using ShaderLab.Syntax.Hlsl;

namespace ShaderLab.LanguageServer.Analysis
{
    // Owned original type syntax, not the binder's potentially lossy type-name projection.
    internal sealed class OwnedDeclaredTypeSyntax
    {
        private readonly IReadOnlyList<GuardedRegionAnalysis> regions;
        private readonly Action tick;
        internal OwnedDeclaredTypeSyntax(GuardedDeclarations entry, Action tick)
         : this(entry.Regions, tick) { }
        internal OwnedDeclaredTypeSyntax(IReadOnlyList<GuardedRegionAnalysis> regions, Action tick)
        { this.regions = regions; this.tick = tick; }
        internal bool OwnSymbol(CallDeclarationRef declaration)
        {
            bool owned = false;
            foreach (var region in regions) { tick(); if (ReferenceEquals(region, declaration.Region)) { owned = true; } }
            if (!owned) { return false; }
            foreach (var symbol in declaration.Composition.Semantics.Symbols) { tick(); if (ReferenceEquals(symbol, declaration.Symbol)) { return true; } }
            return false;
        }
        private HlslNode? Child(HlslNode node, HlslNodeKind kind)
        {
            foreach (var element in node.Elements) { tick(); if (element is HlslNode child && child.Kind == kind) { return child; } }
            return null;
        }
        private bool HasName(HlslNode node, HlslSymbol symbol)
        {
            foreach (var element in node.Elements)
            { tick(); if (element is HlslToken token && !token.IsMissing && token.Span.Equals(symbol.Declaration)) { return true; } }
            return false;
        }
        // Parameter ordinal is interpreted only in the certified owning function's AST.
        internal HlslNode? Slot(CallDeclarationRef declaration, HlslType type, int? ordinal)
            => OwnedSlot(declaration, type, ordinal)?.Type;
        internal sealed class DeclarationSlot
        {
            internal DeclarationSlot(HlslNode type, HlslNode suffixOwner) { Type = type; SuffixOwner = suffixOwner; }
            internal HlslNode Type { get; }
            internal HlslNode SuffixOwner { get; }
        }
        private DeclarationSlot? Pair(HlslNode typeOwner, HlslNode suffixOwner)
        { var type = Child(typeOwner, HlslNodeKind.Type); return type == null ? null : new DeclarationSlot(type, suffixOwner); }
        internal DeclarationSlot? OwnedSlot(CallDeclarationRef declaration, HlslType type, int? ordinal)
        {
            if (!OwnSymbol(declaration)) { return null; }
            var symbol = declaration.Symbol;
            if (ordinal.HasValue)
            {
                var signature = symbol.FunctionSignature;
                if (symbol.Kind != HlslSymbolKind.Function || signature == null || !signature.IsComplete
                    || ordinal.Value < 0 || ordinal.Value >= signature.Parameters.Count) { return null; }
                tick();
                if (!ReferenceEquals(signature.Parameters[ordinal.Value].Type, type)) { return null; }
            }
            else
            {
                tick();
                var actual = symbol.Kind == HlslSymbolKind.Function ? symbol.FunctionSignature?.ReturnType
                    : symbol.Kind == HlslSymbolKind.Variable || symbol.Kind == HlslSymbolKind.Parameter ? symbol.Type : null;
                if (!ReferenceEquals(actual, type)) { return null; }
            }
            return OwnedSymbolSlot(declaration.Composition, symbol, ordinal);
        }
        internal DeclarationSlot? OwnedSymbolSlot(ComposedHlsl composition, HlslSymbol symbol, int? ordinal = null)
        {
            bool owned = false;
            foreach (var candidate in composition.Semantics.Symbols) { tick(); if (ReferenceEquals(candidate, symbol)) { owned = true; break; } }
            if (!owned) { return null; }
            var pending = new Stack<(HlslNode Node, HlslNode? Declaration)>();
            pending.Push((composition.Semantics.Parse.Root, null));
            while (pending.Count != 0)
            {
                tick(); var item = pending.Pop(); var node = item.Node;
                var owner = node.Kind == HlslNodeKind.Declaration ? node : item.Declaration;
                bool function = symbol.Kind == HlslSymbolKind.Function && node.Kind == HlslNodeKind.Function;
                bool value = symbol.Kind == HlslSymbolKind.Parameter && node.Kind == HlslNodeKind.Parameter
                    || (symbol.Kind == HlslSymbolKind.Variable || symbol.Kind == HlslSymbolKind.Field) && (node.Kind == HlslNodeKind.Declaration || node.Kind == HlslNodeKind.Declarator);
                if ((function || value) && HasName(node, symbol))
                {
                    if (!ordinal.HasValue) { return Pair(node.Kind == HlslNodeKind.Declarator ? owner! : node, node); }
                    int index = 0;
                    foreach (var element in node.Elements)
                    {
                        tick();
                        if (element is HlslNode parameter && parameter.Kind == HlslNodeKind.Parameter)
                        { if (index++ == ordinal.Value) { return Pair(parameter, parameter); } }
                    }
                    return null;
                }
                foreach (var element in node.Elements) { tick(); if (element is HlslNode child) { pending.Push((child, owner)); } }
            }
            return null;
        }
        internal HlslToken? PlainTypeName(HlslNode slot)
        {
            HlslToken? name = null;
            foreach (var element in slot.Elements)
            {
                tick();
                if (!(element is HlslToken token) || token.IsMissing || name != null
                    || (token.Kind != HlslTokenKind.Identifier && token.Kind != HlslTokenKind.Keyword)) { return null; }
                // Exactly the parser's modifier allowlist, followed by one plain type name.
                switch (token.Text)
                {
                    case "static": case "const": case "uniform": case "extern": case "inline":
                    case "in": case "out": case "inout": case "row_major": case "column_major":
                    case "groupshared": case "precise": case "volatile": case "nointerpolation": case "centroid":
                    case "linear": case "noperspective": case "sample":
                        continue;
                    default: name = token; break;
                }
            }
            return name;
        }
    }
}
