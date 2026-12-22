using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.Semantics;
using ShaderLab.Syntax;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Text;

namespace ShaderLab.LanguageServer.Features
{
    // Deliberately conservative local rename: certifies a closed function's local
    // variable or parameter and re-verifies full parse+bind equivalence on the
    // hypothetical document snapshot before emitting any edits.
    internal static class LocalRenameProvider
    {
        internal const int MaximumTokens = 32768;
        private static readonly HashSet<string> TypeModifiers = new(StringComparer.Ordinal)
        {
            "const", "static", "uniform", "extern", "inline", "in", "out", "inout",
            "row_major", "column_major", "groupshared", "precise", "volatile",
            "nointerpolation", "centroid", "linear", "noperspective", "sample"
        };
        private static readonly HashSet<string> AllowedMetadataPragmas = new(StringComparer.Ordinal)
        {
            "vertex", "fragment", "hull", "domain", "geometry", "kernel", "target",
            "require", "exclude_renderers", "only_renderers", "prefer_hlslcc",
            "enable_d3d11_debug_symbols", "editor_sync_compilation", "fragmentoption",
            "once", "surface", "multi_compile", "multi_compile_local",
            "multi_compile_fragment", "multi_compile_vertex", "multi_compile_local_fragment",
            "multi_compile_local_vertex", "multi_compile_fog",
            "multi_compile_instancing", "multi_compile_fwdbase", "multi_compile_fwdadd",
            "multi_compile_shadowcaster", "shader_feature", "shader_feature_local",
            "shader_feature_fragment", "shader_feature_vertex", "shader_feature_local_fragment",
            "shader_feature_local_vertex", "instancing_options", "skip_variants"
        };
        private static readonly HashSet<string> Reserved = new((
            "asm asm_fragment auto bool break case catch cbuffer centroid char class column_major compile compile_fragment " +
            "CompileShader const const_cast continue default delete discard do double dword dynamic_cast else enum explicit export extern " +
            "false float for friend fxgroup goto groupshared half if in inline inout int interface line lineadj linear long matrix " +
            "mutable namespace new nointerpolation noperspective NULL operator out packoffset pass pixelfragment point precise private protected " +
            "public register reinterpret_cast return row_major sample sampler sampler1D sampler2D sampler3D samplerCUBE sampler_state " +
            "SamplerState SamplerComparisonState shared short signed sizeof snorm stateblock stateblock_state static static_cast string struct " +
            "switch tbuffer technique technique10 technique11 template texture this throw true try typedef typename triangle triangleadj " +
            "uint uniform union unorm unsigned using vector vertexfragment virtual void volatile wchar_t while globallycoherent " +
            "export namespace NULL nullptr compile_fragment interface dword uint64_t int64_t float16_t uint16_t int16_t " +
            "Buffer ByteAddressBuffer " +
            "StructuredBuffer AppendStructuredBuffer ConsumeStructuredBuffer InputPatch OutputPatch PointStream LineStream TriangleStream " +
            "RaytracingAccelerationStructure").Split(' ', StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);

        // Explicit exclusion is required: the structural lexer/binder deliberately do
        // not recognize every HLSL keyword/type. Sources and conservative policy are
        // recorded in docs/stage8a-local-rename.md (Microsoft HLSL appendix + DXC SemaHLSL).
        private static readonly HashSet<string> BuiltInNames = new((
            "BlendState DepthStencilState RasterizerState DepthStencilView RenderTargetView " +
            "ComputeShader DomainShader GeometryShader HullShader Hullshader PixelShader VertexShader " +
            "StateBlock Rasterizer DepthStencil Blend ConstantBuffer " +
            "FeedbackTexture2D FeedbackTexture2DArray " +
            "RayDesc BuiltInTriangleIntersectionAttributes BuiltInTrianglePositions " +
            "StateObjectConfig GlobalRootSignature LocalRootSignature SubobjectToExportsAssociation SubobjectToExportsAssocation " +
            "RaytracingShaderConfig RaytracingPipelineConfig RaytracingPipelineConfig1 TriangleHitGroup ProceduralPrimitiveHitGroup " +
            "RayQuery HEAP_Resource HEAP_Sampler EmptyNodeInput DispatchNodeInputRecord GroupNodeInputRecords ThreadNodeInputRecord " +
            "NodeOutput EmptyNodeOutput NodeOutputArray EmptyNodeOutputArray ThreadNodeOutputRecords GroupNodeOutputRecords HitObject " +
            "SubpassInput SubpassInputMS SpirvType SpirvOpaqueType integral_constant Literal ext_type ext_result_id BufferPointer " +
            "SampledTexture1D SampledTexture1DArray SampledTexture2D SampledTexture2DArray SampledTexture2DMS SampledTexture2DMSArray " +
            "SampledTextureCUBE SampledTextureCUBEArray SampledTexture3D " +
            "sbyte byte ushort ulong null wave_t center reordercoherent indices vertices primitives payload Technique static_assert"
            ).Split(' ', StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);
        private static readonly string[] NumericTypeBases =
            { "void", "bool", "int", "uint", "half", "float", "double", "sbyte", "byte", "short", "ushort", "long", "ulong", "dword" };
        private static readonly string[] BuiltinValueScalars = { "bool", "int", "uint", "half", "float", "double" };

        internal static bool ValidName(string name)
        {
            if (name.Length == 0 || name.Length > HlslLexer.MaximumSourceLength || Reserved.Contains(name) || BuiltInNames.Contains(name) || name.StartsWith("__", StringComparison.Ordinal)) { return false; }
            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                if (!(c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or '_' || i > 0 && c is >= '0' and <= '9')) { return false; }
            }
            // Built-in numeric/resource type spellings are not ordinary identifiers.
            if (NumericTypeBases.Any(t => name == t || name.StartsWith(t, StringComparison.Ordinal) && name.Length > t.Length && char.IsDigit(name[t.Length]))) { return false; }
            // FXC treats these legacy effect object names case-insensitively.
            if (name.Equals("texture", StringComparison.OrdinalIgnoreCase) || name.Equals("pixelshader", StringComparison.OrdinalIgnoreCase)
                || name.Equals("vertexshader", StringComparison.OrdinalIgnoreCase)) { return false; }
            if (name.StartsWith("Texture", StringComparison.Ordinal) || name.StartsWith("RW", StringComparison.Ordinal)
                || name.StartsWith("RasterizerOrdered", StringComparison.Ordinal) || name.StartsWith("min10", StringComparison.Ordinal)
                || name.StartsWith("min12", StringComparison.Ordinal) || name.StartsWith("min16", StringComparison.Ordinal)) { return false; }
            return true;
        }

        internal sealed record Proof(HlslSymbol Target, IReadOnlyList<TextSpan> Spans, TextSpan Selection, HlslSemanticResult Entry, DocumentAnalysis Host, bool StandaloneHlsl);

        internal static Proof? Prepare(DocumentAnalysis analysis, int offset, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (analysis.Limitation != null) { return null; }

            HlslSemanticResult? entry = null;
            bool standalone = false;
            if (analysis.Parse != null)
            {
                if (analysis.Parse.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error)) { return null; }
                var entries = analysis.EmbeddedHlsl.Where(e => e.Program.ContentSpan.Start <= offset && offset < e.Program.ContentSpan.End).ToList();
                if (entries.Count != 1) { return null; }
                var embedded = entries[0];
                if ((embedded.Program.Kind != ShaderLabNodeKind.HlslProgram && embedded.Program.Kind != ShaderLabNodeKind.CgProgram) ||
                    !embedded.Program.IsTerminated || embedded.Semantics == null)
                { return null; }
                entry = embedded.Semantics;
            }
            else if (analysis.HlslSemantics != null)
            {
                entry = analysis.HlslSemantics;
                standalone = true;
            }
            else
            {
                return null;
            }

            var parse = entry.Parse;
            if (parse.Lex.Diagnostics.Count != 0 || parse.Lex.Tokens.Count > MaximumTokens) { return null; }

            var declarations = entry.Symbols.ToDictionary(s => s.Declaration);
            var bindings = entry.Bindings.ToDictionary(b => b.Span);
            var declaredStructNames = new HashSet<string>(entry.Symbols.Where(s => s.Kind == HlslSymbolKind.Structure).Select(s => s.Name), StringComparer.Ordinal);

            // Locate token at offset first using binary search.
            HlslToken? selection = FindToken(parse.Lex.Tokens, offset);
            if (selection == null || selection.Kind != HlslTokenKind.Identifier) { return null; }
            HlslSymbol? target = declarations.GetValueOrDefault(selection.Span);
            if (target == null && bindings.TryGetValue(selection.Span, out var selBinding) && selBinding.Candidates.Count == 1) { target = selBinding.Candidates[0]; }
            if (target == null || target.Kind != HlslSymbolKind.Parameter && target.Kind != HlslSymbolKind.Variable || target.Scope.Parent == null) { return null; }
            for (var scope = target.Scope; scope.Parent != null; scope = scope.Parent) { if (!scope.IsClosed) { return null; } }
            if (entry.Symbols.Any(s => !ReferenceEquals(s, target) && s.Name == target.Name && ReferenceEquals(s.Scope, target.Scope))) { return null; }

            // Find the enclosing function node that owns target.
            HlslNode? enclosingFunction = FindEnclosingFunction(parse.Root, target.Declaration);
            HlslNode? functionBody = enclosingFunction?.Elements.OfType<HlslNode>().FirstOrDefault(n => n.Kind == HlslNodeKind.Block);
            if (enclosingFunction == null || functionBody == null) { return null; }

            // Analyze directives:
            // - Never allow #define/#undef/#include/#pragma inside the enclosing function body.
            // - Allow balanced #if/#ifdef/#ifndef/#elif/#else/#endif inside the function body
            //   when none of their directive arguments reference target.Name (and the enclosing
            //   function header/braces themselves are not wrapped in a non-header-guard #if).
            // - Never allow any #define matching target.Name (or any non-guard #define whose macro is referenced in the function).
            string? headerGuardName = DetectFileHeaderGuard(parse.Lex, analysis.Source.Text);
            bool hasIncludes = false;
            var definedMacros = new HashSet<string>(StringComparer.Ordinal);
            foreach (var directive in parse.Lex.Directives)
            {
                token.ThrowIfCancellationRequested();
                bool insideFunction = directive.Token.Span.Start >= enclosingFunction.Span.Start && directive.Token.Span.End <= enclosingFunction.Span.End;
                if (directive.Name is "if" or "ifdef" or "ifndef" or "elif" or "else" or "endif")
                {
                    if (insideFunction && ContainsWord(analysis.Source.Text, directive.ArgumentsSpan, target.Name))
                    { return null; }
                    continue;
                }
                if (insideFunction) { return null; }
                if (directive.Name == "include" || directive.Name == "include_with_pragmas")
                {
                    hasIncludes = true;
                    continue;
                }
                if (directive.Name == "pragma")
                {
                    if (!IsAllowedMetadataPragma(directive, analysis.Source.Text)) { return null; }
                    continue;
                }
                if (directive.Name == "define")
                {
                    string macroName = FirstWord(analysis.Source.Text, directive.ArgumentsSpan);
                    if (macroName.Length == 0 || macroName == target.Name) { return null; }
                    if ((headerGuardName == null || macroName != headerGuardName) && !IsPureConstantDefine(analysis.Source.Text, directive.ArgumentsSpan, macroName))
                    {
                        definedMacros.Add(macroName);
                    }
                    continue;
                }
                if (directive.Name == "undef") { continue; }
                return null;
            }

            // The enclosing function itself must have zero parse diagnostics.
            // Outside the function, non-error recovery diagnostics on Unity macros (e.g.
            // CBUFFER_START, TEXTURE2D, UNITY_VERTEX_INPUT_INSTANCE_ID) in files with #include
            // are tolerated and re-verified for exact 1:1 equivalence in ValidateProposal.
            foreach (var diag in parse.Diagnostics)
            {
                if (diag.Span.End > enclosingFunction.Span.Start && diag.Span.Start < enclosingFunction.Span.End)
                { return null; }
                if (!hasIncludes && diag.Code != HlslDiagnosticCode.UnsupportedSyntax)
                { return null; }
            }

            // Verify enclosing function's own signature and body delimiters are not wrapped in a
            // non-header-guard conditional branch.
            HlslToken? bodyOpen = functionBody.Elements.OfType<HlslToken>().FirstOrDefault(t => t.Text == "{");
            HlslToken? bodyClose = functionBody.Elements.OfType<HlslToken>().LastOrDefault(t => t.Text == "}");
            if (bodyOpen == null || bodyClose == null || bodyOpen.IsMissing || bodyClose.IsMissing) { return null; }
            var baseBranchPath = bodyOpen.BranchPath;
            if (baseBranchPath.Count != 0 && !(headerGuardName != null && baseBranchPath.Count == 1)) { return null; }
            if (!BranchPathEquals(bodyClose.BranchPath, baseBranchPath)) { return null; }

            // Walk the enclosing function AST to verify supported syntax and collect safe non-bound token spans.
            var typeTokens = new HashSet<TextSpan>();
            var allowedMemberTokens = new HashSet<TextSpan>();
            var metadataTokens = new HashSet<TextSpan>();
            var targetDeclContainerHasAnnotation = false;
            var pending = new Stack<HlslNode>();
            pending.Push(enclosingFunction);
            while (pending.Count > 0)
            {
                token.ThrowIfCancellationRequested();
                var node = pending.Pop();
                if (!Supported(node.Kind)) { return null; }
                if (node.Kind == HlslNodeKind.Function && !node.Elements.OfType<HlslNode>().Any(n => n.Kind == HlslNodeKind.Block)) { return null; }
                if (node.Kind is HlslNodeKind.Parameter or HlslNodeKind.Declaration)
                {
                    bool ownsTarget = node.Elements.OfType<HlslToken>().Any(t => t.Span.Equals(target.Declaration));
                    if (ownsTarget && node.Elements.OfType<HlslNode>().Any(c => c.Kind == HlslNodeKind.Annotation))
                    { targetDeclContainerHasAnnotation = true; }
                }
                if (node.Kind == HlslNodeKind.Directive) { continue; }
                if (node.Kind is HlslNodeKind.Attribute or HlslNodeKind.Annotation)
                {
                    // Never allow the target identifier inside attributes ([unroll(x)]) or annotations (float a[x] / : TEXCOORD0).
                    if (ContainsIdentifier(node, target.Name, token)) { return null; }
                    CollectAllTokens(node, metadataTokens);
                    continue;
                }
                if (node.Kind == HlslNodeKind.MemberExpression)
                {
                    // Format: [receiverNode, '.', memberToken]
                    HlslToken? memberToken = node.Elements.Count >= 3 ? node.Elements[2] as HlslToken : null;
                    if (memberToken == null || memberToken.IsMissing) { return null; }
                    if (bindings.TryGetValue(memberToken.Span, out var memberBind) && memberBind.Candidates.Count == 1)
                    {
                        allowedMemberTokens.Add(memberToken.Span);
                    }
                    else if (IsValidVectorSwizzle(memberToken.Text) && IsVectorOrExternalReceiver(node.Elements[0], declarations, bindings, hasIncludes))
                    {
                        allowedMemberTokens.Add(memberToken.Span);
                    }
                    else if (hasIncludes && !IsScalarKnownReceiver(node.Elements[0], declarations, bindings))
                    {
                        allowedMemberTokens.Add(memberToken.Span);
                    }
                    else
                    {
                        return null;
                    }
                    if (node.Elements[0] is HlslNode receiverNode) { pending.Push(receiverNode); }
                    continue;
                }
                foreach (var element in node.Elements)
                {
                    if (element is HlslToken t)
                    {
                        if (t.IsMissing) { return null; }
                        if (node.Kind == HlslNodeKind.Type)
                        {
                            if (!IsAllowedTypeToken(t.Text, declaredStructNames, hasIncludes)) { return null; }
                            typeTokens.Add(t.Span);
                        }
                    }
                    else if (element is HlslNode child) { pending.Push(child); }
                }
            }
            if (targetDeclContainerHasAnnotation) { return null; }

            // Verify every token inside the enclosing function.
            foreach (var t in parse.Lex.Tokens)
            {
                token.ThrowIfCancellationRequested();
                if (t.Span.End <= enclosingFunction.Span.Start || t.Span.Start >= enclosingFunction.Span.End) { continue; }
                if (t.Kind == HlslTokenKind.Bad) { return null; }
                // Every token inside the enclosing function must stay at or nested inside the function's base branch path.
                if (!BranchPathStartsWith(t.BranchPath, baseBranchPath)) { return null; }
                // Header/parameter tokens before the body opening brace must sit at the function's base branch path.
                if (t.Span.End <= bodyOpen.Span.Start && !BranchPathEquals(t.BranchPath, baseBranchPath)) { return null; }
                if (t.Kind != HlslTokenKind.Identifier) { continue; }
                // Reject if the function directly invokes a non-guard #define macro declared in this file.
                if (definedMacros.Contains(t.Text)) { return null; }
                if (analysis.Source.Text.Substring(t.Span.Start, t.Span.Length) != t.Text) { return null; }
                if (declarations.ContainsKey(t.Span) || typeTokens.Contains(t.Span) || allowedMemberTokens.Contains(t.Span) || metadataTokens.Contains(t.Span)) { continue; }
                if (bindings.TryGetValue(t.Span, out var b))
                {
                    if (b.Candidates.Count == 1) { continue; }
                    if (b.Candidates.Count > 1)
                    {
                        if (t.Text != target.Name && !b.Candidates.Contains(target)) { continue; }
                        return null;
                    }
                }
                // Known HLSL intrinsics (saturate, dot, lerp, etc.) and built-in vector/matrix constructors (float4, half3, etc.).
                if (IntrinsicDocumentation.IsKnownIntrinsic(t.Text) || IsBuiltinNumericOrVectorOrMatrix(t.Text)) { continue; }
                // In files with #include, non-target external symbols (e.g. URP helpers/macros like GetMainLight)
                // do not prevent renaming a strictly function-local variable/parameter, as long as they don't match target.Name.
                if (hasIncludes && t.Text != target.Name && !definedMacros.Contains(t.Text)) { continue; }
                return null;
            }

            var spans = new List<TextSpan> { target.Declaration };
            foreach (var b in entry.Bindings)
            {
                token.ThrowIfCancellationRequested();
                if (!b.Candidates.Contains(target)) { continue; }
                if (b.Candidates.Count != 1 || b.Name != target.Name) { return null; }
                if (b.Span.Start < enclosingFunction.Span.Start || b.Span.End > enclosingFunction.Span.End) { return null; }
                spans.Add(b.Span);
            }
            foreach (var span in spans)
            { if (analysis.Source.Text.Substring(span.Start, span.Length) != target.Name) { return null; } }
            return new Proof(target, spans.OrderBy(s => s.Start).ToArray(), selection.Span, entry, analysis, standalone);
        }

