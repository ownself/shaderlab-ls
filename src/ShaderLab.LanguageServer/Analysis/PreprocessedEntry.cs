using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using ShaderLab.Preprocessing;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Workspaces;

namespace ShaderLab.LanguageServer.Analysis
{
    public sealed class PreprocessedEntry
    {
        private PreprocessedEntry(List<ConditionalCandidate> candidates, List<string> limitations, DependencySnapshot dependencies)
        { Candidates = candidates.AsReadOnly(); Limitations = limitations.AsReadOnly(); Dependencies = dependencies; }
        public IReadOnlyList<ConditionalCandidate> Candidates { get; }
        // Compatibility for single-environment callers. Never concatenate mutually exclusive output.
        public IReadOnlyList<MacroToken> Tokens { get { return Candidates.Count == 1 ? Candidates[0].Tokens : Array.Empty<MacroToken>(); } }
        public IReadOnlyList<string> Limitations { get; }
        public DependencySnapshot Dependencies { get; }
        public static PreprocessedEntry Build(IEnumerable<HlslSource> segments, string uri, WorkspaceFileProvider provider, IncludeConfiguration configuration, CancellationToken cancellation = default, DependencySnapshot? snapshot = null, IReadOnlyList<InitialMacroSeed>? initialMacros = null)
        {
            var dependencies = snapshot ?? new DependencySnapshot(provider);
            var resolver = new IncludeResolver(provider);
            var limitations = new List<string>();
            var initial = new MacroEnvironment();
            var sources = segments.ToArray();
            try
            {
                if (initialMacros == null)
                {
                    if (configuration.Variant.Mode != "editor")
                    { initialMacros = configuration.Profile.InitialMacros.Concat(configuration.Variant.InitialMacros()).ToArray(); }
                    else
                    {
                        initialMacros = ProgramVariantEnvironment.Build(sources, configuration, cancellation,
                            (seeds, observe) => ProgramMetadataPreprocessor.Run(sources, uri, provider, configuration, dependencies, seeds, cancellation, observe)).Seeds;
                    }
                }
                foreach (var seed in initialMacros) { seed.Apply(initial); }
            }
            catch (ProgramVariantEnvironment.ObservationFailed error)
            { return new PreprocessedEntry(new List<ConditionalCandidate>(), error.Result.Limitations.ToList(), dependencies); }
            catch (ArgumentException error)
            { return new PreprocessedEntry(new List<ConditionalCandidate>(), new List<string> { error.Message }, dependencies); }
            var states = new List<ConditionalCandidate> { new ConditionalCandidate(initial, new List<MacroToken>(), new List<string>()) };
            int visits = 0; long characters = 0;
            ConditionalResult Empty(MacroEnvironment environment)
            { return new ConditionalResult(new List<ConditionalCandidate> { new ConditionalCandidate(environment.Fork(), new List<MacroToken>(), new List<string>()) }, new List<string>()); }
            ConditionalResult Process(HlslSource source, string sourceUri, MacroEnvironment environment, int depth)
            {
                cancellation.ThrowIfCancellationRequested();
                if (environment.HasIncludedOnce(sourceUri)) { return Empty(environment); }
                if (depth >= 32 || ++visits > 256 || (characters += source.ContentSpan.Length) > 4 * 1024 * 1024)
                { throw new IOException("Entry preprocessing budget exceeded."); }
                // Recognize only the canonical whole-file guard prefix. Other guards remain ordinary conditions.
                string? guard = ConditionalProcessor.WholeFileGuard(source, cancellation);
                if (guard != null && !environment.IsDefined(guard))
                { environment = environment.Fork(); environment.Undefine(guard); }
                return ConditionalProcessor.Process(source, sourceUri, environment, undefinedIsZero: configuration.EffectiveUndefinedMacrosAreZero, cancellation: cancellation, defineContinuationPolicy: configuration.DefineContinuationPolicy, conditionalInclude: (branch, tokens) =>
                {
                    string path; bool angled;
                    if (tokens.Count == 1 && tokens[0].Text.Length >= 2 && tokens[0].Text[0] == '"' && tokens[0].Text[^1] == '"')
                    { path = tokens[0].Text.Substring(1, tokens[0].Text.Length - 2); angled = false; }
                    else if (tokens.Count >= 3 && tokens[0].Text == "<" && tokens[^1].Text == ">")
                    { path = string.Concat(tokens.Skip(1).Take(tokens.Count - 2).Select(t => t.Text)); angled = true; }
                    else { throw new ArgumentException("Expanded include must be one quoted or angled path."); }
                    if (!Uri.TryCreate(sourceUri, UriKind.Absolute, out Uri? fileUri) || !fileUri.IsFile) { throw new ArgumentException("Include requires a file URI."); }
                    IncludeResolution resolution = resolver.Resolve(fileUri.LocalPath, path, angled, configuration, dependencies, cancellation);
                    if (resolution.FailureKind == IncludeFailureKind.ResourceLimit) { throw new WorkspaceResourceLimitException(resolution.Problem!); }
                    WorkspaceFile file = resolution.File ?? throw new ArgumentException(resolution.Problem);
                    return Process(HlslSource.FromDocument(file.Snapshot), file.Uri, branch, depth + 1);
                });
            }
            try
            {
                foreach (HlslSource segment in sources)
                {
                    List<ConditionalCandidate> next = new List<ConditionalCandidate>();
                    foreach (var state in states)
                    {
                        var result = Process(segment, uri, state.Environment, 0);
                        limitations.AddRange(result.Limitations.Take(Math.Max(0, 64 - limitations.Count)));
                        foreach (var candidate in result.Candidates)
                        {
                            var combined = state.Tokens.Concat(candidate.Tokens).ToList();
                            if (next.Count >= 32 || combined.Count > 100000) { throw new IOException("Entry candidate/output budget exceeded."); }
                            next.Add(new ConditionalCandidate(candidate.Environment, combined, state.Conditions.Concat(candidate.Conditions).ToList()));
                        }
                    }
                    states = next;
                    if (limitations.Count != 0) { break; }
                }
            }
            catch (Exception error) when (error is ArgumentException || error is IOException || error is UnauthorizedAccessException)
            { limitations.Add(error.Message); states.Clear(); }
            return new PreprocessedEntry(states, limitations.Take(64).ToList(), dependencies);
        }
    }
}
