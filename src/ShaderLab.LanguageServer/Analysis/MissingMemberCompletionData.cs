using ShaderLab.Syntax.Hlsl;

namespace ShaderLab.LanguageServer.Analysis
{
    // No general feature view may be constructed from these recovered declarations.
    internal sealed class MissingMemberCompletionData
    {
        internal MissingMemberCompletionData(GuardedDeclarations declarations, ComposedHlsl composition, HlslNode site)
        { Declarations = declarations; Composition = composition; Site = site; }
        internal GuardedDeclarations Declarations { get; }
        internal ComposedHlsl Composition { get; }
        internal HlslNode Site { get; }
    }
}