        internal static bool CanRename(Proof proof, string name, CancellationToken token)
        {
            if (!ValidName(name) || name == proof.Target.Name) { return false; }
            // Intentional false negatives: rejecting any existing spelling in the unit proves BOTH
            // target-use capture and capture of pre-existing new-name uses impossible.
            foreach (var t in proof.Entry.Parse.Lex.Tokens)
            { token.ThrowIfCancellationRequested(); if (t.Text == name) { return false; } }
            foreach (var d in proof.Entry.Parse.Lex.Directives)
            {
                token.ThrowIfCancellationRequested();
                if (d.Name == "define" && FirstWord(proof.Host.Source.Text, d.ArgumentsSpan) == name) { return false; }
                if (d.Name is "if" or "ifdef" or "ifndef" or "elif" or "undef" && ContainsWord(proof.Host.Source.Text, d.ArgumentsSpan, name)) { return false; }
            }
            return ValidateProposal(proof, name, token);
        }

        // Reparse/rebind an immutable hypothetical snapshot, never a fake open document.
        // Declaration source coordinates are the canonical correspondence across binders;
        // per-analysis symbol IDs are deliberately not compared across snapshots.
        private static bool ValidateProposal(Proof proof, string name, CancellationToken token)
        {
            var source = proof.Entry.Parse.Lex.Source;
            long length = source.Document.Length + (long)(name.Length - proof.Target.Name.Length) * proof.Spans.Count;
            if (length > HlslLexer.MaximumSourceLength) { return false; }
            var replacements = new HashSet<TextSpan>(proof.Spans);
            var text = new System.Text.StringBuilder((int)length);
            int previous = 0;
            foreach (var span in proof.Spans)
            {
                token.ThrowIfCancellationRequested();
                if (span.Start < previous) { return false; }
                text.Append(source.Document.Text, previous, span.Start - previous); text.Append(name); previous = span.End;
            }
            text.Append(source.Document.Text, previous, source.Document.Length - previous);
            var hypothetical = new TextSnapshot(text.ToString(), source.Document.Version);
            // Prefix counts permit bounded O(log edits) source-coordinate translation.
            var starts = proof.Spans.Select(s => s.Start).ToArray();
            int delta = name.Length - proof.Target.Name.Length;
            int MapOffset(int offset)
            {
                int index = Array.BinarySearch(starts, offset);
                int before = index >= 0 ? index : ~index;
                return offset + before * delta;
            }
            TextSpan Map(TextSpan span) => new(MapOffset(span.Start), replacements.Contains(span) ? name.Length : MapOffset(span.End) - MapOffset(span.Start));
            HlslParseResult parsed;
            try
            {
                if (!proof.StandaloneHlsl)
                {
                    // Host terminators are lexically significant too (for example ENDHLSL / ENDCG).
                    // Certify the same actual Program boundaries after the hypothetical edit.
                    var host = ShaderLabParser.Parse(hypothetical, token);
                    if (host.Diagnostics.Count != (proof.Host.Parse?.Diagnostics.Count ?? 0) ||
                        host.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error)) { return false; }
                    var plans = HlslEntryPlan.Create(host.Root, token);
                    if (plans.Count != proof.Host.EntryPlans.Count) { return false; }
                    for (int i = 0; i < plans.Count; i++)
                    {
                        var old = proof.Host.EntryPlans[i]; var next = plans[i];
                        if (old.Program.Kind != next.Program.Kind || !Map(old.Program.ContentSpan).Equals(next.Program.ContentSpan) || old.Segments.Count != next.Segments.Count) { return false; }
                    }
                }
                parsed = HlslParser.Parse(new HlslSource(hypothetical, Map(source.ContentSpan)), token);
            }
            catch (ArgumentException) { return false; }
            if (parsed.Diagnostics.Count != proof.Entry.Parse.Diagnostics.Count || parsed.Lex.Diagnostics.Count != 0 || parsed.Lex.Tokens.Count != proof.Entry.Parse.Lex.Tokens.Count) { return false; }
            for (int i = 0; i < parsed.Lex.Tokens.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                var old = proof.Entry.Parse.Lex.Tokens[i]; var next = parsed.Lex.Tokens[i];
                if (!next.Span.Equals(Map(old.Span)) || next.Kind != old.Kind || next.Text != (replacements.Contains(old.Span) ? name : old.Text)) { return false; }
            }
            var rebound = HlslBinder.Bind(parsed, token);
            if (rebound.Symbols.Count != proof.Entry.Symbols.Count || rebound.Bindings.Count != proof.Entry.Bindings.Count) { return false; }
            var symbols = rebound.Symbols.ToDictionary(s => s.Declaration);
            foreach (var old in proof.Entry.Symbols)
            {
                token.ThrowIfCancellationRequested();
                if (!symbols.TryGetValue(Map(old.Declaration), out var next) || next.Kind != old.Kind ||
                    next.Name != (ReferenceEquals(old, proof.Target) ? name : old.Name) || next.Type.Name != old.Type.Name) { return false; }
                var a = old.Scope; var b = next.Scope;
                while (true)
                {
                    if (!Map(a.Span).Equals(b.Span) || a.IsClosed != b.IsClosed || (a.Parent == null) != (b.Parent == null)) { return false; }
                    if (a.Parent == null) { break; }
                    a = a.Parent; b = b.Parent!;
                }
            }
            var bindings = rebound.Bindings.ToDictionary(b => b.Span);
            foreach (var old in proof.Entry.Bindings)
            {
                token.ThrowIfCancellationRequested();
                if (!bindings.TryGetValue(Map(old.Span), out var next) || next.Name != (replacements.Contains(old.Span) ? name : old.Name) || next.Candidates.Count != old.Candidates.Count) { return false; }
                var candidates = new HashSet<TextSpan>(next.Candidates.Select(s => s.Declaration));
                foreach (var candidate in old.Candidates)
                { if (!candidates.Remove(Map(candidate.Declaration))) { return false; } }
                if (candidates.Count != 0) { return false; }
            }
            return true;
        }

