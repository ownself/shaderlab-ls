using System;
using ShaderLab.Semantics;

namespace ShaderLab.LanguageServer.Analysis
{
    // References-only source identities. Representation equivalence never equates half and float.
    internal static class ReferenceNumericIdentity
    {
        internal static string? Classify(HlslType? type, Action tick)
        {
            var existing = SupportedArgumentRules.ClassifyExactIdentity(type, tick);
            if (existing != null || type == null) { return existing; }
            tick();
            if (type.Kind == HlslTypeKind.Scalar && type.Name == "half") { return "half"; }
            return type.Kind == HlslTypeKind.Vector && type.Name is "half2" or "half3" or "half4"
                && type.ElementType?.Kind == HlslTypeKind.Scalar && type.ElementType.Name == "half" ? type.Name : null;
        }
        internal static string? Family(string? identity)
            => identity is "float" or "float2" or "float3" or "float4" ? "float"
                : identity is "half" or "half2" or "half3" or "half4" ? "half" : null;
        internal static int Width(string identity) => identity == Family(identity) ? 1 : identity[identity.Length - 1] - '0';
    }
}
