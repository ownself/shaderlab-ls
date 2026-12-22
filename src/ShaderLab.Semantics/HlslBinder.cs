using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using ShaderLab.Syntax;
using ShaderLab.Syntax.Hlsl;

namespace ShaderLab.Semantics
{
    /// <summary>One parsed entry only. No include loading, macro execution or overload selection.</summary>
    public sealed class HlslBinder
    {
        private readonly HlslParseResult parse;
        private readonly CancellationToken cancellation;
        private readonly Action? navigationWork;
        private void TickNavigation() { cancellation.ThrowIfCancellationRequested(); navigationWork?.Invoke(); }
        private readonly List<HlslSymbol> symbols = new List<HlslSymbol>();
        private readonly List<HlslBinding> bindings = new List<HlslBinding>();
        private readonly Dictionary<int, HlslToken> declarationTokens = new Dictionary<int, HlslToken>();
        private readonly Dictionary<HlslNode, HlslSymbol> signatureDeclarations = new Dictionary<HlslNode, HlslSymbol>();
        private readonly Dictionary<HlslNode, HlslScope> scopes = new Dictionary<HlslNode, HlslScope>();
        private readonly Dictionary<HlslNode, HlslType> expressionTypes = new Dictionary<HlslNode, HlslType>();
        private readonly Dictionary<int, int> branchGroups = new Dictionary<int, int>();
        private static readonly HlslType Unknown = new HlslType("?", HlslTypeKind.Unknown);
        private HlslBinder(HlslParseResult parse, CancellationToken cancellation, Action? navigationWork) { this.parse = parse; this.cancellation = cancellation; this.navigationWork = navigationWork; }
        public static HlslSemanticResult Bind(HlslParseResult parse, CancellationToken cancellationToken = default, Action? navigationWork = null)
        {
            ArgumentNullException.ThrowIfNull(parse);
            cancellationToken.ThrowIfCancellationRequested();
            HlslBinder binder = new HlslBinder(parse, cancellationToken, navigationWork);
            HlslScope root = new HlslScope(null, parse.Root.Span);
            Stack<int> groups = new Stack<int>();
            foreach (HlslDirective directive in parse.Lex.Directives)
            {
                binder.TickNavigation();
                if (directive.Name == "if" || directive.Name == "ifdef" || directive.Name == "ifndef")
                {
                    if (directive.BranchId.HasValue) { groups.Push(directive.BranchId.Value); }
                }
                if (directive.BranchId.HasValue && groups.Count > 0) { binder.branchGroups[directive.BranchId.Value] = groups.Peek(); }
                if (directive.Name == "endif" && groups.Count > 0) { groups.Pop(); }
            }
            binder.Collect(parse.Root, root);
            binder.ResolveDeclaredTypes();
            binder.CollectFunctionSignatures();
            binder.BindTypeReferences();
            binder.BindExpressions(parse.Root);
            return new HlslSemanticResult(parse, root, binder.symbols, binder.bindings, binder.expressionTypes);
        }
        // Explicit original-source navigation only; never inserted into semantic Bindings.
        public static HlslBinding? LookupNavigationArgument(HlslSemanticResult semantics, HlslToken actual,
            ShaderLab.Text.TextSpan invocation, CancellationToken cancellation, Action tick)
        {
            var binder = new HlslBinder(semantics.Parse, cancellation, tick);
            var tokens = semantics.Parse.Lex.Tokens;
            int start = -1;
            for (int i = 0; i < tokens.Count; i++)
            { binder.TickNavigation(); if (tokens[i].Span.Start == invocation.Start) { start = i; break; } }
            if (start < 0 || start + 2 >= tokens.Count || tokens[start].Kind != HlslTokenKind.Identifier || tokens[start + 1].Text != "(") { return null; }
            bool original = false; int position = start + 2;
            while (position < tokens.Count && tokens[position].Text != ")")
            {
                binder.TickNavigation(); var token = tokens[position++];
                if (token.IsMissing || token.Kind != HlslTokenKind.Identifier) { return null; }
                if (ReferenceEquals(token, actual)) { original = true; }
                if (position < tokens.Count && tokens[position].Text == ",")
                { position++; if (position >= tokens.Count || tokens[position].Text == ")") { return null; } }
                else { break; }
            }
            if (!original || position >= tokens.Count || tokens[position].Text != ")" || tokens[position].IsMissing) { return null; }
            int end = tokens[position++].Span.End;
            if (position < tokens.Count && tokens[position].Text == ";") { end = tokens[position].Span.End; }
            if (end != invocation.End) { return null; }
            var groups = new Stack<int>();
            foreach (var directive in semantics.Parse.Lex.Directives)
            {
                binder.TickNavigation();
                if ((directive.Name == "if" || directive.Name == "ifdef" || directive.Name == "ifndef") && directive.BranchId.HasValue) { groups.Push(directive.BranchId.Value); }
                if (directive.BranchId.HasValue && groups.Count > 0) { binder.branchGroups[directive.BranchId.Value] = groups.Peek(); }
                if (directive.Name == "endif" && groups.Count > 0) { groups.Pop(); }
            }
            var scope = semantics.RootScope;
            while (true)
            {
                HlslScope? nested = null;
                foreach (var child in scope.Children)
                {
                    binder.TickNavigation();
                    if (!child.Span.Contains(invocation.Start) || child.Span.End < invocation.End) { continue; }
                    if (nested != null || !child.IsClosed) { return null; }
                    nested = child;
                }
                if (nested == null) { break; }
                scope = nested;
            }
            if (ReferenceEquals(scope, semantics.RootScope)) { return null; }
            return new HlslBinding(actual, binder.Lookup(actual.Text, scope, actual), "Potential original macro argument lexical origin");
        }
        private HlslSymbol Add(HlslSymbolKind kind, HlslToken token, HlslType type, HlslScope scope, bool forward = false)
        {
            HlslSymbol symbol = new HlslSymbol(symbols.Count + 1, kind, token, type, scope, forward ? scope.Span.Start : token.Span.End);
            scope.Add(symbol); symbols.Add(symbol); declarationTokens[symbol.Id] = token; return symbol;
        }
        private void Collect(HlslNode node, HlslScope scope)
        {
            TickNavigation();
            // Parser recursion is bounded, but flat expression chains can be arbitrarily deep.
            if (IsExpression(node)) { AssignExpressionScopes(node, scope); return; }
            scopes[node] = scope;
            HlslScope childScope = scope;
            if (node.Kind == HlslNodeKind.Struct || node.Kind == HlslNodeKind.ConstantBuffer)
            {
                HlslToken? name = DirectTokens(node).Skip(1).FirstOrDefault(t => !t.IsMissing && Word(t));
                HlslScope members = new HlslScope(scope, node.Span);
                if (name != null)
                {
                    HlslSymbol symbol = Add(node.Kind == HlslNodeKind.Struct ? HlslSymbolKind.Structure : HlslSymbolKind.ConstantBuffer,
                        name, new HlslType(name.Text, HlslTypeKind.Structure), scope, true);
                    symbol.Members = members;
                }
                // cbuffer members participate in entry scope; its name is not a value object.
                childScope = node.Kind == HlslNodeKind.ConstantBuffer ? scope : members;
            }
            else if (node.Kind == HlslNodeKind.Function)
            {
                HlslNode? typeNode = Child(node, HlslNodeKind.Type);
                HlslToken? name = NameAfterType(node);
                if (name != null)
                {
                    HlslSymbol function = Add(HlslSymbolKind.Function, name, TypeOf(typeNode, node), scope, true);
                    signatureDeclarations[node] = function;
                    int end = node.Span.End;
                    foreach (SyntaxNode element in node.Elements)
                    {
                        if (element is HlslNode body && body.Kind == HlslNodeKind.Block) { end = body.Span.Start; break; }
                        if (element is HlslToken terminal && terminal.Text == ";") { end = terminal.Span.Start; break; }
                    }
                    string signature = parse.Lex.Source.Document.Text.Substring(node.Span.Start, end - node.Span.Start);
                    function.Signature = signature.Trim();
                }
                childScope = new HlslScope(scope, node.Span);
            }
            else if (node.Kind == HlslNodeKind.Block || node.Kind == HlslNodeKind.ForStatement) { childScope = new HlslScope(scope, node.Span); }
            else if (node.Kind == HlslNodeKind.Declaration || node.Kind == HlslNodeKind.Parameter)
            {
                HlslType type = TypeOf(Child(node, HlslNodeKind.Type), node);
                HlslToken? name = NameAfterType(node);
                HlslSymbolKind kind = node.Kind == HlslNodeKind.Parameter ? HlslSymbolKind.Parameter :
                    IsStructureScope(scope) ? HlslSymbolKind.Field : HlslSymbolKind.Variable;
                if (name != null)
                {
                    HlslSymbol symbol = Add(kind, name, type, scope, kind == HlslSymbolKind.Field);
                    if (kind == HlslSymbolKind.Parameter) { signatureDeclarations[node] = symbol; }
                }
                foreach (HlslNode declarator in node.Elements.OfType<HlslNode>().Where(n => n.Kind == HlslNodeKind.Declarator))
                {
                    HlslToken? other = DirectTokens(declarator).FirstOrDefault(t => Word(t) && !t.IsMissing);
                    if (other != null) { Add(kind, other, ArrayType(TypeOf(Child(node, HlslNodeKind.Type), null), declarator), scope, kind == HlslSymbolKind.Field); }
                }
            }
            if (!ReferenceEquals(childScope, scope))
            {
                HlslNode owner = node.Kind == HlslNodeKind.Function ? Child(node, HlslNodeKind.Block) ?? node : node;
                HlslToken? closing = DirectTokens(owner).LastOrDefault(t => t.Text == "}");
                bool prototype = node.Kind == HlslNodeKind.Function && Child(node, HlslNodeKind.Block) == null && DirectTokens(node).Any(t => t.Text == ";" && !t.IsMissing);
                childScope.IsClosed = prototype || (node.Kind == HlslNodeKind.ForStatement ? StatementIsComplete(node) : closing != null && !closing.IsMissing);
            }
            foreach (HlslNode child in node.Elements.OfType<HlslNode>()) { Collect(child, childScope); }
        }
        private void CollectFunctionSignatures()
        {
            int[] diagnosticStarts = BuildSignatureDiagnosticIndex();
            foreach (KeyValuePair<HlslNode, HlslSymbol> entry in signatureDeclarations)
            {
                cancellation.ThrowIfCancellationRequested();
                if (entry.Value.Kind != HlslSymbolKind.Function) { continue; }
                HlslNode node = entry.Key;
                bool complete = SupportedSignatureType(SignatureChild(node, HlslNodeKind.Type));
                List<HlslFunctionParameter> parameters = new List<HlslFunctionParameter>();
                SyntaxNode? previous = null;
                foreach (SyntaxNode element in node.Elements)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (element is HlslNode body && body.Kind == HlslNodeKind.Block) { break; }
                    if (element is HlslNode parameter && parameter.Kind == HlslNodeKind.Parameter)
                    {
                        signatureDeclarations.TryGetValue(parameter, out HlslSymbol? symbol);
                        HlslNode? type = SignatureChild(parameter, HlslNodeKind.Type);
                        parameters.Add(new HlslFunctionParameter(parameters.Count, symbol, symbol?.Type ?? TypeOf(type, parameter), SignatureModifiers(type)));
                        if ((!SupportedSignatureType(type) && !SupportedResourceInput(type, parameters[parameters.Count - 1].Type)) || !SupportedParameter(parameter)) { complete = false; }
                    }
                    else if (element is HlslNode annotation && annotation.Kind != HlslNodeKind.Type)
                    {
                        if (!SupportedSemantic(annotation)) { complete = false; }
                    }
                    if (element is HlslToken token && token.Text == ")" && previous is HlslToken comma && comma.Text == ",") { complete = false; }
                    if (HasMissingSignatureToken(element)) { complete = false; }
                    previous = element;
                }
                // Header diagnostics are local: errors in the body do not invalidate its signature metadata.
                int headerEnd = SignatureChild(node, HlslNodeKind.Block)?.Span.Start ?? node.Span.End;
                if (HasSignatureDiagnostic(diagnosticStarts, node.Span.Start, headerEnd)) { complete = false; }
                entry.Value.FunctionSignature = new HlslFunctionSignature(entry.Value.Type,
                    SignatureModifiers(SignatureChild(node, HlslNodeKind.Type)), parameters, complete);
            }
        }
        private HlslNode? SignatureChild(HlslNode node, HlslNodeKind kind)
        {
            foreach (SyntaxNode element in node.Elements)
            {
                cancellation.ThrowIfCancellationRequested();
                if (element is HlslNode child && child.Kind == kind) { return child; }
            }
            return null;
        }
        private int[] BuildSignatureDiagnosticIndex()
        {
            int[] starts = new int[parse.Diagnostics.Count];
            for (int i = 0; i < starts.Length; i++)
            {
                cancellation.ThrowIfCancellationRequested();
                starts[i] = parse.Diagnostics[i].Span.Start;
            }
            // In-place heapsort: diagnostics combine lexer and parser output, not global source order.
            // Explicit loops preserve cancellation rather than wrapping it in a sort comparer exception.
            for (int i = starts.Length / 2 - 1; i >= 0; i--) { SiftDiagnosticStart(starts, i, starts.Length); }
            for (int end = starts.Length - 1; end > 0; end--)
            {
                cancellation.ThrowIfCancellationRequested();
                int value = starts[0]; starts[0] = starts[end]; starts[end] = value;
                SiftDiagnosticStart(starts, 0, end);
            }
            return starts;
        }
        private void SiftDiagnosticStart(int[] starts, int root, int count)
        {
            while (root < count / 2)
            {
                cancellation.ThrowIfCancellationRequested();
                int child = root * 2 + 1;
                if (child + 1 < count && starts[child] < starts[child + 1]) { child++; }
                if (starts[root] >= starts[child]) { break; }
                int value = starts[root]; starts[root] = starts[child]; starts[child] = value;
                root = child;
            }
        }
        private bool HasSignatureDiagnostic(int[] starts, int start, int end)
        {
            int low = 0;
            int high = starts.Length;
            while (low < high)
            {
                cancellation.ThrowIfCancellationRequested();
                int middle = low + (high - low) / 2;
                if (starts[middle] < start) { low = middle + 1; }
                else { high = middle; }
            }
            return low < starts.Length && starts[low] < end;
        }
        private List<string> SignatureModifiers(HlslNode? type)
        {
            List<string> modifiers = new List<string>();
            if (type == null) { return modifiers; }
            foreach (SyntaxNode element in type.Elements)
            {
                cancellation.ThrowIfCancellationRequested();
                if (element is HlslToken token && IsModifier(token.Text)) { modifiers.Add(token.Text); }
            }
            return modifiers;
        }
        private bool SupportedSignatureType(HlslNode? type)
        {
            if (type == null) { return false; }
            HashSet<string> modifiers = new HashSet<string>(StringComparer.Ordinal);
            bool hasName = false;
            int directions = 0;
            int layouts = 0;
            foreach (SyntaxNode element in type.Elements)
            {
                cancellation.ThrowIfCancellationRequested();
                if (element is not HlslToken token || token.IsMissing || !Word(token) || hasName) { return false; }
                if (!IsModifier(token.Text)) { hasName = true; continue; }
                if (!modifiers.Add(token.Text)) { return false; }
                if (token.Text == "in" || token.Text == "out" || token.Text == "inout") { directions++; }
                if (token.Text == "row_major" || token.Text == "column_major") { layouts++; }
            }
            return hasName && directions <= 1 && layouts <= 1;
        }
        // Parameter-only migration: generic returns and all other generic parameters remain unsupported.
        private bool SupportedResourceInput(HlslNode? syntax, HlslType type)
        {
            var metadata = type.ResourceSyntax;
            if (syntax == null || type.Kind != HlslTypeKind.Resource || type.ElementType != null
                || type.Name != "Texture2D" || metadata == null || !ReferenceEquals(metadata.Syntax, syntax)
                || metadata.ArgumentKind != HlslResourceArgumentKind.CertifiedNumeric
                || metadata.NumericArgument?.NumericBase != HlslNumericBase.Float || metadata.NumericArgument.Components != 4
                || metadata.GenericTokens.Count != 3) { return false; }
            int index = 0, inputs = 0;
            foreach (SyntaxNode element in syntax.Elements)
            {
                cancellation.ThrowIfCancellationRequested();
                if (element is not HlslToken token || token.IsMissing || token.Kind == HlslTokenKind.Bad) { return false; }
                if (index == 0 && token.Text == "in" && inputs++ == 0) { continue; }
                if (index == 0)
                { if (!ReferenceEquals(token, metadata.NameToken) || token.Text != "Texture2D") { return false; } }
                else
                {
                    if (index > 3 || !ReferenceEquals(token, metadata.GenericTokens[index - 1])
                        || token.Text != (index == 1 ? "<" : index == 2 ? "float4" : ">")) { return false; }
                    if (index == 2 && !ReferenceEquals(token, metadata.NumericArgument.Token)) { return false; }
                }
                index++;
            }
            return index == 4;
        }
        private bool SupportedParameter(HlslNode parameter)
        {
            HlslNode? typeSyntax = SignatureChild(parameter, HlslNodeKind.Type);
            HlslType type = TypeOf(typeSyntax, parameter);
            bool array = type.Kind == HlslTypeKind.Array;
            if (array)
            {
                if (type.ElementType?.Kind != HlslTypeKind.Scalar || type.ArrayDimension?.Ordinal != 0
                    || type.ArrayDimension.ExtentKind != HlslArrayExtentKind.KnownConstant
                    || type.ArrayDimension.ConstantExtent is not > 0) { return false; }
                int names = 0, inputs = 0;
                if (typeSyntax == null) { return false; }
                foreach (SyntaxNode element in typeSyntax.Elements)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (element is not HlslToken token || token.IsMissing) { return false; }
                    if (token.Text == "in" && names == 0) { inputs++; }
                    else if (token.Text == "float" || token.Text == "int") { names++; }
                    else { return false; }
                }
                if (names != 1 || inputs > 1) { return false; }
            }
            foreach (SyntaxNode element in parameter.Elements)
            {
                cancellation.ThrowIfCancellationRequested();
                if (element is HlslToken token && (!Word(token) || token.IsMissing)) { return false; }
                if (element is HlslNode child && child.Kind != HlslNodeKind.Type && !SupportedSemantic(child)
                    && !(array && ReferenceEquals(child, type.ArrayDimension!.Syntax))) { return false; }
            }
            return true;
        }
        private static bool SupportedSemantic(HlslNode node)
        {
            // Semantics do not participate in this seam's parameter/return type metadata.
            return node.Kind == HlslNodeKind.Annotation && node.Elements.Count == 2 &&
                node.Elements[0] is HlslToken colon && colon.Text == ":" && !colon.IsMissing &&
                node.Elements[1] is HlslToken name && Word(name) && !name.IsMissing;
        }
        private bool HasMissingSignatureToken(SyntaxNode element)
        {
            Stack<SyntaxNode> pending = new Stack<SyntaxNode>(); pending.Push(element);
            while (pending.Count > 0)
            {
                cancellation.ThrowIfCancellationRequested();
                TickNavigation();
                SyntaxNode current = pending.Pop();
                if (current is HlslToken token && token.IsMissing) { return true; }
                if (current is HlslNode node)
                {
                    foreach (SyntaxNode child in node.Elements)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        pending.Push(child);
                    }
                }
            }
            return false;
        }
        private static bool StatementIsComplete(HlslNode node)
        {
            if (node.Elements.Count == 0) { return false; }
            SyntaxNode last = node.Elements[node.Elements.Count - 1];
            if (last is HlslToken token) { return !token.IsMissing && (token.Text == "}" || token.Text == ";"); }
            return last is HlslNode child && StatementIsComplete(child);
        }
        private void ResolveDeclaredTypes()
        {
            foreach (HlslSymbol symbol in symbols)
            {
                TickNavigation();
                HlslType type = symbol.Type;
                while (type.Kind == HlslTypeKind.Array && type.ElementType != null) { type = type.ElementType; }
                if (type.Kind != HlslTypeKind.Unknown) { continue; }
                HlslToken use = declarationTokens[symbol.Id];
                List<HlslSymbol> candidates = Lookup(type.Name, symbol.Scope, use).Where(s => s.Kind == HlslSymbolKind.Structure).ToList();
                type.StructureCandidates = candidates.AsReadOnly();
                if (candidates.Count > 0)
                {
                    HlslType resolved = new HlslType(type.Name, HlslTypeKind.Structure) { StructureCandidates = candidates.AsReadOnly() };
                    symbol.Type = ReplaceElement(symbol.Type, type, resolved);
                }
            }
        }
        private void BindTypeReferences()
        {
            foreach (KeyValuePair<HlslNode, HlslScope> entry in scopes)
            {
                TickNavigation();
                if (entry.Key.Kind != HlslNodeKind.Type) { continue; }
                foreach (HlslToken token in DirectTokens(entry.Key))
                {
                    if (token.IsMissing || !Word(token) || IsModifier(token.Text)) { continue; }
                    HlslType builtin = ParseType(token.Text);
                    if (builtin.Kind != HlslTypeKind.Unknown) { continue; }
                    List<HlslSymbol> candidates = Lookup(token.Text, entry.Value, token)
                        .Where(s => s.Kind == HlslSymbolKind.Structure).ToList();
                    bindings.Add(new HlslBinding(token, candidates, candidates.Count == 0 ? "Unresolved type" :
                        candidates.Count > 1 ? "Conditional type candidates" : "Structure type"));
                }
            }
        }
        private static HlslType ReplaceElement(HlslType outer, HlslType old, HlslType replacement)
        {
            if (ReferenceEquals(outer, old)) { return replacement; }
            return new HlslType(outer.Name, outer.Kind, outer.ElementType == null ? null : ReplaceElement(outer.ElementType, old, replacement), outer.ArrayDimension, outer.ResourceSyntax);
        }
        private bool IsStructureScope(HlslScope scope) { return symbols.Any(s => { TickNavigation(); return s.Kind == HlslSymbolKind.Structure && ReferenceEquals(s.Members, scope); }); }
        private void AssignExpressionScopes(HlslNode root, HlslScope scope)
        {
            Stack<HlslNode> pending = new Stack<HlslNode>(); pending.Push(root);
            while (pending.Count > 0)
            {
                cancellation.ThrowIfCancellationRequested();
                TickNavigation();
                HlslNode node = pending.Pop(); scopes[node] = scope;
                foreach (HlslNode child in node.Elements.OfType<HlslNode>()) { pending.Push(child); }
            }
        }
        private static IEnumerable<HlslToken> DirectTokens(HlslNode node) { return node.Elements.OfType<HlslToken>(); }
        private static HlslNode? Child(HlslNode node, HlslNodeKind kind) { return node.Elements.OfType<HlslNode>().FirstOrDefault(n => n.Kind == kind); }
        private static bool Word(HlslToken token) { return token.Kind == HlslTokenKind.Identifier || token.Kind == HlslTokenKind.Keyword; }
        private static HlslToken? NameAfterType(HlslNode node)
        {
            bool after = false;
            foreach (SyntaxNode element in node.Elements)
            {
                if (element is HlslNode type && type.Kind == HlslNodeKind.Type) { after = true; continue; }
                if (after && element is HlslToken token) { return !token.IsMissing && Word(token) ? token : null; }
            }
            return null;
        }
        private HlslType TypeOf(HlslNode? type, HlslNode? declaration)
        {
            if (type == null) { return Unknown; }
            HlslToken? name = DirectTokens(type).FirstOrDefault(t => Word(t) && !IsModifier(t.Text));
            if (name == null) { return Unknown; }
            HlslType result = ParseType(name.Text);
            if (name.Text == "Texture2D" || name.Text == "Texture2DArray" || name.Text == "TextureCube" || name.Text == "SamplerState")
            {
                result = new HlslType(result.Name, result.Kind, resourceSyntax: ResourceTypeSyntax(type, name));
            }
            return declaration == null ? result : ArrayType(result, declaration);
        }
        private HlslResourceTypeSyntax ResourceTypeSyntax(HlslNode syntax, HlslToken name)
        {
            List<HlslToken> tokens = new List<HlslToken>();
            Stack<string> delimiters = new Stack<string>();
            bool afterName = false;
            bool recovered = false;
            foreach (SyntaxNode element in syntax.Elements)
            {
                cancellation.ThrowIfCancellationRequested();
                if (element is not HlslToken token) { recovered = true; continue; }
                if (token.IsMissing || token.Kind == HlslTokenKind.Bad) { recovered = true; }
                if (ReferenceEquals(token, name)) { afterName = true; continue; }
                if (!afterName) { continue; }
                tokens.Add(token);
                switch (token.Text)
                {
                    case "<": case "(": case "[": case "{": delimiters.Push(token.Text); break;
                    case ">": case ")": case "]": case "}": case ">>":
                        string expected = token.Text == ")" ? "(" : token.Text == "]" ? "[" : token.Text == "}" ? "{" : "<";
                        int count = token.Text == ">>" ? 2 : 1;
                        for (int i = 0; i < count; i++)
                        {
                            cancellation.ThrowIfCancellationRequested();
                            if (delimiters.Count == 0 || delimiters.Pop() != expected) { recovered = true; }
                        }
                        break;
                }
            }
            if (delimiters.Count != 0 || (tokens.Count != 0 &&
                (tokens[0].Text != "<" || (tokens[tokens.Count - 1].Text != ">" && tokens[tokens.Count - 1].Text != ">>"))))
            { recovered = true; }
            HlslResourceArgumentKind kind = recovered ? HlslResourceArgumentKind.Recovered :
                tokens.Count == 0 ? HlslResourceArgumentKind.Omitted : HlslResourceArgumentKind.Unsupported;
            HlslResourceNumericArgument? numeric = null;
            if (!recovered && name.Text != "SamplerState" && tokens.Count == 3 &&
                tokens[0].Text == "<" && tokens[2].Text == ">" && Word(tokens[1]))
            {
                string spelling = tokens[1].Text;
                HlslNumericBase numericBase = spelling.StartsWith("float", StringComparison.Ordinal) ? HlslNumericBase.Float : HlslNumericBase.Int;
                string prefix = numericBase == HlslNumericBase.Float ? "float" : "int";
                if (spelling == prefix || (spelling.Length == prefix.Length + 1 && spelling.StartsWith(prefix, StringComparison.Ordinal) &&
                    spelling[prefix.Length] >= '1' && spelling[prefix.Length] <= '4'))
                {
                    numeric = new HlslResourceNumericArgument(tokens[1], numericBase, spelling == prefix ? 1 : spelling[prefix.Length] - '0');
                    kind = HlslResourceArgumentKind.CertifiedNumeric;
                }
            }
            return new HlslResourceTypeSyntax(syntax, name, tokens, kind, numeric);
        }
        private static bool IsModifier(string name)
        {
            return new[] { "static", "const", "uniform", "extern", "inline", "in", "out", "inout", "row_major", "column_major", "groupshared", "precise", "volatile", "nointerpolation", "centroid", "linear", "noperspective", "sample" }.Contains(name, StringComparer.Ordinal);
        }
        private HlslType ArrayType(HlslType type, HlslNode declaration)
        {
            int ordinal = 0;
            foreach (SyntaxNode element in declaration.Elements)
            {
                cancellation.ThrowIfCancellationRequested();
                if (element is HlslNode annotation && annotation.Kind == HlslNodeKind.Annotation &&
                    annotation.Elements.Count > 0 && annotation.Elements[0] is HlslToken open && open.Text == "[")
                {
                    HlslArrayDimension dimension = ArrayDimension(annotation, ordinal++);
                    // Preserve the existing left-to-right wrapping, not source-order traversal.
                    ChargeNavigationText(type.Name);
                    type = new HlslType(type.Name + "[]", HlslTypeKind.Array, type, dimension);
                }
            }
            return type;
        }
        private HlslArrayDimension ArrayDimension(HlslNode annotation, int ordinal)
        {
            List<HlslToken> tokens = new List<HlslToken>();
            Stack<string> delimiters = new Stack<string>();
            bool recovered = false;
            bool expression = true;
            // Group retains raw tokens, not expression nodes. Check the entire group before classifying a prefix.
            foreach (SyntaxNode element in annotation.Elements)
            {
                cancellation.ThrowIfCancellationRequested();
                if (element is not HlslToken token) { recovered = true; continue; }
                tokens.Add(token);
                if (token.IsMissing || token.Kind == HlslTokenKind.Bad) { recovered = true; }
                string text = token.Text;
                if (text == "[" || text == "(" || text == "{") { delimiters.Push(text); }
                else if (text == "]" || text == ")" || text == "}")
                {
                    string expected = text == "]" ? "[" : text == ")" ? "(" : "{";
                    if (delimiters.Count == 0 || delimiters.Pop() != expected) { recovered = true; }
                }
                if (!Word(token) && token.Kind != HlslTokenKind.Number &&
                    !ArrayExpressionToken(text)) { expression = false; }
            }
            if (delimiters.Count != 0 || tokens.Count < 2 || tokens[0].Text != "[" || tokens[tokens.Count - 1].Text != "]")
            { recovered = true; }
            if (recovered) { return new HlslArrayDimension(ordinal, annotation, HlslArrayExtentKind.Recovered); }
            if (tokens.Count == 2) { return new HlslArrayDimension(ordinal, annotation, HlslArrayExtentKind.Unsized); }
            if (tokens.Count == 3 && tokens[1].Kind == HlslTokenKind.Number)
            {
                int value = 0;
                bool supported = tokens[1].Text.Length > 0;
                foreach (char character in tokens[1].Text)
                {
                    TickNavigation();
                    if (character < '0' || character > '9') { supported = false; continue; }
                    int digit = character - '0';
                    if (value > (int.MaxValue - digit) / 10) { supported = false; }
                    else { value = value * 10 + digit; }
                }
                return supported && value > 0
                    ? new HlslArrayDimension(ordinal, annotation, HlslArrayExtentKind.KnownConstant, value)
                    : new HlslArrayDimension(ordinal, annotation, HlslArrayExtentKind.Unsupported);
            }
            return new HlslArrayDimension(ordinal, annotation,
                expression ? HlslArrayExtentKind.NonConstant : HlslArrayExtentKind.Unsupported);
        }
        private static bool ArrayExpressionToken(string text)
        {
            switch (text)
            {
                case "[": case "]": case "(": case ")": case ".": case ",": case "?": case ":":
                case "+": case "-": case "*": case "/": case "%": case "!": case "~":
                case "&": case "|": case "^": case "&&": case "||": case "<<": case ">>":
                case "<": case ">": case "<=": case ">=": case "==": case "!=":
                case "=": case "+=": case "-=": case "*=": case "/=": case "%=":
                case "&=": case "|=": case "^=": case "<<=": case ">>=": case "++": case "--":
                    return true;
                default: return false;
            }
        }
        // Charge variable-length text before library comparisons/copies. Ordinary binding keeps its existing path.
        private void ChargeNavigationText(string text)
        {
            if (navigationWork == null) { return; }
            foreach (char ignored in text) { TickNavigation(); }
        }
        private bool NavigationNameEquals(string left, string right)
        {
            if (navigationWork == null) { return left == right; }
            if (left.Length != right.Length) { TickNavigation(); return false; }
            for (int i = 0; i < left.Length; i++)
            { TickNavigation(); if (left[i] != right[i]) { return false; } }
            return true;
        }
        private HlslType ParseType(string name)
        {
            ChargeNavigationText(name);
            if (name == "void") { return new HlslType(name, HlslTypeKind.Void); }
            foreach (string scalar in new[] { "float", "half", "double", "int", "uint", "bool" })
            {
                if (name == scalar) { return new HlslType(name, HlslTypeKind.Scalar); }
                if (!name.StartsWith(scalar, StringComparison.Ordinal)) { continue; }
                ChargeNavigationText(name);
                string suffix = name.Substring(scalar.Length);
                if (suffix.Length == 1 && suffix[0] >= '1' && suffix[0] <= '4') { return new HlslType(name, HlslTypeKind.Vector, ParseType(scalar)); }
                if (suffix.Length == 3 && suffix[1] == 'x' && suffix[0] >= '1' && suffix[0] <= '4' && suffix[2] >= '1' && suffix[2] <= '4') { return new HlslType(name, HlslTypeKind.Matrix, ParseType(scalar)); }
            }
            if (new[] { "Texture1D", "Texture1DArray", "Texture2D", "Texture2DArray", "Texture2DMS", "Texture2DMSArray", "Texture3D", "TextureCube", "TextureCubeArray", "RWTexture1D", "RWTexture1DArray", "RWTexture2D", "RWTexture2DArray", "RWTexture3D", "Buffer", "RWBuffer", "StructuredBuffer", "RWStructuredBuffer", "AppendStructuredBuffer", "ConsumeStructuredBuffer", "ByteAddressBuffer", "RWByteAddressBuffer", "SamplerState", "SamplerComparisonState" }.Contains(name, StringComparer.Ordinal))
            { return new HlslType(name, HlslTypeKind.Resource); }
            // Named types are resolved through scope before allowing field lookup.
            return new HlslType(name, HlslTypeKind.Unknown);
        }
        private List<HlslSymbol> Lookup(string name, HlslScope scope, HlslToken use)
        {
            for (HlslScope? current = scope; current != null; current = current.Parent)
            {
                TickNavigation();
                List<HlslSymbol> matches = current.Symbols.Where(s => { TickNavigation(); return NavigationNameEquals(s.Name, name) && s.VisibleFrom <= use.Span.Start && Compatible(s.BranchPath, use.BranchPath); }).ToList();
                if (matches.Count > 0)
                {
                    // An uncertain branch-local declaration must not erase the outer candidate.
                    if (!matches.Any(s => IsPrefix(s.BranchPath, use.BranchPath)))
                    {
                        HlslScope? outer = current.Parent;
                        if (outer != null) { matches.AddRange(Lookup(name, outer, use)); }
                    }
                    return matches;
                }
            }
            return new List<HlslSymbol>();
        }
        private bool Compatible(IReadOnlyList<int> declaration, IReadOnlyList<int> use)
        {
            foreach (int left in declaration)
            {
                foreach (int right in use)
                {
                    TickNavigation();
                    if (left != right && branchGroups[left] == branchGroups[right]) { return false; }
                }
            }
            return true;
        }
        private bool IsPrefix(IReadOnlyList<int> declaration, IReadOnlyList<int> use)
        {
            if (navigationWork == null) { return declaration.All(use.Contains); }
            foreach (int left in declaration)
            {
                TickNavigation(); bool found = false;
                foreach (int right in use) { TickNavigation(); if (left == right) { found = true; break; } }
                if (!found) { return false; }
            }
            return true;
        }
        private void BindExpressions(HlslNode root)
        {
            Stack<(HlslNode Node, bool Visited)> pending = new Stack<(HlslNode, bool)>(); pending.Push((root, false));
            while (pending.Count > 0)
            {
                cancellation.ThrowIfCancellationRequested();
                TickNavigation();
                (HlslNode node, bool visited) = pending.Pop();
                if (!visited)
                {
                    pending.Push((node, true));
                    foreach (HlslNode child in node.Elements.OfType<HlslNode>().Reverse()) { TickNavigation(); pending.Push((child, false)); }
                    continue;
                }
                List<HlslNode> children = node.Elements.OfType<HlslNode>().ToList();
                HlslType type = Unknown;
                if (node.Kind == HlslNodeKind.NameExpression)
                {
                    HlslToken? token = DirectTokens(node).FirstOrDefault(t => !t.IsMissing);
                    if (token != null)
                    {
                        List<HlslSymbol> matches = Lookup(token.Text, scopes[node], token);
                        bindings.Add(new HlslBinding(token, matches, matches.Count == 0 ? "Unresolved name" : matches.Count > 1 ? "Multiple declarations or conditional candidates" : "Lexical scope"));
                        if (matches.Count == 1) { type = matches[0].Type; }
                        else if (matches.Count == 0) { type = ParseType(token.Text); }
                    }
                }
                else if (node.Kind == HlslNodeKind.MemberExpression && children.Count > 0)
                {
                    HlslToken? member = DirectTokens(node).LastOrDefault(t => Word(t) && !t.IsMissing);
                    if (member != null)
                    {
                        HlslType owner = expressionTypes[children[0]];
                        IReadOnlyList<HlslSymbol> structures = owner.StructureCandidates;
                        List<HlslSymbol> fields = structures.SelectMany(s => s.Members!.Symbols).Where(s => s.Kind == HlslSymbolKind.Field && NavigationNameEquals(s.Name, member.Text) && Compatible(s.BranchPath, member.BranchPath)).ToList();
                        if (owner.Kind == HlslTypeKind.Array || owner.Kind == HlslTypeKind.Resource) { fields.Clear(); }
                        bindings.Add(new HlslBinding(member, fields, fields.Count == 0 ? "Unknown owner or member" : fields.Count > 1 ? "Conditional member candidates" : "Structure member"));
                        if (fields.Count == 1) { type = fields[0].Type; }
                    }
                }
                else if (node.Kind == HlslNodeKind.IndexExpression && children.Count > 0) { type = expressionTypes[children[0]].ElementType ?? Unknown; }
                else if (node.Kind == HlslNodeKind.CastExpression) { type = TypeOf(Child(node, HlslNodeKind.Type), null); }
                else if (node.Kind == HlslNodeKind.LiteralExpression)
                {
                    HlslToken token = DirectTokens(node).First();
                    if (token.Kind == HlslTokenKind.Number)
                    { ChargeNavigationText(token.Text); ChargeNavigationText(token.Text); ChargeNavigationText(token.Text); }
                    type = token.Kind == HlslTokenKind.Number ? ParseType(token.Text.Contains('.') || token.Text.Contains('e') || token.Text.Contains('E') ? "float" : "int") : Unknown;
                }
                else if ((node.Kind == HlslNodeKind.CallExpression || node.Kind == HlslNodeKind.ParenthesizedExpression || node.Kind == HlslNodeKind.UnaryExpression || node.Kind == HlslNodeKind.AssignmentExpression) && children.Count > 0)
                { type = expressionTypes[children[0]]; }
                expressionTypes[node] = type;
            }
        }
        private static bool IsExpression(HlslNode node)
        { return node.Kind >= HlslNodeKind.NameExpression && node.Kind <= HlslNodeKind.InitializerExpression; }
    }
}