        private static HlslToken? FindToken(IReadOnlyList<HlslToken> tokens, int offset) =>
            HlslTokenLookup.FindToken(tokens, offset);

        private static HlslNode? FindEnclosingFunction(HlslNode root, TextSpan declaration)
        {
            foreach (var element in root.Elements)
            {
                if (element is not HlslNode node) { continue; }
                if (node.Span.Start <= declaration.Start && declaration.End <= node.Span.End)
                {
                    if (node.Kind == HlslNodeKind.Function) { return node; }
                    var nested = FindEnclosingFunction(node, declaration);
                    if (nested != null) { return nested; }
                }
            }
            return null;
        }

        private static string? DetectFileHeaderGuard(HlslLexResult lex, string text)
        {
            if (lex.Directives.Count < 3) { return null; }
            var first = lex.Directives[0];
            var second = lex.Directives[1];
            if (first.Name != "ifndef" || second.Name != "define") { return null; }
            if (!lex.Directives.Skip(2).Any(d => d.Name == "endif")) { return null; }
            string guard = FirstWord(text, first.ArgumentsSpan);
            if (guard.Length == 0) { return null; }
            string secondName = FirstWord(text, second.ArgumentsSpan);
            if (secondName != guard) { return null; }
            return guard;
        }

        private static bool IsPureConstantDefine(string text, TextSpan argumentsSpan, string macroName)
        {
            int start = argumentsSpan.Start;
            int end = argumentsSpan.End;
            while (start < end && char.IsWhiteSpace(text[start])) { start++; }
            start += macroName.Length;
            // Function-like macro "#define FOO(x) ..." is never a pure constant.
            if (start < end && text[start] == '(') { return false; }
            bool inLineComment = false;
            for (int i = start; i < end; i++)
            {
                char c = text[i];
                if (inLineComment) { continue; }
                if (c == '/' && i + 1 < end && text[i + 1] == '/') { inLineComment = true; continue; }
                if (c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or '_')
                {
                    // Allow numeric float/uint suffixes (f, u, e, x) only immediately after a digit.
                    if (i > start && char.IsDigit(text[i - 1]) && c is 'f' or 'F' or 'u' or 'U' or 'e' or 'E' or 'x' or 'X') { continue; }
                    return false;
                }
            }
            return true;
        }

