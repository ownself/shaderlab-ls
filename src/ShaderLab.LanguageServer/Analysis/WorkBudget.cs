using System;
using System.Threading;

namespace ShaderLab.LanguageServer.Analysis
{
    /// <summary>Bounded cancellation-aware work counter shared across Analysis and Feature queries.</summary>
    internal sealed class WorkBudget
    {
        private readonly int limit;
        private readonly string message;
        private readonly CancellationToken cancellation;
        private readonly Action? parentTick;
        private readonly bool workspaceLimitException;
        private int count;

        internal WorkBudget(int limit, string message, CancellationToken cancellation, Action? parentTick = null, bool workspaceLimitException = false)
        {
            this.limit = limit;
            this.message = message;
            this.cancellation = cancellation;
            this.parentTick = parentTick;
            this.workspaceLimitException = workspaceLimitException;
        }

        internal int Count => count;

        internal void Tick()
        {
            cancellation.ThrowIfCancellationRequested();
            parentTick?.Invoke();
            if (++count > limit)
            {
                if (workspaceLimitException) { throw new ShaderLab.Workspaces.WorkspaceResourceLimitException(message); }
                throw new GuardedQueryBudgetException(message);
            }
        }
    }
}
