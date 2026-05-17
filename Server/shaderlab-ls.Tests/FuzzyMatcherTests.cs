using Xunit;

namespace ShaderlabLS.Tests;

public class FuzzyMatcherTests
{
    // ─── SRCH.6.2: Exact match (highest priority) ───────────────────────

    [Fact]
    public void ExactMatch_CaseSensitive_ScoresHighest()
    {
        var items = new[] { "ABS", "abs", "absFunc", "GetAbs" };
        var result = FuzzyMatcher.MatchAndSort("abs", items, s => s);

        Assert.Equal(4, result.Count);
        Assert.Equal("abs", result[0]); // exact case-sensitive match first
    }

    [Fact]
    public void ExactMatch_CaseInsensitive_RanksBelowCaseSensitive()
    {
        var items = new[] { "ABS", "abs" };
        var result = FuzzyMatcher.MatchAndSort("abs", items, s => s);

        Assert.Equal(2, result.Count);
        Assert.Equal("abs", result[0]); // case-sensitive exact wins
        Assert.Equal("ABS", result[1]); // case-insensitive exact second
    }

    // ─── SRCH.6.2: Prefix match > CamelCase match ──────────────────────

    [Fact]
    public void PrefixMatch_RanksAboveCamelMatch()
    {
        // "Get" is a prefix of "GetFoo" but only a camel match of "GradientEval"
        var items = new[] { "GradientEval", "GetFoo", "AbsValue" };
        var result = FuzzyMatcher.MatchAndSort("Get", items, s => s);

        Assert.True(result.Count >= 2);
        Assert.Equal("GetFoo", result[0]);  // prefix match
        Assert.Equal("GradientEval", result[1]); // camel match
    }

    // ─── SRCH.6.2: CamelCase match > Subsequence match ─────────────────

    [Fact]
    public void CamelMatch_RanksAboveSubsequenceMatch()
    {
        // "gmp" matches "GetMaterialParameter" by camel case (G, M, P)
        // "gmp" also matches "gamma_pow" as a subsequence, but camel wins
        var items = new[] { "gamma_pow", "GetMaterialParameter" };
        var result = FuzzyMatcher.MatchAndSort("gmp", items, s => s);

        Assert.Equal(2, result.Count);
        Assert.Equal("GetMaterialParameter", result[0]); // camel match (score 4)
        Assert.Equal("gamma_pow", result[1]);            // subsequence (score 5+)
    }

    [Fact]
    public void SubsequenceMatch_EarlierPosition_RanksHigher()
    {
        // "trl" in "GetMaterial" at position 5
        // "trl" in "trail" at position 0 — should rank higher
        var items = new[] { "GetMaterial", "trail" };
        var result = FuzzyMatcher.MatchAndSort("trl", items, s => s);

        Assert.Equal(2, result.Count);
        Assert.Equal("trail", result[0]);       // subsequence starting at 0 → score 5
        Assert.Equal("GetMaterial", result[1]); // subsequence starting at 5 → score 10
    }

    // ─── SRCH.6.2: Empty query returns all items ────────────────────────

    [Fact]
    public void EmptyQuery_ReturnsAllItemsInOriginalOrder()
    {
        var items = new[] { "Zebra", "Apple", "Banana" };
        var result = FuzzyMatcher.MatchAndSort("", items, s => s);

        Assert.Equal(3, result.Count);
        Assert.Equal("Zebra", result[0]);
        Assert.Equal("Apple", result[1]);
        Assert.Equal("Banana", result[2]);
    }

    [Fact]
    public void WhitespaceQuery_ReturnsAllItems()
    {
        var items = new[] { "foo", "bar" };
        var result = FuzzyMatcher.MatchAndSort("   ", items, s => s);

        Assert.Equal(2, result.Count);
    }

    // ─── Edge cases ─────────────────────────────────────────────────────

    [Fact]
    public void NullItems_ReturnsEmptyList()
    {
        var result = FuzzyMatcher.MatchAndSort("foo", Array.Empty<string>(), s => s);
        Assert.Empty(result);
    }

    [Fact]
    public void NoMatch_ReturnsEmptyList()
    {
        var items = new[] { "abc", "def" };
        var result = FuzzyMatcher.MatchAndSort("xyz", items, s => s);
        Assert.Empty(result);
    }

    [Fact]
    public void NullNameSelector_ItemSkipped()
    {
        var items = new[] { "foo", "bar" };
        // Third item returns null from selector
        var result = FuzzyMatcher.MatchAndSort("foo", items, s => s == "bar" ? null! : s);
        Assert.Equal(1, result.Count);
        Assert.Equal("foo", result[0]);
    }

    // ─── Stability: same score, shorter name first ─────────────────────

    [Fact]
    public void SameScore_ShorterNameFirst()
    {
        // Both are prefix matches (score 2)
        var items = new[] { "GetMaterialParameter", "GetMat" };
        var result = FuzzyMatcher.MatchAndSort("Get", items, s => s);

        Assert.Equal(2, result.Count);
        Assert.Equal("GetMat", result[0]);              // shorter name
        Assert.Equal("GetMaterialParameter", result[1]); // longer name
    }

    [Fact]
    public void CamelMatch_MultiWord()
    {
        // "UNM" should match "UnityNormalMapping" (U, N, M are all uppercase)
        var items = new[] { "UnityNormalMapping", "unity_normal_map" };
        var result = FuzzyMatcher.MatchAndSort("UNM", items, s => s);

        Assert.Equal(2, result.Count);
        Assert.Equal("UnityNormalMapping", result[0]); // camel match (score 4)
    }
}