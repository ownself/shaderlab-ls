using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed partial class LspServerTests
    {
        [Theory]
        [InlineData(false, false)] [InlineData(true, false)] [InlineData(false, true)]
        public async Task ExploratoryDefinitionKeepsForeignAutoIsolationAndExplicitAuthority(bool explicitMode, bool separateClient)
        {
            string root = Path.Combine(Path.GetTempPath(), "exploratory-owner-" + Guid.NewGuid().ToString("N"));
            string owner = Path.Combine(root, "owner"), foreign = Path.Combine(root, "foreign");
            foreach (string project in new[] { owner, foreign })
            {
                foreach (string dir in new[] { "Assets", "Packages", "ProjectSettings" }) { Directory.CreateDirectory(Path.Combine(project, dir)); }
                File.WriteAllText(Path.Combine(project, "ProjectSettings", "ProjectVersion.txt"), "m_EditorVersion: 2022.3.17f1\n");
                File.WriteAllText(Path.Combine(project, "Assets", "header.hlsl"), "float target();");
            }
            try
            {
                string uri = new Uri(Path.Combine(foreign, "Assets", "host.shader")).AbsoluteUri;
                string text = "Shader \"T\" { SubShader { Pass { HLSLPROGRAM\n#error failed\n#include \"Assets/header.hlsl\"\nfloat use(){return target();}\nENDHLSL\n} } }";
                object includes = explicitMode ? new { projectRoot = owner } : (object)"auto";
                object query = new { textDocument = new { uri }, position = new { line = 3, character = 20 } };
                var session = await Run(Request(1, "initialize", JsonSerializer.Serialize(new { rootUri = new Uri(separateClient ? foreign : owner).AbsoluteUri, initializationOptions = new { includes, diagnostics = false } })),
                    Notify("initialized", "{}"), Open(uri, text, 1),
                    Request(2, "textDocument/definition", JsonSerializer.Serialize(query)),
                    Request(3, "workspace/executeCommand", JsonSerializer.Serialize(new { command = "shaderlab.definitionStatus", arguments = new[] { query } })),
                    Request(4, "shutdown", "null"), Notify("exit"));
                var locations = session.Messages.Single(m => m.TryGetProperty("id", out var id) && id.GetInt32() == 2).GetProperty("result");
                var status = session.Messages.Single(m => m.TryGetProperty("id", out var id) && id.GetInt32() == 3).GetProperty("result");
                Assert.Equal(explicitMode || separateClient ? 1 : 0, locations.GetArrayLength());
                if (locations.GetArrayLength() != 0)
                {
                    Assert.Equal(new Uri(Path.Combine(explicitMode ? owner : foreign, "Assets", "header.hlsl")).AbsoluteUri, locations[0].GetProperty("uri").GetString());
                    Assert.Equal("Exploratory", status.GetProperty("mode").GetString());
                }
                else { Assert.Contains(status.GetProperty("gaps").EnumerateArray(), g => g.GetProperty("kind").GetString() == "ForeignProject"); Assert.Empty(status.GetProperty("sources").EnumerateArray()); }
            }
            finally { Directory.Delete(root, true); }
        }
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task SharedFunctionFallbackHoverLabelsPotentialSignatures(bool alternatives)
        {
            string root = Path.Combine(Path.GetTempPath(), "written-hover-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
            try
            {
                string header = alternatives ? "#if FLAG\nfloat target(float x);\n#else\nint target(int x);\n#endif\n" : "float target(float x);\n";
                File.WriteAllText(Path.Combine(root, "decl.hlsl"), header);
                string uri = new Uri(Path.Combine(root, "host.shader")).AbsoluteUri;
                string text = "Shader \"T\"{SubShader{HLSLINCLUDE\n#error opaque\n#include \"decl.hlsl\"\nfloat use(){return target(1);}\nENDHLSL\nPass{HLSLPROGRAM\nENDHLSL\n}}}";
                var session = await Run(Request(1, "initialize", JsonSerializer.Serialize(new { initializationOptions = new { includes = new { projectRoot = root }, diagnostics = false } })), Notify("initialized", "{}"), Open(uri, text, 1),
                    Request(2, "textDocument/hover", JsonSerializer.Serialize(new { textDocument = new { uri }, position = new { line = 3, character = 21 } })), Request(3, "shutdown", "null"), Notify("exit"));
                var hover = session.Messages.Single(m => m.TryGetProperty("id", out var id) && id.GetInt32() == 2).GetProperty("result");
                string value = hover.GetProperty("contents").GetProperty("value").GetString()!;
                Assert.Contains("float target", value); Assert.Contains("Potential original function signatures", value);
                Assert.Contains("Not a compiler-effective binding", value);
                if (alternatives) Assert.Contains("int target", value);
                var range = hover.GetProperty("range"); Assert.Equal(3, range.GetProperty("start").GetProperty("line").GetInt32());
                Assert.Equal(19, range.GetProperty("start").GetProperty("character").GetInt32());
                Assert.Equal(25, range.GetProperty("end").GetProperty("character").GetInt32());
            }
            finally { Directory.Delete(root, true); }
        }
        [Fact]
        public async Task IncludedConditionalDepthLimitReturnsAtomicResourceStatusNotRpcError()
        {
            string root = Path.Combine(Path.GetTempPath(), "exploratory-conditional-depth-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
            try
            {
                File.WriteAllText(Path.Combine(root, "deep.hlsl"), string.Concat(Enumerable.Repeat("#if A\n", 65)) + "float target(int x);\n" + string.Concat(Enumerable.Repeat("#endif\n", 65)));
                File.WriteAllText(Path.Combine(root, "prior.hlsl"), "float target();\n");
                string uri = new Uri(Path.Combine(root, "host.shader")).AbsoluteUri;
                // A host declaration is a preferred baseline result, so stage the
                // exploratory candidate in an earlier include instead.
                string text = "Shader \"T\" { SubShader { Pass { HLSLPROGRAM\n#error failed\n#include \"prior.hlsl\"\n#include \"deep.hlsl\"\nfloat use(){return target();}\nENDHLSL\n} } }";
                object query = new { textDocument = new { uri }, position = new { line = 4, character = 20 } };
                var session = await Run(Request(1, "initialize", JsonSerializer.Serialize(new { initializationOptions = new { includes = new { projectRoot = root }, diagnostics = false } })), Notify("initialized", "{}"), Open(uri, text, 1),
                    Request(2, "textDocument/definition", JsonSerializer.Serialize(query)),
                    Request(3, "workspace/executeCommand", JsonSerializer.Serialize(new { command = "shaderlab.definitionStatus", arguments = new[] { query } })), Request(4, "shutdown", "null"), Notify("exit"));
                var definition = session.Messages.Single(m => m.TryGetProperty("id", out var id) && id.GetInt32() == 2);
                var explanation = session.Messages.Single(m => m.TryGetProperty("id", out var id) && id.GetInt32() == 3);
                Assert.False(definition.TryGetProperty("error", out _)); Assert.False(explanation.TryGetProperty("error", out _));
                Assert.Empty(definition.GetProperty("result").EnumerateArray());
                var status = explanation.GetProperty("result");
                Assert.Equal("ResourceLimit", status.GetProperty("outcome").GetString()); Assert.Equal(0, status.GetProperty("candidateCount").GetInt32());
                Assert.Empty(status.GetProperty("locations").EnumerateArray()); Assert.Empty(status.GetProperty("candidates").EnumerateArray());
                Assert.Equal("Exploratory", status.GetProperty("mode").GetString());
                var prior = Assert.Single(status.GetProperty("sources").EnumerateArray(), s => s.GetProperty("uri").GetString() == new Uri(Path.Combine(root, "prior.hlsl")).AbsoluteUri);
                Assert.Equal(1, prior.GetProperty("functions").GetInt32());
                Assert.Contains(status.GetProperty("gaps").EnumerateArray(), g => g.GetProperty("kind").GetString() == "ResourceLimit" && g.GetProperty("reason").GetString()!.Contains("64", StringComparison.Ordinal));
            }
            finally { Directory.Delete(root, true); }
        }
        [Fact]
        public async Task IncludedConditionalDepthPositiveControlReturnsPriorCandidateWithoutDeepInclude()
        {
            string root = Path.Combine(Path.GetTempPath(), "exploratory-conditional-depth-control-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
            try
            {
                string priorUri = new Uri(Path.Combine(root, "prior.hlsl")).AbsoluteUri;
                File.WriteAllText(Path.Combine(root, "prior.hlsl"), "float target();\n");
                string uri = new Uri(Path.Combine(root, "host.shader")).AbsoluteUri;
                string text = "Shader \"T\" { SubShader { Pass { HLSLPROGRAM\n#error failed\n#include \"prior.hlsl\"\nfloat use(){return target();}\nENDHLSL\n} } }";
                object query = new { textDocument = new { uri }, position = new { line = 3, character = 20 } };
                var session = await Run(Request(1, "initialize", JsonSerializer.Serialize(new { initializationOptions = new { includes = new { projectRoot = root }, diagnostics = false } })), Notify("initialized", "{}"), Open(uri, text, 1),
                    Request(2, "textDocument/definition", JsonSerializer.Serialize(query)),
                    Request(3, "workspace/executeCommand", JsonSerializer.Serialize(new { command = "shaderlab.definitionStatus", arguments = new[] { query } })), Request(4, "shutdown", "null"), Notify("exit"));
                var definition = session.Messages.Single(m => m.TryGetProperty("id", out var id) && id.GetInt32() == 2);
                var explanation = session.Messages.Single(m => m.TryGetProperty("id", out var id) && id.GetInt32() == 3);
                Assert.False(definition.TryGetProperty("error", out _)); Assert.False(explanation.TryGetProperty("error", out _));
                void AssertPriorLocation(JsonElement location)
                {
                    Assert.Equal(priorUri, location.GetProperty("uri").GetString());
                    var range = location.GetProperty("range");
                    Assert.Equal(0, range.GetProperty("start").GetProperty("line").GetInt32());
                    Assert.Equal(6, range.GetProperty("start").GetProperty("character").GetInt32());
                    Assert.Equal(0, range.GetProperty("end").GetProperty("line").GetInt32());
                    Assert.Equal(12, range.GetProperty("end").GetProperty("character").GetInt32());
                }
                AssertPriorLocation(Assert.Single(definition.GetProperty("result").EnumerateArray()));
                var status = explanation.GetProperty("result");
                Assert.Equal("Exploratory", status.GetProperty("mode").GetString());
                Assert.Equal("Partial", status.GetProperty("coverage").GetString());
                Assert.Equal("Candidates", status.GetProperty("outcome").GetString());
                Assert.Equal(1, status.GetProperty("candidateCount").GetInt32());
                AssertPriorLocation(Assert.Single(status.GetProperty("locations").EnumerateArray()));
                AssertPriorLocation(Assert.Single(status.GetProperty("candidates").EnumerateArray()).GetProperty("location"));
            }
            finally { Directory.Delete(root, true); }
        }
        [Theory]
        [InlineData("Macro")] [InlineData("Type")]
        public async Task PhysicalCandidateStatusSerializesCamelCaseKindAndExactEscapedEvidence(string kind)
        {
            string root = Path.Combine(Path.GetTempPath(), "exploratory-wire-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
            try
            {
                string signature = kind == "Macro" ? "#define target(x) " + "\\" + "\n  replace(x, \"quoted\\\\path\")" : "struct /*\"quoted\\\\path\"\n*/ target {";
                File.WriteAllText(Path.Combine(root, "header.hlsl"), signature + (kind == "Type" ? "float value;};" : "") + "\n");
                string uri = new Uri(Path.Combine(root, "host.shader")).AbsoluteUri;
                string text = "Shader \"T\" { SubShader { Pass { HLSLPROGRAM\n#error failed\n#include \"header.hlsl\"\n" + (kind == "Type" ? "target value;" : "float use(){target();}") + "\nENDHLSL\n} } }";
                object query = new { textDocument = new { uri }, position = new { line = 3, character = kind == "Type" ? 1 : 13 } };
                var session = await Run(Request(1, "initialize", JsonSerializer.Serialize(new { initializationOptions = new { includes = new { projectRoot = root }, diagnostics = false } })), Notify("initialized", "{}"), Open(uri, text, 1),
                    Request(2, "workspace/executeCommand", JsonSerializer.Serialize(new { command = "shaderlab.definitionStatus", arguments = new[] { query } })), Request(3, "shutdown", "null"), Notify("exit"));
                var status = session.Messages.Single(m => m.TryGetProperty("id", out var id) && id.GetInt32() == 2).GetProperty("result");
                var candidate = Assert.Single(status.GetProperty("candidates").EnumerateArray());
                Assert.Equal(kind, candidate.GetProperty("kind").GetString()); Assert.False(candidate.TryGetProperty("Kind", out _));
                Assert.Equal(signature, candidate.GetProperty("signature").GetString());
                Assert.False(candidate.TryGetProperty("Signature", out _));
                Assert.Equal(new Uri(Path.Combine(root, "header.hlsl")).AbsoluteUri, candidate.GetProperty("location").GetProperty("uri").GetString());
                Assert.Contains("\n", signature); Assert.Contains("\\", signature); Assert.Contains("\"", signature);
                Assert.Equal(1, candidate.GetProperty("header").GetProperty("end").GetProperty("line").GetInt32());
            }
            finally { Directory.Delete(root, true); }
        }
        [Theory]
        [InlineData(false, false)] [InlineData(false, true)]
        [InlineData(true, false)] [InlineData(true, true)]
        public async Task OversizedPhysicalEvidenceDoesNotProduceRpcErrorsOrCorruptPriorMetadata(bool pragma, bool prior)
        {
            string root = Path.Combine(Path.GetTempPath(), "oversized-evidence-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
            try
            {
                string oversized = pragma ? "#pragma multi_compile _ " + new string(' ', 4070) + "target\n" : "#if A\nfloat" + new string(' ', 5000) + " target()\n#else\nfloat" + new string(' ', 5000) + " target()\n#endif\n{}\n";
                File.WriteAllText(Path.Combine(root, "oversized.hlsl"), oversized);
                string uri = new Uri(Path.Combine(root, "host.shader")).AbsoluteUri;
                string text = "Shader \"T\" { SubShader { Pass { HLSLPROGRAM\n#error failed\n" + (prior ? "#define target 1\n" : "\n") + "#include \"oversized.hlsl\"\nfloat use(){target();}\nENDHLSL } } }";
                object query = new { textDocument = new { uri }, position = new { line = 4, character = 13 } };
                var session = await Run(Request(1, "initialize", JsonSerializer.Serialize(new { initializationOptions = new { includes = new { projectRoot = root }, diagnostics = false } })), Notify("initialized", "{}"), Open(uri, text, 1),
                    Request(2, "textDocument/definition", JsonSerializer.Serialize(query)),
                    Request(3, "workspace/executeCommand", JsonSerializer.Serialize(new { command = "shaderlab.definitionStatus", arguments = new[] { query } })), Request(4, "shutdown", "null"), Notify("exit"));
                var definition = session.Messages.Single(m => m.TryGetProperty("id", out var id) && id.GetInt32() == 2);
                var explanation = session.Messages.Single(m => m.TryGetProperty("id", out var id) && id.GetInt32() == 3);
                Assert.False(definition.TryGetProperty("error", out _)); Assert.False(explanation.TryGetProperty("error", out _));
                Assert.Equal(prior ? 1 : 0, definition.GetProperty("result").GetArrayLength());
                var candidates = explanation.GetProperty("result").GetProperty("candidates");
                Assert.Equal(prior ? 1 : 0, candidates.GetArrayLength());
                if (prior)
                {
                    Assert.Equal("Macro", candidates[0].GetProperty("kind").GetString()); Assert.Equal("Define", candidates[0].GetProperty("sourceKind").GetString());
                    Assert.Equal("CompilationUnit", candidates[0].GetProperty("ownerKind").GetString()); Assert.Equal("physical preprocessing directive", candidates[0].GetProperty("owner").GetString());
                }
            }
            finally { Directory.Delete(root, true); }
        }
        [Theory]
        [InlineData(0)] [InlineData(9)] [InlineData(33)]
        public async Task ConsumerInspectionIgnoresUntitledAndEnforcesAtomicLimits(int extraDocuments)
        {
            string root = Path.Combine(Path.GetTempPath(), "consumer-inspection-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
            try
            {
                string uri = new Uri(Path.Combine(root, "query.hlsl")).AbsoluteUri;
                string consumerUri = new Uri(Path.Combine(root, "consumer.shader")).AbsoluteUri;
                var messages = new System.Collections.Generic.List<string>
                {
                    Request(1, "initialize", JsonSerializer.Serialize(new { initializationOptions = new { includes = new { projectRoot = root }, diagnostics = false } })),
                    Notify("initialized", "{}"),
                    Notify("textDocument/didOpen", JsonSerializer.Serialize(new { textDocument = new { uri, languageId = "hlsl", version = 1, text = "#define REF target" } })),
                    Open("untitled:unrelated", "Shader \"Unused\" {}", 1),
                    Open(consumerUri, "Shader \"T\" { SubShader { Pass { HLSLPROGRAM\n#include \"query.hlsl\"\n#define target 1\nENDHLSL } } }", 1)
                };
                for (int i = 0; i < extraDocuments; i++)
                {
                    string extraUri = new Uri(Path.Combine(root, "extra" + i + (extraDocuments == 9 ? ".shader" : ".hlsl"))).AbsoluteUri;
                    messages.Add(Notify("textDocument/didOpen", JsonSerializer.Serialize(new { textDocument = new { uri = extraUri, languageId = extraDocuments == 9 ? "shaderlab" : "hlsl", version = 1, text = "" } })));
                }
                object query = new { textDocument = new { uri }, position = new { line = 0, character = 13 } };
                messages.Add(Request(2, "textDocument/definition", JsonSerializer.Serialize(query)));
                messages.Add(Request(3, "workspace/executeCommand", JsonSerializer.Serialize(new { command = "shaderlab.definitionStatus", arguments = new[] { query } })));
                messages.Add(Request(4, "shutdown", "null")); messages.Add(Notify("exit"));
                var session = await Run(messages.ToArray());
                var definition = session.Messages.Single(m => m.TryGetProperty("id", out var id) && id.GetInt32() == 2);
                var explanation = session.Messages.Single(m => m.TryGetProperty("id", out var id) && id.GetInt32() == 3);
                Assert.False(definition.TryGetProperty("error", out _)); Assert.False(explanation.TryGetProperty("error", out _));
                var status = explanation.GetProperty("result");
                if (extraDocuments == 0)
                {
                    Assert.Single(definition.GetProperty("result").EnumerateArray());
                    Assert.Equal(consumerUri, status.GetProperty("contextHostUri").GetString());
                }
                else
                {
                    Assert.Empty(definition.GetProperty("result").EnumerateArray()); Assert.Empty(status.GetProperty("candidates").EnumerateArray());
                    Assert.Equal("ResourceLimit", status.GetProperty("outcome").GetString());
                    Assert.Contains(status.GetProperty("gaps").EnumerateArray(), g => g.GetProperty("kind").GetString() == "ResourceLimit");
                }
            }
            finally { Directory.Delete(root, true); }
        }
        [Fact]
        public async Task AcceptedDefinitionBaselineAndEditingFeaturesRemainUnchanged()
        {
            string root = Path.Combine(Path.GetTempPath(), "exploratory-certified-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
            try
            {
                string uri = new Uri(Path.Combine(root, "host.shader")).AbsoluteUri;
                string text = "Shader \"T\" { SubShader { Pass { HLSLPROGRAM\nfloat target(){return 1;}\nfloat use(){return target();}\nENDHLSL\n} } }";
                object query = new { textDocument = new { uri }, position = new { line = 2, character = 20 } };
                var session = await Run(Request(1, "initialize", JsonSerializer.Serialize(new { initializationOptions = new { includes = new { projectRoot = root }, diagnostics = false } })), Notify("initialized", "{}"), Open(uri, text, 1),
                    Request(2, "textDocument/definition", JsonSerializer.Serialize(query)),
                    Request(3, "workspace/executeCommand", JsonSerializer.Serialize(new { command = "shaderlab.definitionStatus", arguments = new[] { query } })), Request(4, "shutdown", "null"), Notify("exit"));
                var locations = session.Messages.Single(m => m.TryGetProperty("id", out var id) && id.GetInt32() == 2).GetProperty("result");
                var status = session.Messages.Single(m => m.TryGetProperty("id", out var id) && id.GetInt32() == 3).GetProperty("result");
                Assert.Single(locations.EnumerateArray()); Assert.Equal(1, locations[0].GetProperty("range").GetProperty("start").GetProperty("line").GetInt32());
                Assert.Equal("Certified", status.GetProperty("mode").GetString()); Assert.Equal("Accepted", status.GetProperty("semanticStatus").GetString()); Assert.Empty(status.GetProperty("sources").EnumerateArray());
            }
            finally { Directory.Delete(root, true); }
        }
    }
}
