using System;
using System.Collections.Generic;
using System.IO;

namespace ShaderLab.Workspaces
{
    /// <summary>Explicit agreed scope. Exclusions are absolute subtrees, not glob patterns.</summary>
    public sealed class WorkspaceIndexScope
    {
        public WorkspaceIndexScope(IEnumerable<string> roots, IEnumerable<string> excludedSubtrees)
        {
            Roots = Normalize(roots, nameof(roots));
            ExcludedSubtrees = Normalize(excludedSubtrees, nameof(excludedSubtrees));
            if (Roots.Count == 0) { throw new ArgumentException("At least one explicit root is required.", nameof(roots)); }
        }
        public IReadOnlyList<string> Roots { get; }
        public IReadOnlyList<string> ExcludedSubtrees { get; }
        public bool Contains(string path)
        {
            string normalized = WorkspaceFileProvider.Normalize(path);
            foreach (string excluded in ExcludedSubtrees)
            { if (DependencySnapshot.IsSameOrAncestor(excluded, normalized)) { return false; } }
            foreach (string root in Roots)
            { if (DependencySnapshot.IsSameOrAncestor(root, normalized)) { return true; } }
            return false;
        }
        private static IReadOnlyList<string> Normalize(IEnumerable<string> paths, string parameter)
        {
            ArgumentNullException.ThrowIfNull(paths, parameter);
            var result = new List<string>();
            var seen = new HashSet<string>(WorkspaceFileProvider.PathComparer);
            foreach (string path in paths)
            {
                if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
                { throw new ArgumentException("Scope paths must be absolute.", parameter); }
                string normalized = Path.TrimEndingDirectorySeparator(WorkspaceFileProvider.Normalize(path));
                if (seen.Add(normalized)) { result.Add(normalized); }
            }
            result.Sort(WorkspaceFileProvider.PathComparer);
            return result.AsReadOnly();
        }
    }
}
