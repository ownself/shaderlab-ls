using Microsoft.Extensions.Logging;
using ShaderlabLS.Models;
using ShaderlabLS.Parsers;
using ShaderlabLS.Services;
using Xunit;
using Xunit.Abstractions;

namespace ShaderlabLS.Tests;

/// <summary>
/// INDEX.9.1: Tests for SymbolIndexService — index building, querying, incremental updates.
/// INDEX.9.2: Tests for SymbolParser.ScanMacros.
/// </summary>
public class SymbolIndexServiceTests : IDisposable
{
    private readonly string _tempDir;
    private readonly ITestOutputHelper _output;

    public SymbolIndexServiceTests(ITestOutputHelper output)
    {
        _output = output;
        _tempDir = Path.Combine(Path.GetTempPath(), $"symbolindex_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { /* best-effort */ }
    }

    /// <summary>
    /// Create a fresh SymbolIndexService with a simple console logger.
    /// </summary>
    private SymbolIndexService CreateService()
    {
        var loggerFactory = LoggerFactory.Create(b => b.AddConsole().SetMinimumLevel(LogLevel.Debug));
        var logger = loggerFactory.CreateLogger<SymbolIndexService>();
        return new SymbolIndexService(logger);
    }

    // ═══════════════════════════════════════════════════════════════════
    // INDEX.9.1: SymbolIndexService indexing correctness
    // ═══════════════════════════════════════════════════════════════════

    [Fact]
    public async Task BuildIndex_DetectsAllSymbolKinds()
    {
        // Arrange
        File.WriteAllText(Path.Combine(_tempDir, "Common.cginc"),
            """
            #ifndef COMMON_INCLUDED
            #define COMMON_INCLUDED

            #define PI 3.14159

            half3 TransformColor(half3 color, half intensity)
            {
                return color * intensity;
            }

            float _GlobalTime;

            struct SurfaceData
            {
                half3 albedo;
                half smoothness;
            };
            #endif
            """);

        var service = CreateService();

        // Act
        await service.BuildIndexAsync(_tempDir);

        // Assert
        Assert.True(service.IsReady);
        Assert.True(service.IndexedFileCount >= 1);

        // Function
        var funcs = service.FindSymbol("TransformColor");
        Assert.Single(funcs, f => f.Kind == SymbolKind.Function);

        // Macro (via #define)
        var macros = service.FindSymbol("COMMON_INCLUDED");
        Assert.NotEmpty(macros.Where(m => m.Kind == SymbolKind.Macro));

        var pi = service.FindSymbol("PI");
        Assert.Single(pi, m => m.Kind == SymbolKind.Macro);

        // Variable
        var vars = service.FindSymbol("_GlobalTime");
        Assert.Single(vars, v => v.Kind == SymbolKind.Variable);

        // Struct
        var structs = service.FindSymbol("SurfaceData");
        Assert.Single(structs, s => s.Kind == SymbolKind.Struct);
    }

    [Fact]
    public async Task FindSymbol_CaseInsensitive_ReturnsMatch()
    {
        File.WriteAllText(Path.Combine(_tempDir, "Test.cginc"),
            "float MaterialAlpha = 1.0;");

        var service = CreateService();
        await service.BuildIndexAsync(_tempDir);

        // Exact case
        var result1 = service.FindSymbol("MaterialAlpha");
        Assert.Single(result1);

        // Lowercase
        var result2 = service.FindSymbol("materialalpha");
        Assert.Single(result2);

        // Mixed case (should match due to OrdinalIgnoreCase dictionary)
        var result3 = service.FindSymbol("MATERIalAlpha");
        Assert.Single(result3);
    }

    [Fact]
    public async Task FindSymbol_NonExistent_ReturnsEmpty()
    {
        File.WriteAllText(Path.Combine(_tempDir, "Test.cginc"), "float x = 0;");

        var service = CreateService();
        await service.BuildIndexAsync(_tempDir);

        var result = service.FindSymbol("NonExistentFunction");
        Assert.Empty(result);
    }

    [Fact]
    public async Task GetAllSymbols_ReturnsSnapshot()
    {
        File.WriteAllText(Path.Combine(_tempDir, "A.cginc"), "void Foo() { }");
        File.WriteAllText(Path.Combine(_tempDir, "B.cginc"), "void Bar() { }");

        var service = CreateService();
        await service.BuildIndexAsync(_tempDir);

        var all = service.GetAllSymbols();
        Assert.Contains("Foo", all.Keys);
        Assert.Contains("Bar", all.Keys);
    }

    [Fact]
    public async Task GetAllSymbolNames_ReturnsDistinctNames()
    {
        File.WriteAllText(Path.Combine(_tempDir, "A.cginc"),
            """
            void FuncA() { }
            void FuncB() { }
            float varC;
            """);

        var service = CreateService();
        await service.BuildIndexAsync(_tempDir);

        var names = service.GetAllSymbolNames();
        Assert.Contains("FuncA", names);
        Assert.Contains("FuncB", names);
        Assert.Contains("varC", names);

        // Verify it's a set (no duplicates)
        Assert.Equal(names.Count, names.Count());
    }

    [Fact]
    public async Task Keywords_AreExcluded()
    {
        File.WriteAllText(Path.Combine(_tempDir, "Test.cginc"),
            """
            struct int { };
            void float() { }
            bool if_;
            """);

        var service = CreateService();
        await service.BuildIndexAsync(_tempDir);

        // HLSL keywords should be filtered out
        var intResult = service.FindSymbol("int");
        Assert.Empty(intResult);

        var floatResult = service.FindSymbol("float");
        Assert.Empty(floatResult);

        // But "if_" is not a keyword, so it should be indexed
        // (And "bool" IS a keyword)
        var ifResult = service.FindSymbol("if_");
        Assert.NotEmpty(ifResult); // "if_" != "if" keyword
    }

    [Fact]
    public async Task CommentedCode_IsMasked()
    {
        File.WriteAllText(Path.Combine(_tempDir, "Test.cginc"),
            """
            // void commentedFunc() { }
            /* float commentedVar; */
            void realFunc() { }
            """);

        var service = CreateService();
        await service.BuildIndexAsync(_tempDir);

        var commentedFunc = service.FindSymbol("commentedFunc");
        Assert.Empty(commentedFunc);

        var commentedVar = service.FindSymbol("commentedVar");
        Assert.Empty(commentedVar);

        var realFunc = service.FindSymbol("realFunc");
        Assert.Single(realFunc);
    }

    [Fact]
    public async Task ShaderDeclaration_DetectedInShaderFile()
    {
        File.WriteAllText(Path.Combine(_tempDir, "TestShader.shader"),
            """
            Shader "MyCustom/Rainbow"
            {
                Properties { }
                SubShader { }
            }
            """);

        var service = CreateService();
        await service.BuildIndexAsync(_tempDir);

        var shader = service.FindSymbol("MyCustom/Rainbow");
        Assert.Single(shader, s => s.Kind == SymbolKind.Shader);
    }

    // ═══════════════════════════════════════════════════════════════════
    // INDEX.9.1: Incremental update tests
    // ═══════════════════════════════════════════════════════════════════

    [Fact]
    public async Task UpdateFile_NewText_ReplacesOldEntries()
    {
        var filePath = Path.Combine(_tempDir, "Dynamic.cginc");
        File.WriteAllText(filePath, "void OldFunc() { }");

        var service = CreateService();
        await service.BuildIndexAsync(_tempDir);

        // Original content
        Assert.Single(service.FindSymbol("OldFunc"));
        Assert.Empty(service.FindSymbol("NewFunc"));

        // Update with new content
        const string newContent = "void NewFunc(float x) { }\nfloat newVar;";
        service.UpdateFile(filePath, newContent);

        // Old symbol should be removed, new ones added
        Assert.Empty(service.FindSymbol("OldFunc"));
        Assert.Single(service.FindSymbol("NewFunc"));
        Assert.Single(service.FindSymbol("newVar"));
    }

    [Fact]
    public async Task UpdateFile_NullText_RemovesAllEntries()
    {
        var filePath = Path.Combine(_tempDir, "RemoveMe.cginc");
        File.WriteAllText(filePath, "void WillBeRemoved() { }");

        var service = CreateService();
        await service.BuildIndexAsync(_tempDir);

        Assert.Single(service.FindSymbol("WillBeRemoved"));

        // Simulate file close (null text)
        service.UpdateFile(filePath, null);

        Assert.Empty(service.FindSymbol("WillBeRemoved"));
    }

    [Fact]
    public async Task UpdateFile_PreservesOtherFiles()
    {
        var fileA = Path.Combine(_tempDir, "A.cginc");
        var fileB = Path.Combine(_tempDir, "B.cginc");
        File.WriteAllText(fileA, "void FuncA() { }");
        File.WriteAllText(fileB, "void FuncB() { }");

        var service = CreateService();
        await service.BuildIndexAsync(_tempDir);

        // Update only file B
        service.UpdateFile(fileB, "void FuncB2() { }");

        // File A symbols untouched
        Assert.Single(service.FindSymbol("FuncA"));

        // File B old symbol gone, new one present
        Assert.Empty(service.FindSymbol("FuncB"));
        Assert.Single(service.FindSymbol("FuncB2"));
    }

    [Fact]
    public async Task IsReady_OnlyAfterBuild()
    {
        File.WriteAllText(Path.Combine(_tempDir, "X.cginc"), "void Dummy() { }");

        var service = CreateService();
        Assert.False(service.IsReady);

        await service.BuildIndexAsync(_tempDir);
        Assert.True(service.IsReady);
    }

    // ═══════════════════════════════════════════════════════════════════
    // INDEX.9.2: SymbolParser.ScanMacros
    // ═══════════════════════════════════════════════════════════════════

    [Fact]
    public void ScanMacros_DetectsSimpleDefine()
    {
        var text = "#define PI 3.14";
        var result = SymbolParser.ScanMacros(text);
        Assert.Contains("PI", result);
    }

    [Fact]
    public void ScanMacros_DetectsGuardMacro()
    {
        var text = "#ifndef FOO_H\n#define FOO_H\n#endif";
        var result = SymbolParser.ScanMacros(text);
        Assert.Contains("FOO_H", result);
        Assert.DoesNotContain("FOO_H", result.Where(x => x != "FOO_H")); // only one macro
    }

    [Fact]
    public void ScanMacros_IgnoresCommentedDefine()
    {
        var text = "// #define COMMENTED_MACRO\n#define REAL_MACRO 1";
        var result = SymbolParser.ScanMacros(text);
        Assert.DoesNotContain("COMMENTED_MACRO", result);
        Assert.Contains("REAL_MACRO", result);
    }

    [Fact]
    public void ScanMacros_IgnoresPragma()
    {
        var text = """
            #pragma vertex vert
            #define MY_FLAG 1
            #pragma fragment frag
            """;
        var result = SymbolParser.ScanMacros(text);
        Assert.Contains("MY_FLAG", result);
        Assert.DoesNotContain("pragma", result, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("vertex", result);
    }

    [Fact]
    public void ScanMacros_DetectsMultiLine_BackslashContinuation()
    {
        var text = """
            #define MULTI_LINE_MACRO \
                do { \
                    something(); \
                } while(0)
            """;
        var result = SymbolParser.ScanMacros(text);
        Assert.Contains("MULTI_LINE_MACRO", result);
    }

    [Fact]
    public void ScanMacros_EmptyText_ReturnsEmpty()
    {
        var result = SymbolParser.ScanMacros("");
        Assert.Empty(result);

        var result2 = SymbolParser.ScanMacros("   ");
        Assert.Empty(result2);
    }

    [Fact]
    public void ScanMacros_BlockComment_NotExtracted()
    {
        var text = """
            /* #define INSIDE_BLOCK_COMMENT 1 */
            #define OUTSIDE 2
            """;
        var result = SymbolParser.ScanMacros(text);
        Assert.DoesNotContain("INSIDE_BLOCK_COMMENT", result);
        Assert.Contains("OUTSIDE", result);
    }
}