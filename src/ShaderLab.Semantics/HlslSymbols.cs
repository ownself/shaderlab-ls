using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Text;

namespace ShaderLab.Semantics
{
    public enum HlslSymbolKind { Variable, Parameter, Field, Function, Structure, ConstantBuffer }
    public enum HlslTypeKind { Unknown, Void, Scalar, Vector, Matrix, Structure, Resource, Array }
    public enum HlslNumericBase { Int, Float, Half }
    public static class HlslNumericTypes
    {
        // Finite expression evidence only; the general type constructor stays internal.
        public static HlslType Create(HlslNumericBase numericBase, int components)
        {
            if (numericBase != HlslNumericBase.Int && numericBase != HlslNumericBase.Float && numericBase != HlslNumericBase.Half)
            { throw new ArgumentOutOfRangeException(nameof(numericBase)); }
            if (components < 1 || components > 4) { throw new ArgumentOutOfRangeException(nameof(components)); }
            string name = numericBase == HlslNumericBase.Int ? "int" : numericBase == HlslNumericBase.Half ? "half" : "float";
            var scalar = new HlslType(name, HlslTypeKind.Scalar);
            return components == 1 ? scalar : new HlslType(name + components, HlslTypeKind.Vector, scalar);
        }
    }
    public enum HlslArrayExtentKind { KnownConstant, Unsized, NonConstant, Unsupported, Recovered }
    public sealed class HlslArrayDimension
    {
        internal HlslArrayDimension(int ordinal, HlslNode syntax, HlslArrayExtentKind extentKind, int? constantExtent = null)
        {
            if (ordinal < 0) { throw new ArgumentOutOfRangeException(nameof(ordinal)); }
            ArgumentNullException.ThrowIfNull(syntax);
            if ((int)extentKind < (int)HlslArrayExtentKind.KnownConstant || (int)extentKind > (int)HlslArrayExtentKind.Recovered)
            { throw new ArgumentOutOfRangeException(nameof(extentKind)); }
            if (extentKind == HlslArrayExtentKind.KnownConstant ? !constantExtent.HasValue || constantExtent.Value <= 0 : constantExtent.HasValue)
            { throw new ArgumentOutOfRangeException(nameof(constantExtent)); }
            Ordinal = ordinal; Syntax = syntax; ExtentKind = extentKind; ConstantExtent = constantExtent;
        }
        // Source suffix order, not outer-to-inner wrapper order.
        public int Ordinal { get; }
        // Actual owned parse annotation; spans are absolute UTF-16 in that parse's document.
        public HlslNode Syntax { get; }
        public HlslArrayExtentKind ExtentKind { get; }
        public int? ConstantExtent { get; }
    }
    public sealed class HlslType
    {
        internal HlslType(string name, HlslTypeKind kind, HlslType? element = null, HlslArrayDimension? arrayDimension = null, HlslResourceTypeSyntax? resourceSyntax = null)
        {
            if (kind == HlslTypeKind.Array && (element == null || arrayDimension == null))
            { throw new ArgumentException("Array types require an element and dimension."); }
            if (kind != HlslTypeKind.Array && arrayDimension != null)
            { throw new ArgumentException("Only array types have dimensions.", nameof(arrayDimension)); }
            if (kind != HlslTypeKind.Resource && resourceSyntax != null)
            { throw new ArgumentException("Only resource types have resource syntax.", nameof(resourceSyntax)); }
            Name = name; Kind = kind; ElementType = element; ArrayDimension = arrayDimension; ResourceSyntax = resourceSyntax;
        }
        public string Name { get; }
        public HlslTypeKind Kind { get; }
        public HlslType? ElementType { get; }
        public HlslArrayDimension? ArrayDimension { get; }
        // Null means no source evidence supplied, not an omitted generic clause.
        public HlslResourceTypeSyntax? ResourceSyntax { get; }
        public IReadOnlyList<HlslSymbol> StructureCandidates { get; internal set; } = Array.Empty<HlslSymbol>();
    }
    public sealed class HlslFunctionParameter
    {
        internal HlslFunctionParameter(int ordinal, HlslSymbol? symbol, HlslType type, List<string> modifiers)
        { Ordinal = ordinal; Symbol = symbol; Type = type; Modifiers = modifiers.AsReadOnly(); }
        public int Ordinal { get; }
        // Unnamed prototype parameters have no invented symbol identity.
        public HlslSymbol? Symbol { get; }
        public HlslType Type { get; }
        public IReadOnlyList<string> Modifiers { get; }
    }
    public sealed class HlslFunctionSignature
    {
        internal HlslFunctionSignature(HlslType returnType, List<string> returnModifiers, List<HlslFunctionParameter> parameters, bool isComplete)
        { ReturnType = returnType; ReturnModifiers = returnModifiers.AsReadOnly(); Parameters = parameters.AsReadOnly(); IsComplete = isComplete; }
        public HlslType ReturnType { get; }
        public IReadOnlyList<string> ReturnModifiers { get; }
        public IReadOnlyList<HlslFunctionParameter> Parameters { get; }
        // Supported signature representation only, not HLSL validity or successful type resolution.
        // Plain float/int positive fixed 1D input arrays are supported; other arrays, generic arguments,
        // defaults and recovered headers are incomplete. Semantics are display-only.
        public bool IsComplete { get; }
    }
    public sealed class HlslSymbol
    {
        internal HlslSymbol(int id, HlslSymbolKind kind, HlslToken name, HlslType type, HlslScope scope, int visibleFrom)
        { Id = id; Kind = kind; Name = name.Text; Declaration = name.Span; BranchPath = name.BranchPath; Type = type; Scope = scope; VisibleFrom = visibleFrom; }
        // Unique within this analysis, not a cross-snapshot or cross-entry identifier.
        public int Id { get; }
        public string Name { get; }
        public string? Signature { get; internal set; }
        public HlslFunctionSignature? FunctionSignature { get; internal set; }
        public HlslSymbolKind Kind { get; }
        public TextSpan Declaration { get; }
        public IReadOnlyList<int> BranchPath { get; }
        public HlslType Type { get; internal set; }
        public HlslScope Scope { get; }
        public HlslScope? Members { get; internal set; }
        internal int VisibleFrom { get; }
    }
    public sealed class HlslScope
    {
        private readonly List<HlslSymbol> symbols = new List<HlslSymbol>();
        private readonly List<HlslScope> children = new List<HlslScope>();
        internal HlslScope(HlslScope? parent, TextSpan span) { Parent = parent; Span = span; parent?.children.Add(this); }
        public bool IsClosed { get; internal set; }
        public HlslScope? Parent { get; }
        public TextSpan Span { get; }
        public IReadOnlyList<HlslSymbol> Symbols { get { return symbols.AsReadOnly(); } }
        public IReadOnlyList<HlslScope> Children { get { return children.AsReadOnly(); } }
        internal void Add(HlslSymbol symbol) { symbols.Add(symbol); }
    }
    public sealed class HlslBinding
    {
        internal HlslBinding(HlslToken token, List<HlslSymbol> candidates, string reason)
        { Span = token.Span; Name = token.Text; Candidates = candidates.AsReadOnly(); Reason = reason; }
        public TextSpan Span { get; }
        public string Name { get; }
        public IReadOnlyList<HlslSymbol> Candidates { get; }
        public string Reason { get; }
    }
    public sealed class HlslSemanticResult
    {
        internal HlslSemanticResult(HlslParseResult parse, HlslScope root, List<HlslSymbol> symbols, List<HlslBinding> bindings, Dictionary<HlslNode, HlslType> types)
        {
            Parse = parse; RootScope = root; Symbols = symbols.AsReadOnly(); Bindings = bindings.AsReadOnly();
            ExpressionTypes = new ReadOnlyDictionary<HlslNode, HlslType>(types);
        }
        public HlslParseResult Parse { get; }
        public HlslScope RootScope { get; }
        public IReadOnlyList<HlslSymbol> Symbols { get; }
        public IReadOnlyList<HlslBinding> Bindings { get; }
        public IReadOnlyDictionary<HlslNode, HlslType> ExpressionTypes { get; }
    }
}
