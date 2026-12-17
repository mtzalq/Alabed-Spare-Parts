namespace Alabed.Domain.Common;

/// <summary>
/// In-memory tolerant Arabic search index (SAL-19): entries are normalized once; a query
/// matches an entry when every normalized query token appears inside the normalized entry.
/// Ranking: entries where a token matches at a word start first, then by earliest match
/// position, then insertion order. Instant while typing, no search button.
/// </summary>
public sealed class ArabicSearchIndex
{
    private readonly List<Entry> _entries = [];

    private sealed record Entry(string Original, string Normalized, int Order);

    public ArabicSearchIndex(IEnumerable<string> items)
    {
        var order = 0;
        foreach (var item in items)
        {
            if (string.IsNullOrWhiteSpace(item))
                continue;
            _entries.Add(new Entry(item, ArabicNormalizer.Normalize(item), order++));
        }
    }

    public int Count => _entries.Count;

    public IReadOnlyList<string> Search(string query, int take = 50)
    {
        var tokens = ArabicNormalizer.Normalize(query)
            .Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0)
            return [];

        return _entries
            .Where(e => Matches(e.Normalized, tokens))
            .OrderBy(e => Rank(e.Normalized, tokens))
            .ThenBy(e => e.Order)
            .Take(take)
            .Select(e => e.Original)
            .ToList();
    }

    private static bool Matches(string normalized, string[] tokens) =>
        tokens.All(t => normalized.Contains(t, StringComparison.Ordinal));

    private static int Rank(string normalized, string[] tokens)
    {
        // Word-start matches rank above mid-word matches; then earliest position wins.
        var rank = 0;
        foreach (var t in tokens)
        {
            var at = normalized.IndexOf(t, StringComparison.Ordinal);
            if (at > 0 && normalized[at - 1] != ' ')
                rank += 10_000;
            rank += at;
        }
        return rank;
    }
}
