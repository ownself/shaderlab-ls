using System;
using ShaderLab.Semantics;

namespace ShaderLab.LanguageServer.Analysis
{
    // Finite applicability rules, not overload ranking or compiler-validity checking.
    internal static class SupportedArgumentRules
    {
        internal static string? ClassifyExactIdentity(HlslType? type, Action tick)
        {
            tick();
            if (type == null) { return null; }
            if (type.Kind == HlslTypeKind.Scalar)
            { return type.Name == "int" || type.Name == "float" ? type.Name : null; }
            string element;
            if (type.Kind == HlslTypeKind.Matrix)
            {
                // Canonical floatRxC: rows and columns are ordered; storage layout is not value shape.
                switch (type.Name)
                {
                    case "float2x2": case "float2x3": case "float2x4":
                    case "float3x2": case "float3x3": case "float3x4":
                    case "float4x2": case "float4x3": case "float4x4": element = "float"; break;
                    default: return null;
                }
            }
            else if (type.Kind == HlslTypeKind.Vector)
            {
                switch (type.Name)
                {
                    case "int2": case "int3": case "int4": element = "int"; break;
                    case "float2": case "float3": case "float4": element = "float"; break;
                    default: return null;
                }
            }
            else { return null; }
            tick();
            return type.ElementType != null && type.ElementType.Kind == HlslTypeKind.Scalar
                && type.ElementType.Name == element ? type.Name : null;
        }

        internal static ArgumentApplicabilityKind Match(HlslFunctionParameter parameter, HlslType? argument, Action tick, bool isReadOnlyExpression = false)
        {
            var target = ClassifyExactIdentity(parameter.Type, tick);
            var source = ClassifyExactIdentity(argument, tick);
            // Reject unsupported vector/matrix directions on either side before exact-rule mismatch.
            // Unmarked scalars deliberately retain the historical modifier limitation.
            if (isReadOnlyExpression || parameter.Type.Kind == HlslTypeKind.Vector || argument?.Kind == HlslTypeKind.Vector
                || parameter.Type.Kind == HlslTypeKind.Matrix || argument?.Kind == HlslTypeKind.Matrix)
            {
                foreach (var modifier in parameter.Modifiers)
                {
                    tick();
                    if (modifier == "out" || modifier == "inout") { return ArgumentApplicabilityKind.Unknown; }
                }
            }
            if (target == null || source == null) { return ArgumentApplicabilityKind.Unknown; }
            tick();
            if (target == source) { return ArgumentApplicabilityKind.KnownApplicable; }
            if (target == "float" && source == "int")
            {
                foreach (var modifier in parameter.Modifiers)
                {
                    tick();
                    if (modifier == "out" || modifier == "inout") { return ArgumentApplicabilityKind.Unknown; }
                }
                return ArgumentApplicabilityKind.KnownApplicable;
            }
            return ArgumentApplicabilityKind.NoMatch;
        }
    }
}
