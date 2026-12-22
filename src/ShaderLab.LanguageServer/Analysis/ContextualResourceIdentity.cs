using System;
using System.Collections.Generic;
using ShaderLab.Semantics;
using ShaderLab.Syntax.Hlsl;

namespace ShaderLab.LanguageServer.Analysis
{
    // Source ownership certifies evidence; the returned spelling, not declaration identity, is the value identity.
    internal sealed class ContextualResourceIdentity
    {
        private readonly OwnedDeclaredTypeSyntax syntax;
        private readonly Action tick, fact;
        internal ContextualResourceIdentity(IReadOnlyList<GuardedRegionAnalysis> regions, Action tick, Action fact)
        { syntax = new OwnedDeclaredTypeSyntax(regions, tick); this.tick = tick; this.fact = fact; }
        private string? Resolve(CallDeclarationRef? declaration, HlslType? type, int? ordinal)
        {
            tick();
            if (declaration == null || type?.Kind != HlslTypeKind.Resource || type.ElementType != null
                || type.ResourceSyntax == null) { return null; }
            if (!ordinal.HasValue && declaration.Symbol.Kind != HlslSymbolKind.Variable
                && declaration.Symbol.Kind != HlslSymbolKind.Parameter) { return null; }
            var slot = syntax.OwnedSlot(declaration, type, ordinal);
            var metadata = type.ResourceSyntax;
            if (slot == null || !ReferenceEquals(slot.Type, metadata.Syntax)) { return null; }
            bool texture = type.Name == "Texture2D" && metadata.ArgumentKind == HlslResourceArgumentKind.CertifiedNumeric
                && metadata.NumericArgument?.NumericBase == HlslNumericBase.Float && metadata.NumericArgument.Components == 4
                && metadata.NumericArgument.Ordinal == 0 && metadata.NumericArgument.Token.Text == "float4"
                && metadata.GenericTokens.Count == 3;
            bool sampler = type.Name == "SamplerState" && metadata.ArgumentKind == HlslResourceArgumentKind.Omitted
                && metadata.NumericArgument == null && metadata.GenericTokens.Count == 0;
            if (!texture && !sampler) { return null; }
            int index = 0, inputs = 0;
            foreach (var element in slot.Type.Elements)
            {
                tick();
                if (!(element is HlslToken token) || token.IsMissing || token.Kind == HlslTokenKind.Bad) { return null; }
                if (index == 0 && token.Text == "in" && inputs == 0
                    && (ordinal.HasValue || declaration.Symbol.Kind == HlslSymbolKind.Parameter)) { inputs++; continue; }
                if (index == 0)
                { if (!ReferenceEquals(token, metadata.NameToken) || token.Text != type.Name) { return null; } }
                else
                {
                    if (!texture || index > 3 || !ReferenceEquals(token, metadata.GenericTokens[index - 1])) { return null; }
                    if (token.Text != (index == 1 ? "<" : index == 2 ? "float4" : ">")) { return null; }
                    if (index == 2 && !ReferenceEquals(token, metadata.NumericArgument!.Token)) { return null; }
                }
                index++;
            }
            if (index != (texture ? 4 : 1)) { return null; }
            fact(); return type.Name;
        }
        internal ArgumentApplicabilityKind Match(CallDeclarationRef target, HlslFunctionParameter parameter, ConditionalArgumentType argument)
        {
            tick();
            if (argument.IsReadOnlyExpression) { return ArgumentApplicabilityKind.Unknown; }
            int inputs = 0;
            foreach (var modifier in parameter.Modifiers)
            { tick(); if (modifier != "in" || ++inputs > 1) { return ArgumentApplicabilityKind.Unknown; } }
            var left = Resolve(target, parameter.Type, parameter.Ordinal);
            var right = Resolve(argument.Declaration, argument.Type, null);
            if (left == null || right == null) { return ArgumentApplicabilityKind.Unknown; }
            tick(); fact();
            return left == right ? ArgumentApplicabilityKind.KnownApplicable : ArgumentApplicabilityKind.NoMatch;
        }
    }
}