        private static bool IsAllowedMetadataPragma(HlslDirective directive, string text)
        {
            string word = FirstWord(text, directive.ArgumentsSpan);
            return word.Length != 0 && AllowedMetadataPragmas.Contains(word);
        }

        private static string FirstWord(string text, TextSpan span)
        {
            int start = span.Start;
            while (start < span.End && char.IsWhiteSpace(text[start])) { start++; }
            int end = start;
            while (end < span.End && (char.IsLetterOrDigit(text[end]) || text[end] == '_')) { end++; }
            return end > start ? text.Substring(start, end - start) : "";
        }

        private static bool ContainsWord(string text, TextSpan span, string word)
        {
            if (word.Length == 0 || span.Length < word.Length) { return false; }
            int i = span.Start;
            while (i < span.End)
            {
                if (char.IsLetter(text[i]) || text[i] == '_')
                {
                    int start = i;
                    i++;
                    while (i < span.End && (char.IsLetterOrDigit(text[i]) || text[i] == '_')) { i++; }
                    if (i - start == word.Length && string.CompareOrdinal(text, start, word, 0, word.Length) == 0)
                    {
                        return true;
                    }
                }
                else
                {
                    i++;
                }
            }
            return false;
        }

        private static bool BranchPathEquals(IReadOnlyList<int> left, IReadOnlyList<int> right)
        {
            if (left.Count != right.Count) { return false; }
            for (int i = 0; i < left.Count; i++) { if (left[i] != right[i]) { return false; } }
            return true;
        }

