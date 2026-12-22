using System;
using System.Collections.Generic;
using System.Threading;
using ShaderLab.Syntax;

namespace ShaderLab.LanguageServer.Analysis
{
    /// <summary>Ordered original source segments, not concatenated syntax or merged bindings.</summary>
    public sealed class HlslEntryPlan
    {
        internal HlslEntryPlan(EmbeddedProgramNode program, List<EmbeddedProgramNode> segments)
        { Program = program; Segments = segments.AsReadOnly(); }
        public EmbeddedProgramNode Program { get; }
        public IReadOnlyList<EmbeddedProgramNode> Segments { get; }

        public static IReadOnlyList<HlslEntryPlan> Create(ShaderLabNode root, CancellationToken token = default)
        {
            List<HlslEntryPlan> entries = new List<HlslEntryPlan>();
            Visit(root, new List<EmbeddedProgramNode>(), entries, token);
            return entries.AsReadOnly();
        }
        private static void Visit(ShaderLabNode scope, List<EmbeddedProgramNode> inherited, List<HlslEntryPlan> entries, CancellationToken token)
        {
            List<EmbeddedProgramNode> shared = new List<EmbeddedProgramNode>(inherited);
            // Includes belong to their containing Shader/SubShader scope, not to a sibling Pass.
            // Scope membership is independent of textual placement relative to a Program.
            if (scope.Kind == ShaderLabNodeKind.Shader || scope.Kind == ShaderLabNodeKind.SubShader)
            {
                foreach (SyntaxNode element in scope.Elements)
                {
                    if (element is EmbeddedProgramNode include && IsInclude(include)) { shared.Add(include); }
                }
            }
            foreach (SyntaxNode element in scope.Elements)
            {
                token.ThrowIfCancellationRequested();
                if (element is EmbeddedProgramNode program)
                {
                    if (IsInclude(program) || IsGlsl(program)) { continue; }
                    List<EmbeddedProgramNode> segments = shared.FindAll(include => IsCg(include) == IsCg(program));
                    segments.Add(program);
                    entries.Add(new HlslEntryPlan(program, segments));
                }
                else if (element is ShaderLabNode child) { Visit(child, shared, entries, token); }
            }
        }
        private static bool IsInclude(EmbeddedProgramNode node)
        { return node.Kind == ShaderLabNodeKind.CgInclude || node.Kind == ShaderLabNodeKind.HlslInclude; }
        private static bool IsCg(EmbeddedProgramNode node)
        { return node.Kind == ShaderLabNodeKind.CgInclude || node.Kind == ShaderLabNodeKind.CgProgram; }
        private static bool IsGlsl(EmbeddedProgramNode node)
        { return node.Kind == ShaderLabNodeKind.GlslInclude || node.Kind == ShaderLabNodeKind.GlslProgram; }
    }
}
