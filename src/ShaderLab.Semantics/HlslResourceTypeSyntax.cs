using System;
using System.Collections.Generic;
using ShaderLab.Syntax.Hlsl;

namespace ShaderLab.Semantics
{
    public enum HlslResourceArgumentKind { Omitted, CertifiedNumeric, Unsupported, Recovered }

    // Finite spelling evidence only, not resource argument validity or an inferred element type.
    public sealed class HlslResourceNumericArgument
    {
        internal HlslResourceNumericArgument(HlslToken token, HlslNumericBase numericBase, int components)
        {
            ArgumentNullException.ThrowIfNull(token);
            if (numericBase != HlslNumericBase.Float && numericBase != HlslNumericBase.Int)
            { throw new ArgumentOutOfRangeException(nameof(numericBase)); }
            if (components < 1 || components > 4) { throw new ArgumentOutOfRangeException(nameof(components)); }
            Token = token; NumericBase = numericBase; Components = components;
        }
        public int Ordinal { get { return 0; } }
        public HlslToken Token { get; }
        public HlslNumericBase NumericBase { get; }
        public int Components { get; }
    }

    public sealed class HlslResourceTypeSyntax
    {
        internal HlslResourceTypeSyntax(HlslNode syntax, HlslToken nameToken, List<HlslToken> genericTokens,
            HlslResourceArgumentKind argumentKind, HlslResourceNumericArgument? numericArgument = null)
        {
            ArgumentNullException.ThrowIfNull(syntax);
            ArgumentNullException.ThrowIfNull(nameToken);
            ArgumentNullException.ThrowIfNull(genericTokens);
            if (syntax.Kind != HlslNodeKind.Type) { throw new ArgumentException("Resource syntax requires a type node.", nameof(syntax)); }
            if ((int)argumentKind < (int)HlslResourceArgumentKind.Omitted || (int)argumentKind > (int)HlslResourceArgumentKind.Recovered)
            { throw new ArgumentOutOfRangeException(nameof(argumentKind)); }
            if ((argumentKind == HlslResourceArgumentKind.CertifiedNumeric) != (numericArgument != null))
            { throw new ArgumentException("Only certified numeric syntax carries numeric evidence.", nameof(numericArgument)); }
            Syntax = syntax; NameToken = nameToken;
            GenericTokens = new List<HlslToken>(genericTokens).AsReadOnly();
            ArgumentKind = argumentKind; NumericArgument = numericArgument;
        }
        // Actual type occurrence, including modifiers. Coordinates belong to its originating parse document.
        public HlslNode Syntax { get; }
        public HlslToken NameToken { get; }
        // Entire retained clause, including punctuation; a retained >> remains one actual token.
        public IReadOnlyList<HlslToken> GenericTokens { get; }
        public HlslResourceArgumentKind ArgumentKind { get; }
        public HlslResourceNumericArgument? NumericArgument { get; }
    }
}
