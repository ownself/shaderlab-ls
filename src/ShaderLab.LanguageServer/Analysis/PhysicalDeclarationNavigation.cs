using System;
using System.Collections.Generic;
using ShaderLab.Semantics;
using ShaderLab.Syntax;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Text;

namespace ShaderLab.LanguageServer.Analysis
{
    // A request-local, single-hop written-declaration query, never inferred type binding.
    internal sealed class PhysicalDeclarationNavigation
    {
        internal HlslToken Use { get; }
        internal HlslToken Root { get; }
        internal bool Member => !ReferenceEquals(Use, Root);
        internal bool GlobalVector { get; private set; }
        internal bool Global => !Member || GlobalVector;
        internal string DeclarationName => GlobalVector ? Root.Text : Use.Text;
        internal HlslToken? Swizzle { get; private set; }
        internal bool SwizzleQuery { get; private set; }
        internal List<string> SwizzleDescriptions { get; } = new();
        internal bool InvalidSwizzleType { get; private set; }
        internal bool Validated { get; private set; }
        internal bool LocalReceiverOrigin { get; private set; }
        private readonly List<(HlslToken Name, TextSpan Header, string Kind)> receiverOrigins = new();
        private readonly List<string> types = new();
        private PhysicalDeclarationNavigation(HlslToken use, HlslToken root) { Use = use; Root = root; }
        private static bool Same(string a, string b, Action tick)
        {
            if (a.Length != b.Length) { tick(); return false; }
            for (int i = 0; i < a.Length; i++) { tick(); if (a[i] != b[i]) { return false; } }
            return true;
        }
        internal static PhysicalDeclarationNavigation? Find(HlslParseResult parse, int offset, Action tick)
        {
            var tokens = parse.Lex.Tokens;
            for (int i = 0; i < tokens.Count; i++)
            {
                tick(); var use = tokens[i];
                if (!use.Span.Contains(offset) || use.Kind != HlslTokenKind.Identifier) { continue; }
                string previous = i == 0 ? "" : tokens[i - 1].Text;
                string next = i + 1 == tokens.Count ? "" : tokens[i + 1].Text;
                if (previous == ".")
                {
                    if (i >= 4 && tokens[i - 3].Text == ".")
                    {
                        var chain = Find(parse, tokens[i - 2].Span.Start, tick);
                        if (chain?.Swizzle != use) { return null; }
                        chain.SwizzleQuery = true; return chain;
                    }
                    if (i < 2 || tokens[i - 2].Kind != HlslTokenKind.Identifier || next == "[" || next == "(" ||
                        i > 2 && (tokens[i - 3].Text == "." || tokens[i - 3].Text == "->" || tokens[i - 3].Text == "::")) { return null; }
                    if (!Branches(use, tokens[i - 1], tick) || !Branches(use, tokens[i - 2], tick)) { return null; }
                    var result = new PhysicalDeclarationNavigation(use, tokens[i - 2]) { GlobalVector = next != "." && SwizzleWidth(use.Text, 4, tick) != 0 };
                    if (next == ".")
                    {
                        if (i + 2 >= tokens.Count || tokens[i + 2].Kind != HlslTokenKind.Identifier ||
                            i + 3 < tokens.Count && (tokens[i + 3].Text == "." || tokens[i + 3].Text == "[" || tokens[i + 3].Text == "(")) { return null; }
                        var swizzle = tokens[i + 2];
                        if (!Branches(use, swizzle, tick) || SwizzleWidth(swizzle.Text, 4, tick) == 0) { return null; }
                        result.Swizzle = swizzle;
                    }
                    return result;
                }
                if (next == "." && i + 2 < tokens.Count)
                {
                    var selection = tokens[i + 2];
                    if (selection.Kind != HlslTokenKind.Identifier || SwizzleWidth(selection.Text, 4, tick) == 0 ||
                        i + 3 < tokens.Count && (tokens[i + 3].Text == "." || tokens[i + 3].Text == "[" || tokens[i + 3].Text == "(") ||
                        !Branches(use, selection, tick)) { return null; }
                    return new(use, use) { Swizzle = selection, GlobalVector = true };
                }
                if (previous == "->" || previous == "::" || next == "(" || next == "::") { return null; }
                return new(use, use);
            }
            return null;
        }
        internal void Validate(HlslSemanticResult semantics, HlslToken root, Action tick)
        {
            tick(); if (!root.Span.Equals(Root.Span)) { return; }
            if (!Member)
            {
                ValidateGlobal(semantics, root, tick); return;
            }
            HlslBinding? binding = null;
            foreach (var candidate in semantics.Bindings) { tick(); if (candidate.Span.Equals(root.Span)) { binding = candidate; break; } }
            bool local = false;
            if (binding != null)
            {
                foreach (var candidate in binding.Candidates) { tick(); if (!ReferenceEquals(candidate.Scope, semantics.RootScope)) { local = true; } }
            }
            if (!local && Swizzle == null && SwizzleWidth(Use.Text, 4, tick) != 0)
            {
                ValidateGlobal(semantics, root, tick);
                if (Validated) { GlobalVector = true; Swizzle = Use; SwizzleQuery = true; }
                return;
            }
            GlobalVector = false;
            ValidateReceiver(semantics, binding, tick);
        }
        private void ValidateGlobal(HlslSemanticResult semantics, HlslToken root, Action tick)
        {
            // Absence of a binding alone is not scope evidence. The callback is reached only
            // after complete ordinary/projected function validation. Only ancestor scopes
            // can shadow this use; later/conditional declarations there still veto fallback.
            var scope = semantics.RootScope;
            bool enteredFunction = false;
            while (true)
            {
                tick(); HlslScope? containing = null;
                foreach (var child in scope.Children)
                {
                    tick(); if (!child.Span.Contains(root.Span.Start)) { continue; }
                    if (containing != null || !child.IsClosed) { return; }
                    containing = child;
                }
                if (containing == null) { break; }
                scope = containing; enteredFunction = true;
                foreach (var symbol in scope.Symbols)
                {
                    tick();
                    if ((symbol.Kind == HlslSymbolKind.Parameter || symbol.Kind == HlslSymbolKind.Variable) &&
                        Same(symbol.Name, Root.Text, tick)) { return; }
                }
            }
            Validated = enteredFunction;
        }
        private void ValidateReceiver(HlslSemanticResult semantics, HlslBinding? binding, Action tick)
        {
            if (binding == null || binding.Candidates.Count == 0 || binding.Candidates.Count > 128) { return; }
            var found = new List<string>();
            var origins = new List<(HlslToken Name, TextSpan Header, string Kind)>();
            var descriptions = new List<string>();
            bool vectorSelection = Swizzle == null && SwizzleWidth(Use.Text, 4, tick) != 0;
            if (vectorSelection)
            {
                Dictionary<int, int>? branchGroups = null;
                bool Exclusive(HlslSymbol left, HlslSymbol right)
                {
                    if (branchGroups == null)
                    {
                        branchGroups = new(); var groups = new Stack<int>();
                        foreach (var directive in semantics.Parse.Lex.Directives)
                        {
                            tick();
                            if ((directive.Name == "if" || directive.Name == "ifdef" || directive.Name == "ifndef") && directive.BranchId.HasValue) { groups.Push(directive.BranchId.Value); }
                            if (directive.BranchId.HasValue && groups.Count > 0) { branchGroups[directive.BranchId.Value] = groups.Peek(); }
                            if (directive.Name == "endif" && groups.Count > 0) { groups.Pop(); }
                        }
                    }
                    foreach (int a in left.BranchPath)
                    {
                        tick();
                        foreach (int b in right.BranchPath)
                        {
                            tick();
                            if (a != b && branchGroups.TryGetValue(a, out int first) && branchGroups.TryGetValue(b, out int second) && first == second) { return true; }
                        }
                    }
                    return false;
                }
                var checkedScopes = new HashSet<HlslScope>();
                foreach (var candidate in binding.Candidates)
                {
                    tick(); var scope = candidate.Scope;
                    if (!scope.IsClosed) { return; }
                    if (!checkedScopes.Add(scope)) { continue; }
                    var declarations = new List<HlslSymbol>();
                    // Lookup visibility excludes later declarations; duplicate safety must not.
                    foreach (var symbol in scope.Symbols)
                    {
                        tick();
                        if ((symbol.Kind != HlslSymbolKind.Parameter && symbol.Kind != HlslSymbolKind.Variable) || !Same(symbol.Name, Root.Text, tick)) { continue; }
                        foreach (var prior in declarations)
                        {
                            tick();
                            if (!Exclusive(prior, symbol))
                            {
                                // Keep the rejected declaration query from falling back to
                                // receiver-token local navigation in a macro projection.
                                InvalidSwizzleType = true; Validated = true; return;
                            }
                        }
                        declarations.Add(symbol);
                    }
                }
            }
            foreach (var symbol in binding.Candidates)
            {
                tick();
                if (symbol.Kind != HlslSymbolKind.Parameter && symbol.Kind != HlslSymbolKind.Variable || ReferenceEquals(symbol.Scope, semantics.RootScope)) { return; }
                HlslNode? declaration = null;
                var pending = new Stack<HlslNode>(); pending.Push(semantics.Parse.Root);
                while (pending.Count > 0)
                {
                    tick(); var node = pending.Pop();
                    if ((node.Kind == HlslNodeKind.Parameter || node.Kind == HlslNodeKind.Declaration) && node.Span.Contains(symbol.Declaration.Start)) { declaration = node; break; }
                    foreach (var element in node.Elements) { tick(); if (element is HlslNode child && child.Span.Contains(symbol.Declaration.Start)) { pending.Push(child); } }
                }
                if (declaration == null) { return; }
                HlslToken? type = null;
                foreach (var element in declaration.Elements)
                {
                    tick();
                    if (element is HlslNode typeNode && typeNode.Kind == HlslNodeKind.Type)
                    {
                        foreach (var part in typeNode.Elements)
                        { tick(); if (part is not HlslToken token || token.IsMissing || token.Kind != HlslTokenKind.Identifier || type != null) { return; } type = token; }
                    }
                    // Arrays and multiple declarators are not simple declared receiver types.
                    if (element is HlslToken t && t.Text == "[" || element is HlslNode d && (d.Kind == HlslNodeKind.Declarator || d.Kind == HlslNodeKind.Annotation && d.Elements.Count > 0 && d.Elements[0] is HlslToken first && first.Text == "[")) { return; }
                }
                if (type == null) { return; }
                found.Add(type.Text);
                if (vectorSelection)
                {
                    string? description = VectorDescription(type.Text, Use.Text, tick);
                    if (description == null) { vectorSelection = false; }
                    else
                    {
                        HlslToken? name = null;
                        foreach (var part in declaration.Elements)
                        { tick(); if (part is HlslToken token && token.Span.Equals(symbol.Declaration)) { name = token; } }
                        if (name == null || declaration.Span.Length > 4096) { return; }
                        descriptions.Add(description);
                        origins.Add((name, declaration.Span, symbol.Kind == HlslSymbolKind.Parameter ? "Parameter" : "Local"));
                    }
                }
            }
            types.AddRange(found);
            if (vectorSelection && origins.Count == binding.Candidates.Count)
            {
                LocalReceiverOrigin = true; Swizzle = Use; SwizzleQuery = true;
                receiverOrigins.AddRange(origins); SwizzleDescriptions.AddRange(descriptions);
            }
            else
            {
                // A single unsupported alternative vetoes vector-origin navigation, not
                // an opportunity to select the first compatible declaration.
                foreach (string type in found)
                { tick(); if (VectorDescription(type, Use.Text, tick) != null) { InvalidSwizzleType = true; } }
            }
            Validated = true;
        }
        internal void Extract(HlslParseResult parse, Action tick, Action<string, TextSpan> gap, Action<HlslToken, TextSpan, string> emit)
        {
            if (LocalReceiverOrigin) { return; }
            bool uncertainGlobalOwner = false;
            foreach (var element in parse.Root.Elements)
            {
                tick(); if (element is not HlslNode node) { continue; }
                if (node.Kind == HlslNodeKind.Unknown || node.Kind == HlslNodeKind.Block) { uncertainGlobalOwner = true; }
                if (Global)
                {
                    if (!uncertainGlobalOwner && node.Kind == HlslNodeKind.Declaration)
                    {
                        bool relevant = Swizzle != null && DeclaresName(node, tick);
                        bool diagnostic = false;
                        if (relevant)
                        {
                            foreach (var d in parse.Diagnostics) { tick(); if (node.Span.Contains(d.Span.Start)) { diagnostic = true; } }
                        }
                        if (diagnostic) { InvalidSwizzleType = true; gap("UnsupportedPhysicalDeclaration", node.Span); continue; }
                        Declaration(node, "Global", tick, gap, emit, relevant);
                    }
                    continue;
                }
                if (node.Kind != HlslNodeKind.Struct) { continue; }
                HlslToken? name = null, opening = null, closing = null;
                foreach (var part in node.Elements)
                {
                    tick(); if (part is not HlslToken t) { continue; }
                    if (t.Kind == HlslTokenKind.Identifier && name == null) { name = t; }
                    if (t.Text == "{") { opening = t; }
                    if (t.Text == "}") { closing = t; }
                }
                if (name == null) { continue; }
                bool matches = false;
                foreach (string type in types) { tick(); if (Same(type, name.Text, tick)) { matches = true; } }
                if (!matches) { continue; }
                if (opening == null || closing == null || opening.IsMissing || closing.IsMissing ||
                    node.Elements.Count < 3 || node.Elements[0] is not HlslToken keyword || keyword.IsMissing || keyword.Text != "struct" ||
                    !ReferenceEquals(node.Elements[1], name) || name.IsMissing || !ReferenceEquals(node.Elements[2], opening) ||
                    !Branches(keyword, name, tick) || !Branches(name, opening, tick) || !Branches(opening, closing, tick))
                { gap("UncertainPhysicalStructOwner", node.Span); continue; }
                // Actual lexer envelope, not recovered parser closure, establishes field ownership.
                var delimiters = new Stack<string>(); bool valid = true;
                foreach (var t in parse.Lex.Tokens)
                {
                    tick(); if (t.Span.Start < opening.Span.Start || t.Span.Start > closing.Span.Start) { continue; }
                    if (t.IsMissing || t.Kind == HlslTokenKind.Bad) { valid = false; }
                    if (t.Text == "{" || t.Text == "(" || t.Text == "[") { delimiters.Push(t.Text); }
                    else if (t.Text == "}" || t.Text == ")" || t.Text == "]")
                    {
                        string expected = t.Text == "}" ? "{" : t.Text == ")" ? "(" : "[";
                        if (delimiters.Count == 0 || delimiters.Pop() != expected) { valid = false; }
                        if (delimiters.Count == 0 && t.Span.Start != closing.Span.Start) { valid = false; }
                    }
                }
                if (!valid || delimiters.Count != 0) { if (Swizzle != null) { InvalidSwizzleType = true; } gap("UncertainPhysicalStructOwner", node.Span); continue; }
                bool relevantUnknown = false;
                foreach (var part in node.Elements)
                {
                    tick(); if (part is not HlslNode unknown || unknown.Kind != HlslNodeKind.Unknown) { continue; }
                    foreach (var token in parse.Lex.Tokens)
                    { tick(); if (unknown.Span.Contains(token.Span.Start) && Same(token.Text, Use.Text, tick)) { relevantUnknown = true; } }
                }
                if (relevantUnknown) { if (Swizzle != null) { InvalidSwizzleType = true; } gap("UncertainPhysicalFieldOwner", node.Span); continue; }
                bool uncertainField = false;
                foreach (var part in node.Elements)
                {
                    tick();
                    if (part is HlslNode unknown && unknown.Kind == HlslNodeKind.Unknown) { uncertainField = true; }
                    if (part is HlslNode field && field.Kind == HlslNodeKind.Declaration)
                    {
                        bool relevant = false;
                        if (Swizzle != null)
                        {
                            foreach (var token in parse.Lex.Tokens) { tick(); if (field.Span.Contains(token.Span.Start) && Same(token.Text, Use.Text, tick)) { relevant = true; } }
                        }
                        if (relevant && uncertainField) { InvalidSwizzleType = true; }
                        if (uncertainField) { gap("UncertainPhysicalFieldOwner", field.Span); continue; }
                        bool diagnostic = false;
                        foreach (var d in parse.Diagnostics) { tick(); if (d.Span.Start >= field.Span.Start && d.Span.Start < field.Span.End) { diagnostic = true; } }
                        if (diagnostic) { if (relevant) { InvalidSwizzleType = true; } gap("UnsupportedPhysicalDeclaration", field.Span); continue; }
                        Declaration(field, "Field", tick, gap, emit, relevant);
                    }
                }
            }
        }
        internal void ExtractBuffers(HlslParseResult parse, Action tick, Action<string, TextSpan> gap, Action<HlslToken, TextSpan, string> emit)
        {
            if (!Global) { return; }
            var tokens = parse.Lex.Tokens;
            bool SameLine(HlslToken a, HlslToken b)
            {
                var text = parse.Lex.Source.Document.Text;
                for (int p = a.Span.End; p < b.Span.Start; p++) { tick(); if (text[p] == '\n') { return false; } }
                return true;
            }
            int consumedUntil = -1;
            foreach (var element in parse.Root.Elements)
            {
                tick(); if (element is not HlslNode node || node.Elements.Count == 0 || node.Span.Start <= consumedUntil) { continue; }
                // Macro envelopes begin as physical unknown nodes, never inside recovered blocks or functions.
                if (node.Kind != HlslNodeKind.Unknown || node.Elements[0] is not HlslToken start || start.Text != "CBUFFER_START") { continue; }
                int low = 0, high = tokens.Count - 1;
                while (low < high) { tick(); int mid = (low + high) / 2; if (tokens[mid].Span.Start < start.Span.Start) { low = mid + 1; } else { high = mid; } }
                int i = low;
                if (i > 0 && tokens[i - 1].Text != ";" && tokens[i - 1].Text != "}" && tokens[i - 1].Kind != HlslTokenKind.Directive) { continue; }
                if (i + 3 >= tokens.Count || tokens[i + 1].Text != "(" || tokens[i + 2].Kind != HlslTokenKind.Identifier || tokens[i + 3].Text != ")") { continue; }
                int end = i + 4, nesting = 1; bool valid = true, relevantSelection = false;
                while (end < tokens.Count)
                {
                    tick(); var t = tokens[end];
                    if (Swizzle != null && Same(t.Text, DeclarationName, tick)) { relevantSelection = true; }
                    if (t.Text == "CBUFFER_START") { nesting++; valid = false; }
                    if (t.Text == "CBUFFER_END") { nesting--; if (nesting == 0) { break; } }
                    if (t.Text == "(" || t.Text == ")" || t.Text == "[" || t.Text == "]" || t.Text == "{" || t.Text == "}" || t.Kind == HlslTokenKind.Directive || t.Kind == HlslTokenKind.Bad || !Branches(start, t, tick)) { valid = false; }
                    end++;
                }
                consumedUntil = end < tokens.Count ? tokens[end].Span.Start : int.MaxValue;
                if (end + 1 < tokens.Count && tokens[end + 1].Kind != HlslTokenKind.EndOfFile &&
                    (tokens[end + 1].Text == "(" || SameLine(tokens[end], tokens[end + 1]))) { valid = false; }
                if (!valid || end == tokens.Count || !Branches(start, tokens[end], tick))
                {
                    if (relevantSelection) { InvalidSwizzleType = true; }
                    gap("UncertainPhysicalBufferEnvelope", start.Span); continue;
                }
                var fields = new List<(HlslToken Name, TextSpan Span)>();
                gap("ObservedPhysicalBufferEnvelope", new TextSpan(start.Span.Start, tokens[end].Span.End - start.Span.Start));
                for (int p = i + 4; p < end;)
                {
                    tick(); var type = tokens[p];
                    if (p + 2 < end && (type.Kind == HlslTokenKind.Keyword || type.Kind == HlslTokenKind.Identifier) && tokens[p + 1].Kind == HlslTokenKind.Identifier && tokens[p + 2].Text == ";" &&
                        SameLine(type, tokens[p + 1]))
                    {
                        var name = tokens[p + 1]; var span = new TextSpan(type.Span.Start, tokens[p + 2].Span.End - type.Span.Start);
                        if (Same(name.Text, DeclarationName, tick) && span.Length <= 4096)
                        {
                            if (Swizzle != null)
                            {
                                string? description = VectorDescription(type.Text, Swizzle.Text, tick);
                                if (description == null) { InvalidSwizzleType = true; }
                                else { SwizzleDescriptions.Add(description); }
                            }
                            fields.Add((name, span));
                        }
                        p += 3;
                    }
                    else
                    {
                        if (Swizzle != null && p + 1 < end && Same(tokens[p + 1].Text, DeclarationName, tick)) { InvalidSwizzleType = true; }
                        gap("OpaquePhysicalBufferContent", type.Span);
                        // Only an isolated written identifier line is an opaque item. Never recover a suffix of an unknown header.
                        int next = p + 1;
                        if (type.Kind != HlslTokenKind.Identifier || next < end && SameLine(type, tokens[next])) { valid = false; break; }
                        p++;
                    }
                }
                if (!valid && relevantSelection) { InvalidSwizzleType = true; }
                if (valid) { foreach (var field in fields) { tick(); emit(field.Name, field.Span, "Global"); } }
            }
        }
        internal void EmitReceiverOrigins(Action tick, Action<HlslToken, TextSpan, string> emit)
        {
            foreach (var origin in receiverOrigins) { tick(); emit(origin.Name, origin.Header, origin.Kind); }
        }
        private static string? VectorDescription(string type, string selection, Action tick)
        {
            foreach (string scalar in new[] { "float", "half", "double", "int", "uint", "bool" })
            {
                tick();
                if (type.Length != scalar.Length + 1 || !type.StartsWith(scalar, StringComparison.Ordinal)) { continue; }
                int width = type[^1] - '0';
                if (width >= 1 && width <= 4 && SwizzleWidth(selection, width, tick) != 0)
                { return type + "." + selection + " -> " + scalar + (selection.Length == 1 ? "" : selection.Length.ToString()); }
            }
            return null;
        }
        private static int SwizzleWidth(string text, int width, Action tick)
        {
            if (text.Length < 1 || text.Length > 4) { tick(); return 0; }
            string? alphabet = null;
            foreach (char c in text)
            {
                tick(); string current = "xyzw".Contains(c) ? "xyzw" : "rgba".Contains(c) ? "rgba" : "stpq".Contains(c) ? "stpq" : "";
                if (current.Length == 0 || alphabet != null && alphabet != current || current.IndexOf(c) >= width) { return 0; }
                alphabet = current;
            }
            return text.Length;
        }
        private static bool Branches(HlslToken a, HlslToken b, Action tick)
        {
            tick(); if (a.BranchPath.Count != b.BranchPath.Count) { return false; }
            for (int i = 0; i < a.BranchPath.Count; i++) { tick(); if (a.BranchPath[i] != b.BranchPath[i]) { return false; } }
            return true;
        }
        // Only declaration-name roles count; initializer references are not alternatives.
        private bool DeclaresName(HlslNode node, Action tick)
        {
            bool typeSeen = false, firstNameSeen = false;
            foreach (var part in node.Elements)
            {
                tick();
                if (part is HlslNode type && type.Kind == HlslNodeKind.Type) { typeSeen = true; }
                else if (typeSeen && !firstNameSeen && part is HlslToken name && name.Kind == HlslTokenKind.Identifier)
                {
                    firstNameSeen = true;
                    if (Same(name.Text, DeclarationName, tick)) { return true; }
                }
                else if (part is HlslNode declarator && declarator.Kind == HlslNodeKind.Declarator)
                {
                    foreach (var element in declarator.Elements)
                    {
                        tick();
                        if (element is HlslToken declared && declared.Kind == HlslTokenKind.Identifier && Same(declared.Text, DeclarationName, tick)) { return true; }
                        break;
                    }
                }
            }
            return false;
        }
        private void Declaration(HlslNode node, string kind, Action tick, Action<string, TextSpan> gap, Action<HlslToken, TextSpan, string> emit, bool relevant = false)
        {
            HlslToken? name = null; bool typeSeen = false, valid = true; HlslToken? last = null, typeStart = null;
            foreach (var part in node.Elements)
            {
                tick();
                if (part is HlslNode type && type.Kind == HlslNodeKind.Type)
                {
                    typeSeen = type.Elements.Count > 0;
                    foreach (var token in type.Elements)
                    {
                        tick();
                        if (token is not HlslToken t || t.IsMissing || t.Kind != HlslTokenKind.Identifier && t.Kind != HlslTokenKind.Keyword) { valid = false; }
                        else { typeStart ??= t; if (!Branches(typeStart, t, tick)) { valid = false; } }
                    }
                }
                else if (part is HlslToken t)
                {
                    if (typeSeen && name == null && t.Kind == HlslTokenKind.Identifier) { name = t; }
                    if (t.IsMissing || t.Kind == HlslTokenKind.Directive || t.Text == "[" || t.Text == ",") { valid = false; }
                    last = t;
                }
                else if (part is HlslNode child)
                {
                    if (child.Kind != HlslNodeKind.Annotation) { valid = false; }
                    else
                    {
                        foreach (var annotation in child.Elements)
                        { tick(); if (annotation is not HlslToken a || a.IsMissing || a.Text == "[") { valid = false; } }
                    }
                }
            }
            if (name == null || !Same(name.Text, DeclarationName, tick))
            {
                if (Swizzle != null && relevant) { InvalidSwizzleType = true; }
                return;
            }
            if (!valid || !typeSeen || last == null || last.Text != ";" || !Branches(name, last, tick) || typeStart == null || !Branches(typeStart, name, tick) || node.Span.Length > 4096)
            { if (Swizzle != null) { InvalidSwizzleType = true; } gap("UnsupportedPhysicalDeclaration", node.Span); return; }
            if (Swizzle != null)
            {
                string? scalar = null; int width = 0;
                foreach (string builtin in new[] { "float", "half", "double", "int", "uint", "bool" })
                {
                    tick();
                    if (typeStart.Text.Length == builtin.Length + 1 && typeStart.Text.StartsWith(builtin, StringComparison.Ordinal))
                    { width = typeStart.Text[^1] - '0'; scalar = builtin; }
                }
                if (scalar == null || width < 1 || width > 4 || SwizzleWidth(Swizzle.Text, width, tick) == 0)
                { InvalidSwizzleType = true; gap("UnsupportedPhysicalSwizzle", node.Span); return; }
                SwizzleDescriptions.Add(typeStart.Text + "." + Swizzle.Text + " -> " + scalar + (Swizzle.Text.Length == 1 ? "" : Swizzle.Text.Length.ToString()));
            }
            emit(name, node.Span, kind);
        }
    }
}
