using System;
using ShaderLab.Semantics;

namespace ShaderLab.LanguageServer.Analysis
{
    // Evidence identity only: never a source declaration or a public callable signature.
    internal sealed class BuiltinRuleIdentity
    {
        private BuiltinRuleIdentity(int width)
        { Width = width; ParameterIdentity = ResultIdentity = "float" + width; }
        internal string Id => "hlsl.normalize.float-vector";
        internal int Version => 1;
        internal string Name => "normalize";
        internal string ParameterIdentity { get; }
        internal string ResultIdentity { get; }
        internal string EvidenceUrl => "https://learn.microsoft.com/en-us/windows/win32/direct3dhlsl/dx-graphics-hlsl-normalize";
        internal int Width { get; }
        private static readonly BuiltinRuleIdentity Float2 = new BuiltinRuleIdentity(2);
        private static readonly BuiltinRuleIdentity Float3 = new BuiltinRuleIdentity(3);
        private static readonly BuiltinRuleIdentity Float4 = new BuiltinRuleIdentity(4);
        internal static BuiltinRuleIdentity? Normalize(string? identity, Action tick)
        {
            tick();
            switch (identity)
            {
                case "float2": return Float2;
                case "float3": return Float3;
                case "float4": return Float4;
                default: return null;
            }
        }
        internal HlslType Result(Action tick)
        { tick(); return HlslNumericTypes.Create(HlslNumericBase.Float, Width); }
    }
}
