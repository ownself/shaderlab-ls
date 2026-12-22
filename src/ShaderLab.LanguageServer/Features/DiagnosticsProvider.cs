using System;
using System.Threading;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.LanguageServer.Protocol;
using ShaderLab.Syntax;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Text;

namespace ShaderLab.LanguageServer.Features
{
    public static class DiagnosticsProvider
    {
        private static void AddHlsl(PublishDiagnosticsParams result, DocumentAnalysis analysis, HlslParseResult parse)
        {
            // Only lexical certainty is published initially. Missing tokens may be macro artifacts.
            foreach (HlslDiagnostic diagnostic in parse.Lex.Diagnostics)
            {
                if (diagnostic.Code != HlslDiagnosticCode.UnterminatedComment && diagnostic.Code != HlslDiagnosticCode.UnterminatedLiteral) { continue; }
                if (result.Diagnostics.Count >= MaximumDiagnostics) { break; }
                result.Diagnostics.Add(new LspDiagnostic { Range = LspRange.From(analysis.Source, diagnostic.Span), Severity = 1,
                    Code = "Hlsl" + diagnostic.Code, Message = diagnostic.Message });
            }
        }
        public const int MaximumDiagnostics = 200;

        public static PublishDiagnosticsParams Build(DocumentAnalysis analysis, CancellationToken cancellation = default)
        {
            ArgumentNullException.ThrowIfNull(analysis);
            PublishDiagnosticsParams result = new PublishDiagnosticsParams
            {
                Uri = analysis.Document.Uri,
                Version = analysis.Source.Version
            };

            if (analysis.Parse != null)
            {
                foreach (SyntaxDiagnostic diagnostic in analysis.Parse.Diagnostics)
                {
                    if (result.Diagnostics.Count == MaximumDiagnostics)
                    {
                        result.Diagnostics.Add(new LspDiagnostic
                        {
                            Range = LspRange.From(analysis.Source, new TextSpan(0, 0)),
                            Severity = 2,
                            Code = "DiagnosticLimit",
                            Message = "Further diagnostics omitted (publication limit: 200)."
                        });
                        break;
                    }
                    result.Diagnostics.Add(new LspDiagnostic
                    {
                        Range = LspRange.From(analysis.Source, diagnostic.Span),
                        Severity = diagnostic.Severity == DiagnosticSeverity.Error ? 1 : 2,
                        Code = diagnostic.Code.ToString(),
                        Message = diagnostic.Message
                    });
                }
            }
            else if (analysis.Document.LanguageId.Equals("shaderlab", StringComparison.OrdinalIgnoreCase)
                && analysis.Source.Length > ShaderLabParser.MaximumSourceLength)
            {
                // A single point diagnostic avoids highlighting or scanning the oversized document.
                result.Diagnostics.Add(new LspDiagnostic
                {
                    Range = LspRange.From(analysis.Source, new TextSpan(0, 0)),
                    Severity = 2,
                    Code = "AnalysisLimit",
                    Message = analysis.Limitation!
                });
            }

            if (analysis.Hlsl != null) { AddHlsl(result, analysis, analysis.Hlsl); }
            foreach (EmbeddedHlslAnalysis embedded in analysis.EmbeddedHlsl)
            { if (embedded.Parse != null) { AddHlsl(result, analysis, embedded.Parse); } }
            var semantic = ConservativeSemanticDiagnostics.Find(analysis, cancellation);
            foreach (TextSpan span in semantic.MissingFields)
            {
                if (result.Diagnostics.Count >= MaximumDiagnostics) { break; }
                result.Diagnostics.Add(new LspDiagnostic { Range = LspRange.From(analysis.Source, span), Severity = 1,
                    Code = "HlslMissingField", Message = "No field with this name exists on the certified structure receiver." });
            }
            foreach (TextSpan span in semantic.ArgumentCounts)
            {
                if (result.Diagnostics.Count >= MaximumDiagnostics) { break; }
                result.Diagnostics.Add(new LspDiagnostic { Range = LspRange.From(analysis.Source, span), Severity = 1,
                    Code = "HlslArgumentCount", Message = "No visible complete source function signature accepts this argument count." });
            }
            return result;
        }
    }
}