        private static bool BranchPathStartsWith(IReadOnlyList<int> path, IReadOnlyList<int> prefix)
        {
            if (path.Count < prefix.Count) { return false; }
            for (int i = 0; i < prefix.Count; i++) { if (path[i] != prefix[i]) { return false; } }
            return true;
        }

        private static bool IsAllowedTypeToken(string name, HashSet<string> declaredStructNames, bool hasIncludes)
        {
            if (name == "void" || TypeModifiers.Contains(name) || declaredStructNames.Contains(name)) { return true; }
            if (IsBuiltinNumericOrVectorOrMatrix(name)) { return true; }
            if (name is "<" or ">" or "," or "Texture2D" or "Texture3D" or "TextureCube" or "Texture2DArray" or "SamplerState" or "SamplerComparisonState") { return true; }
            if (hasIncludes && name.Length > 0 && (char.IsLetter(name[0]) || name[0] == '_')) { return true; }
            return false;
        }

        private static bool IsBuiltinNumericOrVectorOrMatrix(string name)
        {
            foreach (string scalar in BuiltinValueScalars)
            {
                if (!name.StartsWith(scalar, StringComparison.Ordinal)) { continue; }
                string suffix = name.Substring(scalar.Length);
                if (suffix.Length == 0) { return true; }
                if (suffix.Length == 1 && suffix[0] is >= '1' and <= '4') { return true; }
                if (suffix.Length == 3 && suffix[0] is >= '1' and <= '4' && suffix[1] == 'x' && suffix[2] is >= '1' and <= '4') { return true; }
            }
            return name.StartsWith("min16", StringComparison.Ordinal) || name.StartsWith("min10", StringComparison.Ordinal);
        }

