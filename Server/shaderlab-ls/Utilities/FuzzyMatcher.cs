namespace ShaderlabLS;

/// <summary>
/// Subsequence fuzzy matching for workspace symbol search.
///
/// Scoring priority (lower score = higher rank):
///   0 — Exact match (case-sensitive)
///   1 — Exact match (case-insensitive)
///   2 — Prefix match (case-sensitive)
///   3 — Prefix match (case-insensitive)
///   4 — CamelCase match (query chars match uppercase letters in name)
///   5+ — Subsequence match (score 5 + position of first matched char; earlier = better)
///   ∞ — No match (filtered out)
///
/// Sort key format: {score:D2}_{name.Length:D5}_{name}
/// This ensures stable, deterministic ordering within the same score tier.
/// </summary>
public static class FuzzyMatcher
{
    /// <summary>
    /// Filter and sort items by fuzzy match score against the query.
    /// Returns only items with a score ≥ 0, sorted by score ascending (best first).
    /// When <paramref name="query"/> is null or whitespace, returns all items in original order.
    /// </summary>
    public static List<T> MatchAndSort<T>(
        string query,
        IEnumerable<T> items,
        Func<T, string> nameSelector)
    {
        if (string.IsNullOrWhiteSpace(query))
            return items.ToList();

        var scored = new List<(T Item, string SortKey)>();

        foreach (var item in items)
        {
            var name = nameSelector(item);
            if (name == null)
                continue;

            int score = CalculateScore(query, name);
            if (score < 0)
                continue;

            // Sort key: score (zero-padded, 2 digits) + length (zero-padded, 5 digits) + name
            // Score 0 items sort before score 1 items, etc.
            // Within the same score, shorter names come first (typical LSP convention).
            var sortKey = $"{score:D2}_{name.Length:D5}_{name}";
            scored.Add((item, sortKey));
        }

        // Stable sort by the composite key
        scored.Sort((a, b) => string.CompareOrdinal(a.SortKey, b.SortKey));

        return scored.Select(s => s.Item).ToList();
    }

    // ─── Scoring ────────────────────────────────────────────────────────

    /// <summary>
    /// Calculate a fuzzy match score for a single name.
    /// Returns -1 if the query doesn't match the name at all.
    /// </summary>
    private static int CalculateScore(string query, string name)
    {
        // 0 — Exact match (case-sensitive)
        if (string.Equals(query, name, StringComparison.Ordinal))
            return 0;

        // 1 — Exact match (case-insensitive)
        if (string.Equals(query, name, StringComparison.OrdinalIgnoreCase))
            return 1;

        // 2 — Prefix match (case-sensitive)
        if (name.StartsWith(query, StringComparison.Ordinal))
            return 2;

        // 3 — Prefix match (case-insensitive)
        if (name.StartsWith(query, StringComparison.OrdinalIgnoreCase))
            return 3;

        // 4 — CamelCase match (query chars match uppercase letters in name)
        // e.g., "gmp" matches "GetMaterialParameter" (G, M, P)
        if (IsCamelMatch(query, name))
            return 4;

        // 5+ — Subsequence match
        // Score = 5 + position of first matched character in name
        // e.g., "mtrl" in "GetMaterialParameter": first match at index 3 → score 8
        int firstMatchPos = SubsequenceMatchPosition(query, name);
        if (firstMatchPos >= 0)
            return 5 + firstMatchPos;

        // No match
        return -1;
    }

    // ─── CamelCase matching ─────────────────────────────────────────────

    /// <summary>
    /// Check if <paramref name="query"/> is a camel-case abbreviation of <paramref name="name"/>.
    /// Every character in query must match an uppercase letter in name, in order.
    /// The match is case-insensitive for the query characters.
    /// </summary>
    /// <example>
    /// "gmp" matches "GetMaterialParameter"  (G→g, M→m, P→p)
    /// "GM"  matches "GetMaterial"           (G→G, M→M)
    /// "gt"  does NOT match "GetMaterial"    (t doesn't match any uppercase)
    /// </example>
    private static bool IsCamelMatch(string query, string name)
    {
        if (query.Length == 0 || query.Length > name.Length)
            return false;

        int qi = 0;
        for (int ni = 0; ni < name.Length && qi < query.Length; ni++)
        {
            if (char.IsUpper(name[ni]) &&
                char.ToUpperInvariant(query[qi]) == name[ni])
            {
                qi++;
            }
        }

        return qi == query.Length;
    }

    // ─── Subsequence matching ───────────────────────────────────────────

    /// <summary>
    /// Check if all characters of <paramref name="query"/> appear in <paramref name="name"/>
    /// in order (not necessarily contiguous). Returns the index in name of the first
    /// matched character, or -1 if it's not a subsequence.
    /// The match is case-insensitive.
    /// </summary>
    /// <example>
    /// "mtrl" in "GetMaterialParameter": matches 'm'→'t'→'r'→'l' starting at index 3 → returns 3
    /// "xyz" in "abc": no match → returns -1
    /// </example>
    private static int SubsequenceMatchPosition(string query, string name)
    {
        if (query.Length == 0)
            return 0;

        int qi = 0;
        int firstMatch = -1;

        for (int ni = 0; ni < name.Length && qi < query.Length; ni++)
        {
            if (char.ToUpperInvariant(query[qi]) == char.ToUpperInvariant(name[ni]))
            {
                if (firstMatch < 0)
                    firstMatch = ni;
                qi++;
            }
        }

        return qi == query.Length ? firstMatch : -1;
    }
}