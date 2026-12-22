using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using ShaderLab.Preprocessing;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Workspaces;

namespace ShaderLab.LanguageServer.Analysis
{
    internal static class ProgramMetadataPreprocessor
    {
        internal static GuardedPreprocessingResult Run(HlslSource[] sources, string uri, WorkspaceFileProvider provider,
            IncludeConfiguration configuration, DependencySnapshot snapshot, IEnumerable<InitialMacroSeed> seeds,
            CancellationToken cancellation, Action<GuardedDirectiveObservation>? observe = null, Action<HlslSource>? included = null)
        {
            var resolver = new IncludeResolver(provider);
            return GuardedPreprocessor.ProcessSegments(sources, uri, cancellation,
                undefinedMacrosAreZero: configuration.EffectiveUndefinedMacrosAreZero, initialMacros: seeds.ToArray(),
                defineContinuationPolicy: configuration.DefineContinuationPolicy, dependencyResolver: (including, tokens) =>
            {
                string path; bool angled;
                if (tokens.Count == 1 && tokens[0].Text.Length >= 2 && tokens[0].Text[0] == '"' && tokens[0].Text[tokens[0].Text.Length - 1] == '"')
                { path = tokens[0].Text.Substring(1, tokens[0].Text.Length - 2); angled = false; }
                else if (tokens.Count >= 3 && tokens[0].Text == "<" && tokens[tokens.Count - 1].Text == ">")
                { path = string.Concat(tokens.Skip(1).Take(tokens.Count - 2).Select(t => t.Text)); angled = true; }
                else { throw new ArgumentException("Guarded include requires a quoted or angled path."); }
                if (!Uri.TryCreate(including, UriKind.Absolute, out var fileUri) || !fileUri.IsFile) { throw new ArgumentException("Guarded include requires file URI."); }
                var resolved = resolver.Resolve(fileUri.LocalPath, path, angled, configuration, snapshot, cancellation);
                if (resolved.File == null)
                {
                    var kind = resolved.FailureKind == IncludeFailureKind.ResourceLimit ? GuardedDependencyKind.ResourceLimit : resolved.FailureKind == IncludeFailureKind.Unavailable ? GuardedDependencyKind.Unavailable : GuardedDependencyKind.Error;
                    return new GuardedDependency(kind, resolved.Problem ?? "Guarded include failed.");
                }
                var source = HlslSource.FromDocument(resolved.File.Snapshot);
                included?.Invoke(source);
                return new GuardedDependency(new GuardedIncludeSource(source, resolved.File.Uri));
            }, observe: observe);
        }
    }
}
