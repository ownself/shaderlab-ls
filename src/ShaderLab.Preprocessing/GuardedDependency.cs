using ShaderLab.Syntax.Hlsl;
using ShaderLab.Text;

namespace ShaderLab.Preprocessing
{
    public enum GuardedDependencyKind { Available, Unavailable, ResourceLimit, Error }
    public sealed class GuardedDependency
    {
        public GuardedDependency(GuardedIncludeSource source) { Source = source; Kind = GuardedDependencyKind.Available; }
        public GuardedDependency(GuardedDependencyKind kind, string problem) { Kind = kind; Problem = problem; }
        public GuardedDependencyKind Kind { get; }
        public GuardedIncludeSource? Source { get; }
        public string? Problem { get; }
    }
    public sealed class ConditionalDependencyGap
    {
        internal ConditionalDependencyGap(string uri, TextSpan span, string instance, string path, PresenceCondition condition, string problem, int sequence)
        { Uri = uri; Span = span; IncludeInstance = instance; Path = path; Condition = condition; Problem = problem; Sequence = sequence; }
        public string Uri { get; }
        public TextSpan Span { get; }
        public string IncludeInstance { get; }
        public string Path { get; }
        public PresenceCondition Condition { get; }
        public string Problem { get; }
        public int Sequence { get; }
    }
}
