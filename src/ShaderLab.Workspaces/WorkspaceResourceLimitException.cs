using System.IO;

namespace ShaderLab.Workspaces
{
    public sealed class WorkspaceResourceLimitException : IOException
    {
        public WorkspaceResourceLimitException(string message) : base(message) { }
    }
}
