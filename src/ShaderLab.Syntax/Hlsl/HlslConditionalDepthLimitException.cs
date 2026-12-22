using System;

namespace ShaderLab.Syntax.Hlsl
{
    // Retain ArgumentException compatibility for existing bounded host-parser callers.
    public sealed class HlslConditionalDepthLimitException : ArgumentException
    {
        public HlslConditionalDepthLimitException(int maximumDepth)
            : base("HLSL conditional nesting exceeds the depth budget (" + maximumDepth + ").")
        { MaximumDepth = maximumDepth; }
        public int MaximumDepth { get; }
    }
}
