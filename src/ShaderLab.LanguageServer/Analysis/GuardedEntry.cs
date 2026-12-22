using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using ShaderLab.Preprocessing;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Workspaces;

namespace ShaderLab.LanguageServer.Analysis
{
    /// <summary>Experimental workspace adapter; default LSP analysis is unchanged.</summary>
    public sealed class GuardedEntry
    {
        private GuardedEntry(GuardedPreprocessingResult preprocessing, DependencySnapshot snapshot)
        { Preprocessing = preprocessing; Snapshot = snapshot; }
        public GuardedPreprocessingResult Preprocessing { get; }
        public DependencySnapshot Snapshot { get; }
        internal IReadOnlyList<InitialMacroSeed>? EffectiveInitialMacros { get; private set; }
        public static GuardedEntry Build(HlslSource source, string uri, WorkspaceFileProvider provider, IncludeConfiguration configuration, CancellationToken cancellation = default, DependencySnapshot? dependencies = null)
        { return BuildSegments(new[] { source }, uri, provider, configuration, cancellation, dependencies); }
        public static GuardedEntry BuildSegments(IEnumerable<HlslSource> segments, string uri, WorkspaceFileProvider provider, IncludeConfiguration configuration, CancellationToken cancellation = default, DependencySnapshot? dependencies = null)
        {
            var snapshot = dependencies ?? new DependencySnapshot(provider);
            var sources = segments.ToArray();
            int? target = ProgramTargetEnvironment.Target(sources, cancellation, out bool hasIncludes);
            if (configuration.Variant.Overrides.Any(s => s.Name == "SHADER_TARGET")) { target = null; }
            bool modifier = false;
            GuardedPreprocessingResult Run(IEnumerable<InitialMacroSeed> seeds, Action<GuardedDirectiveObservation>? observe = null)
            {
                return ProgramMetadataPreprocessor.Run(sources, uri, provider, configuration, snapshot, seeds, cancellation, observe,
                    source => { if (target != null && ProgramTargetEnvironment.HasModifier(source, cancellation)) { modifier = true; } });
            }
            IReadOnlyList<InitialMacroSeed> initial;
            GuardedPreprocessingResult? observedResult;
            try { (initial, observedResult) = ProgramVariantEnvironment.Build(sources, configuration, cancellation, Run); }
            catch (ProgramVariantEnvironment.ObservationFailed error) { return new GuardedEntry(error.Result, snapshot); }
            catch (ProgramMetadataTrace.BudgetExceeded error) { return new GuardedEntry(Run(configuration.Profile.InitialMacros).RejectEnvironment(error.Message, GuardedAnalysisStatus.BudgetExceeded), snapshot); }
            catch (ArgumentException error) { return new GuardedEntry(Run(configuration.Profile.InitialMacros).RejectEnvironment(error.Message), snapshot); }
            var result = observedResult ?? Run(initial);
            // An unseeded baseline must explore dependencies before target-based pruning.
            // Excluded failure domains are not complete coverage, even for Definition.
            if (target != null && !modifier && (!hasIncludes || result.Status == GuardedAnalysisStatus.Accepted))
            {
                var seeded = Run(initial.Concat(new[] { new InitialMacroSeed("SHADER_TARGET", target.Value) }));
                if (!modifier) { result = seeded; initial = initial.Concat(new[] { new InitialMacroSeed("SHADER_TARGET", target.Value) }).ToArray(); }
            }
            return new GuardedEntry(result, snapshot) { EffectiveInitialMacros = initial };
        }
    }
}
