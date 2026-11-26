using System.Text.RegularExpressions;

namespace Catalog.Search;

// Reciprocal Rank Fusion: score(d) = sum over rankings of 1 / (k + rank), rank is 1-based.
// Rankings are ordered lists of keys, best first; a key absent from a ranking gets nothing from it.
public static class Rrf
{
    public const int DefaultK = 60;

    public static IReadOnlyList<(string Key, double Score)> Fuse(IEnumerable<IReadOnlyList<string>> rankings, int k = DefaultK)
    {
        var scores = new Dictionary<string, double>(StringComparer.Ordinal);
        var firstSeen = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var ranking in rankings)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < ranking.Count; i++)
            {
                var key = ranking[i];
                if (!seen.Add(key))
                {
                    continue;
                }

                scores[key] = scores.GetValueOrDefault(key) + 1.0 / (k + i + 1);
                firstSeen.TryAdd(key, firstSeen.Count);
            }
        }

        // Ties keep the order of first appearance (full-text first): deterministic results.
        return scores
            .OrderByDescending(kv => kv.Value)
            .ThenBy(kv => firstSeen[kv.Key])
            .Select(kv => (kv.Key, kv.Value))
            .ToList();
    }
}

// Exact mention of a product name or vendor in the query ("нужен MDaemon Standard" names the product "MDaemon"):
// an extra ranking for RRF, so a named product beats a merely similar one.
public static partial class ExactMatch
{
    public const int MinNameLength = 4;
    public const int MinVendorWordLength = 4;

    // 2 — the card name occurs in the query as whole words, or the whole query occurs in the name;
    // 1 — a significant word of the vendor occurs in the query; 0 — neither.
    public static int Score(string query, string name, string? vendor)
    {
        var q = Normalize(query);
        var n = Normalize(name);
        if (n.Length >= MinNameLength && (ContainsWords(q, n) || (q.Length >= MinNameLength && ContainsWords(n, q))))
        {
            return 2;
        }

        if (vendor is not null)
        {
            var queryWords = Words(q).ToHashSet(StringComparer.Ordinal);
            if (Words(Normalize(vendor)).Any(w => w.Length >= MinVendorWordLength && !VendorNoise.Contains(w) && queryWords.Contains(w)))
            {
                return 1;
            }
        }

        return 0;
    }

    // Keys with a positive score, best first; candidates keep their order (full-text rank) within a score.
    public static IReadOnlyList<string> Rank(string query, IEnumerable<(string Key, string Name, string? Vendor)> candidates) =>
        candidates
            .Select((c, i) => (c.Key, Score: Score(query, c.Name, c.Vendor), Index: i))
            .Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.Index)
            .Select(x => x.Key)
            .ToList();

    private static readonly HashSet<string> VendorNoise = new(StringComparer.Ordinal)
    {
        "ltd", "inc", "corp", "corporation", "company", "gmbh", "group", "software", "systems", "technologies", "limited",
        "группа", "компания", "лаборатория",
    };

    private static string Normalize(string text) => string.Join(' ', Words(text.ToLowerInvariant().Replace('ё', 'е')));

    private static IEnumerable<string> Words(string text) => WordRegex().Matches(text).Select(m => m.Value);

    private static bool ContainsWords(string haystack, string needle) =>
        needle.Length > 0 && $" {haystack} ".Contains($" {needle} ", StringComparison.Ordinal);

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex WordRegex();
}
