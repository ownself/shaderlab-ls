using System;
using System.Collections.Generic;
using ShaderLab.Semantics;
using ShaderLab.Syntax.Hlsl;

namespace ShaderLab.LanguageServer.Analysis
{
    // Owned fixed input arrays only. Name-only numeric rules deliberately cannot certify arrays.
    internal sealed class ContextualArrayIdentity
    {
        private readonly OwnedDeclaredTypeSyntax syntax;
        private readonly Action tick, fact;
        internal ContextualArrayIdentity(IReadOnlyList<GuardedRegionAnalysis> regions, Action tick, Action fact)
        { syntax = new OwnedDeclaredTypeSyntax(regions, tick); this.tick = tick; this.fact = fact; }
        private HlslType? Resolve(CallDeclarationRef? declaration, HlslType? type, int? ordinal)
        {
            tick();
            if (declaration == null || type?.Kind != HlslTypeKind.Array
                || type.ElementType?.Kind != HlslTypeKind.Scalar
                || (type.ElementType.Name != "float" && type.ElementType.Name != "int")
                || type.ArrayDimension?.Ordinal != 0
                || type.ArrayDimension.ExtentKind != HlslArrayExtentKind.KnownConstant
                || type.ArrayDimension.ConstantExtent is not > 0) { return null; }
            if (!ordinal.HasValue && declaration.Symbol.Kind != HlslSymbolKind.Variable
                && declaration.Symbol.Kind != HlslSymbolKind.Parameter) { return null; }
            var slot = syntax.OwnedSlot(declaration, type, ordinal);
            if (slot == null) { return null; }
            int names = 0, inputs = 0;
            foreach (var element in slot.Type.Elements)
            {
                tick();
                if (!(element is HlslToken token) || token.IsMissing) { return null; }
                // An explicit input source parameter is as plain as an implicit input parameter.
                if (token.Text == "in" && names == 0 && (ordinal.HasValue || declaration.Symbol.Kind == HlslSymbolKind.Parameter)) { inputs++; }
                else if (token.Text == type.ElementType.Name) { names++; }
                else { return null; }
            }
            if (names != 1 || inputs > 1) { return null; }
            int brackets = 0;
            foreach (var element in slot.SuffixOwner.Elements)
            {
                tick();
                if (element is HlslNode annotation && annotation.Kind == HlslNodeKind.Annotation
                    && annotation.Elements.Count > 0 && annotation.Elements[0] is HlslToken open && open.Text == "[")
                {
                    if (!ReferenceEquals(annotation, type.ArrayDimension.Syntax)) { return null; }
                    brackets++;
                }
            }
            if (brackets != 1) { return null; }
            fact(); return type;
        }
        internal ArgumentApplicabilityKind Match(CallDeclarationRef target, HlslFunctionParameter parameter, ConditionalArgumentType argument)
        {
            tick();
            if (argument.IsReadOnlyExpression) { return ArgumentApplicabilityKind.Unknown; }
            foreach (var modifier in parameter.Modifiers)
            { tick(); if (modifier != "in") { return ArgumentApplicabilityKind.Unknown; } }
            var left = Resolve(target, parameter.Type, parameter.Ordinal);
            var right = Resolve(argument.Declaration, argument.Type, null);
            if (left == null || right == null) { return ArgumentApplicabilityKind.Unknown; }
            tick(); fact();
            return left.ElementType!.Name == right.ElementType!.Name
                && left.ArrayDimension!.ConstantExtent == right.ArrayDimension!.ConstantExtent
                ? ArgumentApplicabilityKind.KnownApplicable : ArgumentApplicabilityKind.NoMatch;
        }
    }
}
