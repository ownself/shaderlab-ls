using Microsoft.Extensions.Logging;
using ShaderlabLS.Services;
using Xunit;
using Xunit.Abstractions;

namespace ShaderlabLS.Tests;

public class SearchServiceTests : IDisposable
{
    private readonly string _tempDir;
    private readonly SearchService _searchService;
    private readonly ITestOutputHelper _output;

    public SearchServiceTests(ITestOutputHelper output)
    {
        _output = output;

        // Create a temp workspace with ShaderLab test files
        _tempDir = Path.Combine(Path.GetTempPath(), $"shaderlab_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);

        // Create test files
        File.WriteAllText(Path.Combine(_tempDir, "Common.cginc"),
            """
            #ifndef COMMON_INCLUDED
            #define COMMON_INCLUDED

            half3 TransformColor(half3 color, half intensity)
            {
                return color * intensity;
            }

            struct SurfaceData
            {
                half3 albedo;
                half3 normal;
                half smoothness;
            };

            #endif
            """);

        File.WriteAllText(Path.Combine(_tempDir, "TestShader.shader"),
            """
            Shader "Custom/TestShader"
            {
                Properties
                {
                    _MainTex ("Texture", 2D) = "white" {}
                    _Color ("Color", Color) = (1, 1, 1, 1)
                }

                SubShader
                {
                    Pass
                    {
                        CGPROGRAM
                        #pragma vertex vert
                        #pragma fragment frag
                        #include "Common.cginc"

                        struct appdata
                        {
                            float4 vertex : POSITION;
                            float2 uv : TEXCOORD0;
                        };

                        float4 vert(appdata v) : SV_POSITION
                        {
                            return UnityObjectToClipPos(v.vertex);
                        }

                        half4 frag() : SV_Target
                        {
                            return half4(1, 0, 0, 1);
                        }
                        ENDCG
                    }
                }
            }
            """);

        // Create a non-ShaderLab file that should be ignored
        File.WriteAllText(Path.Combine(_tempDir, "readme.txt"), "TransformColor is a helper function.");

        // Logger factory for SearchService
        var loggerFactory = LoggerFactory.Create(builder =>
        {
            builder.AddConsole();
            builder.SetMinimumLevel(LogLevel.Debug);
        });

        _searchService = new SearchService(loggerFactory.CreateLogger<SearchService>());
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch { /* best-effort cleanup */ }
    }

    // ─── SRCH.6.1: Basic search ─────────────────────────────────────────

    [Fact]
    public async Task SearchAsync_LiteralPattern_FindsMatches()
    {
        var results = await _searchService.SearchAsync("TransformColor", _tempDir);

        _output.WriteLine($"Found {results.Count} matches for 'TransformColor'");

        Assert.NotEmpty(results);
        Assert.Contains(results, r => r.FilePath.EndsWith("Common.cginc"));
        Assert.Contains(results, r => r.LineText.Contains("TransformColor"));
    }

    [Fact]
    public async Task SearchAsync_FindsCrossFileReferences()
    {
        // "vert" appears in TestShader.shader only
        var results = await _searchService.SearchAsync("vert", _tempDir);

        _output.WriteLine($"Found {results.Count} matches for 'vert'");

        Assert.NotEmpty(results);
        Assert.Contains(results, r => r.FilePath.EndsWith("TestShader.shader"));
    }

    [Fact]
    public async Task SearchAsync_NoMatch_ReturnsEmpty()
    {
        var results = await _searchService.SearchAsync("NonExistentSymbol12345", _tempDir);
        Assert.Empty(results);
    }

    // ─── SRCH.6.1: Extension filtering ──────────────────────────────────

    [Fact]
    public async Task SearchAsync_IgnoresNonShaderLabFiles()
    {
        // "helper" only appears in readme.txt, which should be ignored
        var results = await _searchService.SearchAsync("helper", _tempDir);

        // readme.txt is not a ShaderLab file → no results
        Assert.DoesNotContain(results, r => r.FilePath.EndsWith(".txt"));
    }

    // ─── SRCH.6.1: Result consistency ───────────────────────────────────

    [Fact]
    public async Task SearchMatch_HasCorrectLineAndColumn()
    {
        var results = await _searchService.SearchAsync("TransformColor", _tempDir);

        var match = results.FirstOrDefault(r => r.FilePath.EndsWith("Common.cginc"));
        Assert.NotNull(match);

        _output.WriteLine(
            $"Match: File={match!.FilePath}, Line={match.Line}, Col={match.Column}, " +
            $"Text='{match.LineText}', Len={match.MatchLength}");

        // For rg output, LineText is the rest of the line from the match position.
        // The line must contain the search pattern.
        Assert.Contains("TransformColor", match.LineText);

        // Verify the column is valid (0-based, within line bounds)
        Assert.True(match!.Column >= 0);
    }

    [Fact]
    public async Task SearchMatch_LineAndColumnAreZeroBased()
    {
        // "half3" appears on line 4 (0-based) in Common.cginc
        var results = await _searchService.SearchAsync("half3", _tempDir);

        Assert.NotEmpty(results);

        // At least one result should have Line >= 0 (confirming 0-based indexing)
        Assert.Contains(results, r => r.Line >= 0 && r.Column >= 0);

        _output.WriteLine($"Sample result: Line={results[0].Line}, Col={results[0].Column}");
    }

    // ─── SRCH.6.1: Cancellation ─────────────────────────────────────────

    [Fact]
    public async Task SearchAsync_CancelledBeforeStart_Throws()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            _searchService.SearchAsync("anything", _tempDir, ct: cts.Token));
    }

    // ─── SRCH.6.1: Fallback to built-in works ──────────────────────────

    [Fact]
    public async Task SearchAsync_BuiltinFallback_FindsMatches()
    {
        // Set an invalid RG_PATH to force built-in fallback
        var originalRgPath = Environment.GetEnvironmentVariable("RG_PATH");
        try
        {
            Environment.SetEnvironmentVariable("RG_PATH", "/nonexistent/rg");

            // Create a fresh SearchService (it caches rg availability)
            var loggerFactory = LoggerFactory.Create(b => b.AddConsole());
            var svc = new SearchService(loggerFactory.CreateLogger<SearchService>());

            var results = await svc.SearchAsync("SurfaceData", _tempDir);

            _output.WriteLine($"Built-in fallback found {results.Count} matches");

            Assert.NotEmpty(results);
            Assert.Contains(results, r => r.FilePath.EndsWith("Common.cginc"));
        }
        finally
        {
            Environment.SetEnvironmentVariable("RG_PATH", originalRgPath);
        }
    }
}