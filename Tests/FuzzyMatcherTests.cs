using ShaderlabLS.Services;

namespace ShaderlabLS.Tests;

/// <summary>
/// INT.1: Unit tests for FuzzyMatcher scoring, sorting, and edge cases.
/// Validates the core matching algorithm used by WorkspaceSymbol search.
/// </summary>
public class FuzzyMatcherTests
{
    // ─── Exact match (score 0-1) ──────────────────────────────────────

    [Fact]
    public void ExactMatch_CaseSensitive_Score0()
    {
        var items = new[] { "TestFunction", "testfunction" };
        var result = FuzzyMatcher.MatchAndSort("TestFunction", items, s => s);
        Assert.Equal(2, result.Count);
        Assert.Equal("TestFunction", result[0]); // exact case-sensitive = score 0
        Assert.Equal("testfunction", result[1]); // exact case-insensitive = score 1
    }

    [Fact]
    public void ExactMatch_CaseInsensitive_Score1_AfterExact()
    {
        var items = new[] { "testfunction", "TestFunction" };
        var result = FuzzyMatcher.MatchAndSort("TestFunction", items, s => s);
        Assert.Equal(2, result.Count);
        Assert.Equal("TestFunction", result[0]);
        Assert.Equal("testfunction", result[1]);
    }

    [Fact]
    public void ShortName_DoesNotMatchLongerQuery()
    {
        // Query "TestFunction" cannot match "Test" (name too short for subsequence)
        var items = new[] { "Test", "TestFunction", "testfunction" };
        var result = FuzzyMatcher.MatchAndSort("TestFunction", items, s => s);
        Assert.Equal(2, result.Count); // "Test" is filtered out
        Assert.Equal("TestFunction", result[0]);
    }

    // ─── Prefix match (score 2-3) ─────────────────────────────────────

    [Fact]
    public void PrefixMatch_CaseSensitive_Score2()
    {
        // "SomeOtherFunc" doesn't contain subsequence "Test"
        var items = new[] { "SomeOtherFunc", "TestPrefixMatch" };
        var result = FuzzyMatcher.MatchAndSort("Test", items, s => s);
        Assert.Single(result);
        Assert.Equal("TestPrefixMatch", result[0]);
    }

    [Fact]
    public void PrefixMatch_CaseInsensitive_Score3()
    {
        // "someFunc" doesn't contain 't' so subsequence fails
        var items = new[] { "someFunc", "testprefix_func" };
        var result = FuzzyMatcher.MatchAndSort("Test", items, s => s);
        Assert.Single(result);
        Assert.Equal("testprefix_func", result[0]);
    }

    // ─── CamelCase match (score 4) ────────────────────────────────────

    [Fact]
    public void CamelCaseMatch_Abbreviation_Score4()
    {
        // "gmp" matches "GetMaterialParameter" (G, M, P) as camelCase
        var items = new[] { "GetMaterialParameter", "SomeOtherFunction" };
        var result = FuzzyMatcher.MatchAndSort("gmp", items, s => s);
        Assert.Single(result);
        Assert.Equal("GetMaterialParameter", result[0]);
    }

    [Fact]
    public void CamelCaseMatch_TwoLetters()
    {
        var items = new[] { "GetMaterial", "GaussianMatrix" };
        var result = FuzzyMatcher.MatchAndSort("GM", items, s => s);
        Assert.Equal(2, result.Count);
        Assert.Equal("GetMaterial", result[0]); // G→G, M→M
    }

    [Fact]
    public void CamelCaseMatch_FallsBackToSubsequence()
    {
        // "gt" → no camel match (t isn't uppercase in "GetMaterial")
        // But subsequence matches: 'g'→G at 0, 't'→t at 2 → score 5
        var items = new[] { "GetMaterial" };
        var result = FuzzyMatcher.MatchAndSort("gt", items, s => s);
        Assert.Single(result);
    }

    // ─── Subsequence match (score 5+) ─────────────────────────────────

    [Fact]
    public void SubsequenceMatch_EarlierPosition_ScoresLower()
    {
        // "mat" in "MaterialFunction" at position 0 → score 5
        // "mat" in "SomeMaterial" at position 4 → score 9
        var items = new[] { "SomeMaterial", "MaterialFunction" };
        var result = FuzzyMatcher.MatchAndSort("mat", items, s => s);
        Assert.Equal("MaterialFunction", result[0]); // score 5
        Assert.Equal("SomeMaterial", result[1]);      // score 9
    }

    // ─── No match filtering ───────────────────────────────────────────

    [Fact]
    public void NoMatch_ExcludedFromResults()
    {
        var items = new[] { "Apple", "Banana", "Cherry" };
        var result = FuzzyMatcher.MatchAndSort("xyz", items, s => s);
        Assert.Empty(result);
    }

    [Fact]
    public void EmptyQuery_ReturnsAll()
    {
        var items = new[] { "Apple", "Banana", "Cherry" };
        var result = FuzzyMatcher.MatchAndSort("", items, s => s);
        Assert.Equal(3, result.Count);
    }

    [Fact]
    public void NullQuery_ReturnsAll()
    {
        var items = new[] { "Apple", "Banana" };
        var result = FuzzyMatcher.MatchAndSort(null!, items, s => s);
        Assert.Equal(2, result.Count);
    }

    // ─── Name selector ────────────────────────────────────────────────

    [Fact]
    public void NameSelector_UsedForMatching()
    {
        var items = new[]
        {
            new { Name = "GetMaterial", Value = 1 },
            new { Name = "SetMaterial", Value = 2 },
            new { Name = "Banana", Value = 3 }
        };
        var result = FuzzyMatcher.MatchAndSort("GM", items, x => x.Name);
        Assert.Single(result);
        Assert.Equal("GetMaterial", result[0].Name);
    }

    // ─── Edge cases ────────────────────────────────────────────────────

    [Fact]
    public void SingleCharacter_Matches()
    {
        var items = new[] { "float", "frag" };
        var result = FuzzyMatcher.MatchAndSort("f", items, s => s);
        Assert.Equal(2, result.Count);
        Assert.Equal("frag", result[0]); // prefix match (score 2) beats subsequence (score 5+)
    }

    [Fact]
    public void EmptyItemsList_ReturnsEmpty()
    {
        var result = FuzzyMatcher.MatchAndSort("test", Array.Empty<string>(), s => s);
        Assert.Empty(result);
    }
}