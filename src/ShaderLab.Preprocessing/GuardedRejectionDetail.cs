using ShaderLab.Text;

namespace ShaderLab.Preprocessing
{
    /// <summary>Bounded numeric diagnostics with physical provenance, never token spelling.</summary>
    public sealed record GuardedRejectionDetail(string Stage, string Reason, string? Uri, TextSpan? Span);
}