        private static bool IsVectorTypeName(string typeName)
        {
            foreach (string scalar in BuiltinValueScalars)
            {
                if (typeName.Length == scalar.Length + 1 && typeName.StartsWith(scalar, StringComparison.Ordinal) &&
                    typeName[^1] is >= '2' and <= '4')
                { return true; }
            }
            return false;
        }

        private static bool IsScalarTypeName(string typeName)
        {
            return Array.IndexOf(BuiltinValueScalars, typeName) >= 0;
        }

        private static bool IsValidVectorSwizzle(string text)
        {
            if (text.Length is < 1 or > 4) { return false; }
            bool xyzw = true, rgba = true;
            foreach (char c in text)
            {
                if (c is not ('x' or 'y' or 'z' or 'w')) { xyzw = false; }
                if (c is not ('r' or 'g' or 'b' or 'a')) { rgba = false; }
            }
            return xyzw || rgba;
        }

        private static string? TryReceiverType(SyntaxNode receiver, Dictionary<TextSpan, HlslSymbol> declarations, Dictionary<TextSpan, HlslBinding> bindings)
        {
            if (receiver is HlslNode node && node.Kind == HlslNodeKind.NameExpression &&
                node.Elements.Count == 1 && node.Elements[0] is HlslToken id)
            {
                if (bindings.TryGetValue(id.Span, out var b) && b.Candidates.Count == 1) { return b.Candidates[0].Type.Name; }
                if (declarations.TryGetValue(id.Span, out var s)) { return s.Type.Name; }
            }
            return null;
        }

