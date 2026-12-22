using ShaderLab.Text;

namespace ShaderLab.Preprocessing
{
    public enum ConditionalFailureKind { UnavailableDependency, CompilerError }
    /// <summary>A physical failure directive and the domain removed from trusted execution.</summary>
    public sealed class ConditionalFailureEvent
    {
        internal ConditionalFailureEvent(ConditionalFailureKind kind, string uri, TextSpan span, string instance, PresenceCondition condition, string message)
        { Kind = kind; Uri = uri; Span = span; IncludeInstance = instance; Condition = condition; Message = message.Length <= 1024 ? message : message.Substring(0, 1024); }
        public ConditionalFailureKind Kind { get; }
        public string Uri { get; }
        public TextSpan Span { get; }
        public string IncludeInstance { get; }
        public PresenceCondition Condition { get; }
        public string Message { get; }
    }
}
