using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using ShaderLab.Preprocessing;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Workspaces;

namespace ShaderLab.LanguageServer.Analysis
{
    internal static class ProgramVariantEnvironment
    {
        internal sealed class ObservationFailed : Exception
        {
            internal ObservationFailed(GuardedPreprocessingResult result) { Result = result; }
            internal GuardedPreprocessingResult Result { get; }
        }
        // Two bounded closed observations, never fixed-point discovery. Only a syntax-certified
        // independent inventory or exact no-op conditional selection can replace cross-environment trace equality.
        internal static (IReadOnlyList<InitialMacroSeed> Seeds, GuardedPreprocessingResult? ObservedResult) Build(HlslSource[] sources, IncludeConfiguration configuration, CancellationToken token,
            Func<IEnumerable<InitialMacroSeed>, Action<GuardedDirectiveObservation>?, GuardedPreprocessingResult> run)
        {
            var variant = configuration.Variant;
            var seeds = configuration.Profile.InitialMacros.Concat(variant.InitialMacros()).ToDictionary(s => s.Name, StringComparer.Ordinal);
            if (variant.Mode != "editor") { return (seeds.Values.ToArray(), null); }
            var inventory = ProgramKeywordInventory.Read(sources, configuration.DefineContinuationPolicy, token);
            if (inventory.Status == ProgramKeywordInventoryStatus.BudgetExceeded) { throw new ArgumentException("Editor metadata inventory budget exceeded."); }
            if (inventory.Status == ProgramKeywordInventoryStatus.Invalid) { throw new ArgumentException("Invalid editor keyword inventory."); }
            if (inventory.Status == ProgramKeywordInventoryStatus.CertifiedUnconditional && inventory.Directives.Count == 0 && !inventory.HasDependencies) { return (seeds.Values.ToArray(), null); }
            bool independent = inventory.Status == ProgramKeywordInventoryStatus.CertifiedUnconditional;
            bool conditionalNoop = inventory.Status == ProgramKeywordInventoryStatus.CertifiedConditional
                && configuration.EffectiveUndefinedMacrosAreZero
                && inventory.Directives.Where(d => d.Conditional).All(d => d.Words.Skip(1).Any(w => w is "_" or "__"));
            var unconditionalNames = inventory.Directives.Where(d => !d.Conditional).SelectMany(d => d.Words.Skip(1)).Where(n => n is not ("_" or "__")).ToHashSet(StringComparer.Ordinal);
            var conditionalNames = inventory.Directives.Where(d => d.Conditional).SelectMany(d => d.Words.Skip(1)).Where(n => n is not ("_" or "__")).ToHashSet(StringComparer.Ordinal);
            if (conditionalNoop && conditionalNames.Overlaps(unconditionalNames)) { throw new ArgumentException("Conditional and unconditional editor keyword groups overlap."); }
            var baselineInventory = new List<(ShaderLab.Text.TextSpan Span, string Instance, string[] Words, bool Active)>();
            var selectedInventory = new List<(ShaderLab.Text.TextSpan Span, string Instance, string[] Words, bool Active)>();
            var choices = new Dictionary<string, bool>(StringComparer.Ordinal);
            int groups = 0;
            var accounting = new ProgramMetadataTrace(token);
            accounting.ChargeInventory(inventory.InputUnits);
            var groupsFound = new List<string[]>();
            GuardedPreprocessingResult? observationFailure = null;
            (List<ProgramMetadataTrace.Item> Trace, GuardedPreprocessingResult Result) Observe(bool collect)
            {
                var trace = new List<ProgramMetadataTrace.Item>();
                ArgumentException? rejected = null;
                var result = run(seeds.Values, observation =>
                {
                    try
                    {
                        token.ThrowIfCancellationRequested();
                        var arena = observation.Conditions;
                        bool inactive = arena.IsSatisfiable(observation.Active, token, 32) == false;
                        bool active = !inactive && arena.IsSatisfiable(arena.Not(observation.Active), token, 32) == false;
                        if (!inactive && !active) { throw new ArgumentException("Editor metadata applicability is unknown after conditional or dependency mutation."); }
                        trace.Add(accounting.Add(observation, active, collect ? 1 : 2));
                        if (observation.Name != "pragma") { return; }
                        var words = MacroEnvironment.Tokenize(observation.Argument, observation.Uri, token).Select(t => t.Text).ToArray();
                        if (words.Length == 0 || words[0] is not ("multi_compile" or "shader_feature" or "multi_compile_local" or "shader_feature_local")) { return; }
                        if ((independent || conditionalNoop) && !observation.IncludedFile)
                        { (collect ? baselineInventory : selectedInventory).Add((observation.Span, observation.Instance, words, active)); }
                        if (!active) { return; }
                        if (observation.WithPragmas) { throw new ArgumentException("Editor keyword metadata from include_with_pragmas is unsupported."); }
                        if (observation.IncludedFile) { return; }
                        if (words.Length < 2 || words.Length > 129) { throw new ArgumentException("Unsupported or excessive editor keyword group."); }

                        if (collect) { if (++groups > 128) { throw new ArgumentException("Unsupported or excessive editor keyword group."); } groupsFound.Add(words); }
                    }
                    catch (ArgumentException error) { rejected = error; throw; }
                });
                if (rejected != null) { throw rejected; }
                if (result.Status != GuardedAnalysisStatus.Accepted) { observationFailure = result; }
                return (trace, result);
            }
            var initialSeeds = seeds.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
            var (baseline, baselineResult) = Observe(true);
            if (independent || conditionalNoop)
            {
                groupsFound.Clear();
                foreach (var directive in inventory.Directives.Where(d => !d.Conditional)) { groupsFound.Add(directive.Words.ToArray()); }
            }
            void Select(IEnumerable<string[]> selectedGroups)
            {
                foreach (var words in selectedGroups)
                {
                    token.ThrowIfCancellationRequested();
                    var alternatives = words.Skip(1).ToArray();
                    foreach (string name in alternatives.Where(n => n is not ("_" or "__")))
                    {
                        if (name.StartsWith("SHADER_API_", StringComparison.Ordinal) || name == "SHADER_TARGET") { throw new ArgumentException("Keyword group conflicts with reserved environment selector."); }
                        _ = new InitialMacroSeed(name, InitialMacroState.Undefined);
                    }
                    var selected = alternatives.Where(n => variant.Overrides.Any(s => s.Name == n && s.State != InitialMacroState.Undefined)).ToArray();
                    if (selected.Length > 1) { throw new ArgumentException("Conflicting selected editor keywords."); }
                    bool disabled = alternatives.Any(n => n is "_" or "__") || words[0].StartsWith("shader_feature", StringComparison.Ordinal) && alternatives.Length == 1;
                    string? choice = selected.FirstOrDefault() ?? (disabled ? null : alternatives.FirstOrDefault(n => !variant.Overrides.Any(s => s.Name == n && s.State == InitialMacroState.Undefined)));
                    if (!disabled && choice == null) { throw new ArgumentException("Editor keyword group has no allowed alternative."); }
                    foreach (string name in alternatives.Where(n => n is not ("_" or "__")))
                    {
                        bool on = name == choice;
                        if (choices.TryGetValue(name, out bool prior) && prior != on) { throw new ArgumentException("Overlapping editor keyword groups conflict."); }
                        choices[name] = on;
                        seeds[name] = on
                            ? variant.Overrides.FirstOrDefault(s => s.Name == name) ?? new InitialMacroSeed(name, InitialMacroState.DefinedOne)
                            : new InitialMacroSeed(name, InitialMacroState.Undefined);
                    }
                }
            }
            Select(groupsFound);
            if (conditionalNoop)
            {
                foreach (var name in conditionalNames)
                {
                    token.ThrowIfCancellationRequested();
                    if (name.StartsWith("SHADER_API_", StringComparison.Ordinal) || name == "SHADER_TARGET") { throw new ArgumentException("Keyword group conflicts with reserved environment selector."); }
                    if (!seeds.ContainsKey(name)) { seeds.Add(name, new InitialMacroSeed(name, InitialMacroState.Undefined)); }
                }
            }
            if (observationFailure != null) { throw new ObservationFailed(observationFailure); }
            // The second execution is already final only if conditional selection leaves this exact map unchanged.
            // If keyword selection left the initial seed map bit-for-bit identical to the baseline run,
            // the deterministic second run is identical to baseline and can be reused directly.
            static bool SameSeeds(Dictionary<string, InitialMacroSeed> left, Dictionary<string, InitialMacroSeed> right)
            {
                if (left.Count != right.Count) { return false; }
                foreach (var pair in left)
                {
                    if (!right.TryGetValue(pair.Key, out var other) || pair.Value.State != other.State || pair.Value.Value != other.Value)
                    { return false; }
                }
                return true;
            }
            var observedSeeds = seeds.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
            List<ProgramMetadataTrace.Item> validation;
            GuardedPreprocessingResult finalResult;
            if (SameSeeds(initialSeeds, seeds))
            {
                validation = baseline;
                finalResult = baselineResult;
                selectedInventory = baselineInventory;
            }
            else
            {
                (validation, finalResult) = Observe(false);
                if (observationFailure != null) { throw new ObservationFailed(observationFailure); }
            }
            bool inventoryMatches = (independent || conditionalNoop) && selectedInventory.Count == inventory.Directives.Count;
            for (int i = 0; inventoryMatches && i < selectedInventory.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                inventoryMatches = selectedInventory[i].Instance.EndsWith(":entry:" + inventory.Directives[i].Segment, StringComparison.Ordinal)
                    && selectedInventory[i].Span.Equals(inventory.Directives[i].Span)
                    && selectedInventory[i].Words.SequenceEqual(inventory.Directives[i].Words, StringComparer.Ordinal);
            }
            if (conditionalNoop)
            {
                if (!inventoryMatches) { throw new ArgumentException("Selected editor host inventory changed."); }
                Select(selectedInventory.Where((d, i) => d.Active && inventory.Directives[i].Conditional).Select(d => d.Words));
                if (!SameSeeds(seeds, observedSeeds))
                { throw new ArgumentException("Conditional editor keyword selection changes the observed initial environment."); }
            }
            if (independent || conditionalNoop ? !inventoryMatches : !ReferenceEquals(validation, baseline) && !accounting.Same(baseline, validation))
            { throw new ArgumentException("Editor keyword choice would change earlier conditional applicability or dependency traversal."); }
            return (seeds.Values.ToArray(), finalResult);
        }
    }
}