        private static bool IsVectorOrExternalReceiver(SyntaxNode receiver, Dictionary<TextSpan, HlslSymbol> declarations, Dictionary<TextSpan, HlslBinding> bindings, bool hasIncludes)
        {
            string? type = TryReceiverType(receiver, declarations, bindings);
            if (type != null)
            {
                if (IsVectorTypeName(type)) { return true; }
                if (IsScalarTypeName(type)) { return false; }
                return hasIncludes;
            }
            // Chained member/call/index expressions (e.g. input.uv.xy or arr[i].xyz)
            return receiver is HlslNode n && n.Kind is HlslNodeKind.MemberExpression or HlslNodeKind.CallExpression or HlslNodeKind.IndexExpression or HlslNodeKind.ParenthesizedExpression or HlslNodeKind.CastExpression;
        }

        private static bool IsScalarKnownReceiver(SyntaxNode receiver, Dictionary<TextSpan, HlslSymbol> declarations, Dictionary<TextSpan, HlslBinding> bindings)
        {
            string? type = TryReceiverType(receiver, declarations, bindings);
            return type != null && IsScalarTypeName(type);
        }

        private static bool ContainsIdentifier(HlslNode node, string name, CancellationToken token)
        {
            var stack = new Stack<HlslNode>();
            stack.Push(node);
            while (stack.Count > 0)
            {
                token.ThrowIfCancellationRequested();
                var current = stack.Pop();
                foreach (var element in current.Elements)
                {
                    if (element is HlslToken t && t.Kind == HlslTokenKind.Identifier && t.Text == name) { return true; }
                    if (element is HlslNode child) { stack.Push(child); }
                }
            }
            return false;
        }

