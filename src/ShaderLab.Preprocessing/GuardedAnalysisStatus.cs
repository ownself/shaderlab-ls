using System;

namespace ShaderLab.Preprocessing
{
    public enum GuardedAnalysisStatus { Accepted, Unsupported, Incomplete, BudgetExceeded, DependencyFailure, ConditionalFailure }
    public sealed class GuardedAnalysisException : Exception
    {
        internal GuardedAnalysisException(GuardedAnalysisStatus status, string message) : base(message) { Status = status; }
        public GuardedAnalysisStatus Status { get; }
    }
}
