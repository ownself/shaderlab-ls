using System;

namespace ShaderLab.Syntax.Hlsl
{
    public sealed class HlslTokenLimitException : Exception
    {
        public HlslTokenLimitException(int maximum) : base("Physical token allowance exhausted (remaining " + maximum + ").") { }
    }
}