        private static void CollectAllTokens(HlslNode node, HashSet<TextSpan> spans)
        {
            var stack = new Stack<HlslNode>();
            stack.Push(node);
            while (stack.Count > 0)
            {
                var current = stack.Pop();
                foreach (var element in current.Elements)
                {
                    if (element is HlslToken t) { spans.Add(t.Span); }
                    else if (element is HlslNode child) { stack.Push(child); }
                }
            }
        }

        private static bool Supported(HlslNodeKind kind) => kind is
            HlslNodeKind.CompilationUnit or HlslNodeKind.Directive or HlslNodeKind.Struct or HlslNodeKind.ConstantBuffer or
            HlslNodeKind.Function or HlslNodeKind.Parameter or HlslNodeKind.Type or
            HlslNodeKind.Attribute or HlslNodeKind.AttributedStatement or HlslNodeKind.Annotation or
            HlslNodeKind.Block or HlslNodeKind.Declaration or HlslNodeKind.Declarator or HlslNodeKind.EmptyStatement or
            HlslNodeKind.ExpressionStatement or HlslNodeKind.ReturnStatement or HlslNodeKind.JumpStatement or
            HlslNodeKind.IfStatement or HlslNodeKind.ForStatement or HlslNodeKind.WhileStatement or HlslNodeKind.DoStatement or
            HlslNodeKind.SwitchStatement or HlslNodeKind.CaseLabel or
            HlslNodeKind.NameExpression or HlslNodeKind.LiteralExpression or HlslNodeKind.UnaryExpression or
            HlslNodeKind.BinaryExpression or HlslNodeKind.AssignmentExpression or HlslNodeKind.ConditionalExpression or
            HlslNodeKind.CallExpression or HlslNodeKind.MemberExpression or HlslNodeKind.IndexExpression or
            HlslNodeKind.ParenthesizedExpression or HlslNodeKind.CastExpression or HlslNodeKind.InitializerExpression;
    }
}
