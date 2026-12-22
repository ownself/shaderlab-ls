using System;
using System.Collections.Generic;
using System.Globalization;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.LanguageServer.Protocol;
using ShaderLab.Syntax;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Text;

namespace ShaderLab.LanguageServer.Features
{
    public static class DocumentSymbolProvider
    {
        private const int MaximumHlslSymbols = 4096;

        public static List<DocumentSymbol> Build(DocumentAnalysis analysis)
        {
            ArgumentNullException.ThrowIfNull(analysis);
            if (analysis.Parse != null)
            {
                int remaining = MaximumHlslSymbols;
                return BuildChildren(analysis, analysis.Parse.Root, ref remaining);
            }
            if (analysis.Hlsl != null)
            {
                int remaining = MaximumHlslSymbols;
                return BuildHlslSymbols(analysis.Source, analysis.Hlsl.Root, analysis.Hlsl.Lex.Source.ContentSpan, ref remaining);
            }
            return new List<DocumentSymbol>();
        }

        private static List<DocumentSymbol> BuildChildren(DocumentAnalysis analysis, ShaderLabNode parent, ref int remaining)
        {
            List<DocumentSymbol> symbols = new List<DocumentSymbol>();
            int subShaderNumber = 0;
            int passNumber = 0;
            foreach (SyntaxNode element in parent.Elements)
            {
                if (element is not ShaderLabNode node) { continue; }
                if (node.Kind == ShaderLabNodeKind.SubShader) { subShaderNumber++; }
                if (node.Kind == ShaderLabNodeKind.Pass) { passNumber++; }
                DocumentSymbol? symbol = BuildSymbol(analysis, node, subShaderNumber, passNumber, ref remaining);
                if (symbol != null) { symbols.Add(symbol); }
            }
            return symbols;
        }

        private static DocumentSymbol? BuildSymbol(DocumentAnalysis analysis, ShaderLabNode node, int subShaderNumber, int passNumber, ref int remaining)
        {
            TextSnapshot source = analysis.Source;
            SyntaxToken? selection = FirstToken(node);
            string name;
            int kind;
            bool hasChildren = true;
            bool embeddedHlsl = false;
            // Numeric kinds are the LSP SymbolKind values, not syntax node kinds.
            switch (node.Kind)
            {
                case ShaderLabNodeKind.Shader:
                    SyntaxToken? shaderName = StringToken(node);
                    name = shaderName == null ? "Shader" : "Shader " + shaderName.Text;
                    selection = shaderName ?? selection;
                    kind = 5; // Class
                    break;
                case ShaderLabNodeKind.Properties:
                    name = "Properties";
                    kind = 3; // Namespace
                    break;
                case ShaderLabNodeKind.Property:
                    name = selection == null ? "Property" : selection.Text;
                    kind = 7; // Property
                    hasChildren = false;
                    break;
                case ShaderLabNodeKind.SubShader:
                    name = "SubShader " + subShaderNumber.ToString(CultureInfo.InvariantCulture);
                    kind = 3; // Namespace
                    break;
                case ShaderLabNodeKind.Pass:
                    SyntaxToken? passName = PassName(node);
                    name = passName == null ? "Pass " + passNumber.ToString(CultureInfo.InvariantCulture) : "Pass " + passName.Text;
                    selection = passName ?? selection;
                    kind = 6; // Method
                    break;
                case ShaderLabNodeKind.HlslProgram:
                    name = "HLSLPROGRAM";
                    kind = 2; // Module
                    hasChildren = false;
                    embeddedHlsl = true;
                    break;
                case ShaderLabNodeKind.HlslInclude:
                    name = "HLSLINCLUDE";
                    kind = 2; // Module
                    hasChildren = false;
                    embeddedHlsl = true;
                    break;
                case ShaderLabNodeKind.CgProgram:
                    name = "CGPROGRAM";
                    kind = 2; // Module
                    hasChildren = false;
                    embeddedHlsl = true;
                    break;
                case ShaderLabNodeKind.CgInclude:
                    name = "CGINCLUDE";
                    kind = 2; // Module
                    hasChildren = false;
                    embeddedHlsl = true;
                    break;
                case ShaderLabNodeKind.GlslProgram:
                    name = "GLSLPROGRAM";
                    kind = 2; // Module
                    hasChildren = false;
                    break;
                case ShaderLabNodeKind.GlslInclude:
                    name = "GLSLINCLUDE";
                    kind = 2; // Module
                    hasChildren = false;
                    break;
                default:
                    return null;
            }
            List<DocumentSymbol> children;
            if (hasChildren)
            {
                children = BuildChildren(analysis, node, ref remaining);
            }
            else if (embeddedHlsl && node is EmbeddedProgramNode program)
            {
                children = BuildEmbeddedHlslChildren(analysis, program, ref remaining);
            }
            else
            {
                children = new List<DocumentSymbol>();
            }
            return new DocumentSymbol
            {
                Name = name,
                Kind = kind,
                Range = LspRange.From(source, node.Span),
                SelectionRange = LspRange.From(source, selection == null ? new TextSpan(node.Span.Start, 0) : selection.Span),
                Children = children
            };
        }

