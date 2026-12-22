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
        [Fact]
        public async Task ArgumentCountDiagnosticsTestsSharedHostErrorFixRestorePublications()
        {
            string uri = new Uri(Path.Combine(Path.GetTempPath(), "argument-count-shared-protocol.shader")).AbsoluteUri;
            string text = ArgumentCountDiagnosticsTests.SharedShader();
            var session = await Run(Request(1, "initialize", "{\"initializationOptions\":{\"includes\":{\"projectRoot\":\"" + JsonEncodedText.Encode(Path.GetTempPath()) + "\"}}}"), Notify("initialized", "{}"),
                Open(uri, text, 1), ConditionalCallChange(uri, text.Replace("f(1,2)", "f(1)", StringComparison.Ordinal), 2),
                ConditionalCallChange(uri, text, 3));
            var publications = ConditionalCallPublications(session, uri).Select(p => p.message.GetProperty("params")).ToArray();
            Assert.Equal(3, publications.Length);
            for (int index = 0; index < publications.Length; index++)
            {
                Assert.Equal(index + 1, publications[index].GetProperty("version").GetInt32());
                if (index == 1) { Assert.Empty(publications[index].GetProperty("diagnostics").EnumerateArray()); }
                else
                {
                    var diagnostic = Assert.Single(publications[index].GetProperty("diagnostics").EnumerateArray());
                    Assert.Equal("HlslArgumentCount", diagnostic.GetProperty("code").GetString());
                    Assert.Equal(1, diagnostic.GetProperty("severity").GetInt32());
                    var range = diagnostic.GetProperty("range");
                    Assert.Equal(3, range.GetProperty("start").GetProperty("line").GetInt32());
                    Assert.Equal("float use(){ /*😀*/ return ".Length, range.GetProperty("start").GetProperty("character").GetInt32());
                    Assert.Equal("float use(){ /*😀*/ return f".Length, range.GetProperty("end").GetProperty("character").GetInt32());
                }
            }
        }
        [Fact]
        public async Task ArgumentCountDiagnosticsTestsPublicVersionOneErrorVersionTwoFixClears()
        {
            string uri = new Uri(Path.Combine(Path.GetTempPath(), "argument-count-protocol.shader")).AbsoluteUri;
            string text = MissingFieldDiagnosticsTests.Shader("float f(int a);\nfloat use(){return f(1,2);}");
            var session = await Run(Request(1, "initialize", "{\"initializationOptions\":{\"includes\":{\"projectRoot\":\"" + JsonEncodedText.Encode(Path.GetTempPath()) + "\"}}}"), Notify("initialized", "{}"),
                Open(uri, text, 1), ConditionalCallChange(uri, text.Replace("f(1,2)", "f(1)", StringComparison.Ordinal), 2));
            var publications = ConditionalCallPublications(session, uri).Select(p => p.message.GetProperty("params")).ToArray();
            Assert.Equal(2, publications.Length);
            Assert.Equal(1, publications[0].GetProperty("version").GetInt32());
            var diagnostic = Assert.Single(publications[0].GetProperty("diagnostics").EnumerateArray());
            Assert.Equal("HlslArgumentCount", diagnostic.GetProperty("code").GetString());
            Assert.Equal(1, diagnostic.GetProperty("severity").GetInt32());
            Assert.Equal(2, publications[1].GetProperty("version").GetInt32());
            Assert.Empty(publications[1].GetProperty("diagnostics").EnumerateArray());
        }
        [Fact]
        public async Task MissingFieldDiagnosticsTestsSharedHostErrorFixRestorePublications()
        {
            string uri = new Uri(Path.Combine(Path.GetTempPath(), "missing-field-shared-protocol.shader")).AbsoluteUri;
            string text = MissingFieldDiagnosticsTests.SharedShader();
            var session = await Run(Request(1, "initialize", "{\"initializationOptions\":{\"includes\":{\"projectRoot\":\"" + JsonEncodedText.Encode(Path.GetTempPath()) + "\"}}}"), Notify("initialized", "{}"),
                Open(uri, text, 1), ConditionalCallChange(uri, text.Replace("typo", "field", StringComparison.Ordinal), 2),
                ConditionalCallChange(uri, text, 3));
            var publications = ConditionalCallPublications(session, uri).Select(p => p.message.GetProperty("params")).ToArray();
            Assert.Equal(3, publications.Length);
            for (int index = 0; index < publications.Length; index++)
            {
                Assert.Equal(index + 1, publications[index].GetProperty("version").GetInt32());
                if (index == 1) { Assert.Empty(publications[index].GetProperty("diagnostics").EnumerateArray()); }
                else
                {
                    var diagnostic = Assert.Single(publications[index].GetProperty("diagnostics").EnumerateArray());
                    Assert.Equal("HlslMissingField", diagnostic.GetProperty("code").GetString());
                    Assert.Equal(3, diagnostic.GetProperty("range").GetProperty("start").GetProperty("line").GetInt32());
                }
            }
        }
        [Fact]
        public async Task MissingFieldDiagnosticsTestsPublicVersionOneErrorVersionTwoFixClears()
        {
            string uri = new Uri(Path.Combine(Path.GetTempPath(), "missing-field-protocol.shader")).AbsoluteUri;
            string text = MissingFieldDiagnosticsTests.Shader("struct S {float field;};\nfloat use(S value){return value.typo;}");
            var session = await Run(Request(1, "initialize", "{\"initializationOptions\":{\"includes\":{\"projectRoot\":\"" + JsonEncodedText.Encode(Path.GetTempPath()) + "\"}}}"), Notify("initialized", "{}"),
                Open(uri, text, 1), ConditionalCallChange(uri, text.Replace("typo", "field", StringComparison.Ordinal), 2));
            var publications = ConditionalCallPublications(session, uri).Select(p => p.message.GetProperty("params")).ToArray();
            Assert.Equal(2, publications.Length);
            Assert.Equal(1, publications[0].GetProperty("version").GetInt32());
            var diagnostic = Assert.Single(publications[0].GetProperty("diagnostics").EnumerateArray());
            Assert.Equal("HlslMissingField", diagnostic.GetProperty("code").GetString());
            Assert.Equal(1, diagnostic.GetProperty("severity").GetInt32());
            Assert.Equal(2, publications[1].GetProperty("version").GetInt32());
            Assert.Empty(publications[1].GetProperty("diagnostics").EnumerateArray());
        }
    }
}