        private static List<DocumentSymbol> BuildEmbeddedHlslChildren(DocumentAnalysis analysis, EmbeddedProgramNode program, ref int remaining)
        {
            foreach (EmbeddedHlslAnalysis embedded in analysis.EmbeddedHlsl)
            {
                if (ReferenceEquals(embedded.Program, program) && embedded.Parse != null)
                {
                    return BuildHlslSymbols(analysis.Source, embedded.Parse.Root, program.Span, ref remaining);
                }
            }
            return new List<DocumentSymbol>();
        }

        private static List<DocumentSymbol> BuildHlslSymbols(TextSnapshot source, HlslNode container, TextSpan parentSpan, ref int remaining, bool fields = false)
        {
            List<DocumentSymbol> symbols = new List<DocumentSymbol>();
            foreach (SyntaxNode element in container.Elements)
            {
                if (remaining <= 0) { break; }
                if (element is not HlslNode node) { continue; }
                if (node.Span.Start < parentSpan.Start || node.Span.End > parentSpan.End) { continue; }
                if (node.Kind == HlslNodeKind.Struct || node.Kind == HlslNodeKind.ConstantBuffer)
                {
                    HlslToken? keyword = FirstHlslToken(node);
                    HlslToken? identifier = AggregateName(node);
                    if (identifier == null || identifier.IsMissing || string.IsNullOrWhiteSpace(identifier.Text)) { continue; }
                    if (identifier.Span.Start < node.Span.Start || identifier.Span.End > node.Span.End) { continue; }
                    remaining--;
                    bool isStruct = node.Kind == HlslNodeKind.Struct;
                    string label = isStruct ? identifier.Text : (keyword != null ? keyword.Text + " " : "cbuffer ") + identifier.Text;
                    symbols.Add(new DocumentSymbol
                    {
                        Name = label,
                        Kind = isStruct ? 23 : 3, // Struct : Namespace
                        Range = LspRange.From(source, node.Span),
                        SelectionRange = LspRange.From(source, identifier.Span),
                        Children = BuildHlslSymbols(source, node, node.Span, ref remaining, fields: true)
                    });
                }
                else if (node.Kind == HlslNodeKind.Function)
                {
                    HlslToken? identifier = FunctionName(node);
                    if (identifier == null || identifier.IsMissing || string.IsNullOrWhiteSpace(identifier.Text)) { continue; }
                    if (identifier.Span.Start < node.Span.Start || identifier.Span.End > node.Span.End) { continue; }
                    remaining--;
                    symbols.Add(new DocumentSymbol
                    {
                        Name = identifier.Text,
                        Kind = 12, // Function
                        Range = LspRange.From(source, node.Span),
                        SelectionRange = LspRange.From(source, identifier.Span)
                    });
                }
                else if (node.Kind == HlslNodeKind.Declaration)
                {
                    HlslToken? primary = FirstHlslIdentifier(node);
                    List<HlslNode> extraDeclarators = new List<HlslNode>();
                    foreach (SyntaxNode part in node.Elements)
                    {
                        if (part is HlslNode decl && decl.Kind == HlslNodeKind.Declarator) { extraDeclarators.Add(decl); }
                    }
                    if (primary != null && !primary.IsMissing && !string.IsNullOrWhiteSpace(primary.Text) && remaining > 0)
                    {
                        TextSpan range = extraDeclarators.Count == 0 ? node.Span : primary.Span;
                        if (range.Start >= parentSpan.Start && range.End <= parentSpan.End &&
                            primary.Span.Start >= range.Start && primary.Span.End <= range.End)
                        {
                            remaining--;
                            symbols.Add(new DocumentSymbol
                            {
                                Name = primary.Text,
                                Kind = fields ? 8 : 13, // Field : Variable
                                Range = LspRange.From(source, range),
                                SelectionRange = LspRange.From(source, primary.Span)
                            });
                        }
                    }
                    foreach (HlslNode decl in extraDeclarators)
                    {
                        if (remaining <= 0) { break; }
                        HlslToken? identifier = FirstHlslIdentifier(decl);
                        if (identifier == null || identifier.IsMissing || string.IsNullOrWhiteSpace(identifier.Text)) { continue; }
                        TextSpan range = decl.Span;
                        if (range.Start < parentSpan.Start || range.End > parentSpan.End) { continue; }
                        if (identifier.Span.Start < range.Start || identifier.Span.End > range.End) { continue; }
                        remaining--;
                        symbols.Add(new DocumentSymbol
                        {
                            Name = identifier.Text,
                            Kind = fields ? 8 : 13, // Field : Variable
                            Range = LspRange.From(source, range),
                            SelectionRange = LspRange.From(source, identifier.Span)
                        });
                    }
                }
            }
            return symbols;
        }

        private static HlslToken? FirstHlslToken(HlslNode node)
        {
            foreach (SyntaxNode element in node.Elements)
            {
                if (element is HlslToken token && !token.IsMissing) { return token; }
            }
            return null;
        }

        private static HlslToken? AggregateName(HlslNode node)
        {
            bool skippedKeyword = false;
            foreach (SyntaxNode element in node.Elements)
            {
                if (element is not HlslToken token || token.IsMissing) { continue; }
                if (!skippedKeyword) { skippedKeyword = true; continue; }
                if (token.Kind == HlslTokenKind.Identifier || token.Kind == HlslTokenKind.Keyword) { return token; }
                break;
            }
            return null;
        }

        private static HlslToken? FunctionName(HlslNode node)
        {
            foreach (SyntaxNode element in node.Elements)
            {
                if (element is HlslToken token && !token.IsMissing && token.Kind == HlslTokenKind.Identifier) { return token; }
            }
            return null;
        }

        private static HlslToken? FirstHlslIdentifier(HlslNode node)
        {
            foreach (SyntaxNode element in node.Elements)
            {
                if (element is HlslToken token && !token.IsMissing && token.Kind == HlslTokenKind.Identifier) { return token; }
            }
            return null;
        }

        private static SyntaxToken? FirstToken(ShaderLabNode node)
        {
            foreach (SyntaxNode element in node.Elements)
            {
                if (element is SyntaxToken token && !token.IsMissing) { return token; }
            }
            return null;
        }

        private static SyntaxToken? StringToken(ShaderLabNode node)
        {
            foreach (SyntaxNode element in node.Elements)
            {
                if (element is SyntaxToken token && !token.IsMissing && token.Kind == SyntaxKind.StringToken) { return token; }
            }
            return null;
        }

        private static SyntaxToken? PassName(ShaderLabNode node)
        {
            foreach (SyntaxNode element in node.Elements)
            {
                if (element is ShaderLabNode command && command.Kind == ShaderLabNodeKind.Command)
                {
                    SyntaxToken? keyword = FirstToken(command);
                    if (keyword != null && keyword.Text.Equals("Name", StringComparison.OrdinalIgnoreCase))
                    {
                        SyntaxToken? name = StringToken(command);
                        if (name != null && name.Text.Length > 2) { return name; }
                    }
                }
            }
            return null;
        }
    }
}
