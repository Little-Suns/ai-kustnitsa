namespace Knowledge.Search;

/// <summary>Reciprocal Rank Fusion: score(d) = Σ over rankings of 1 / (k + rank(d)), rank starting at 1.</summary>
public static class Rrf
{
    public static IReadOnlyList<(TKey Key, double Score)> Fuse<TKey>(IEnumerable<IReadOnlyList<TKey>> rankings, int k = 60)
        where TKey : notnull
    {
        var scores = new Dictionary<TKey, double>();
        var firstSeen = new Dictionary<TKey, int>();
        var order = 0;

        foreach (var ranking in rankings)
        {
            for (var i = 0; i < ranking.Count; i++)
            {
                var key = ranking[i];
                scores[key] = scores.GetValueOrDefault(key) + 1.0 / (k + i + 1);
                firstSeen.TryAdd(key, order++);
            }
        }

        // Ties (e.g. #1 in one list vs #1 in the other) keep the order of the first ranking (full text).
        return scores
            .OrderByDescending(s => s.Value)
            .ThenBy(s => firstSeen[s.Key])
            .Select(s => (s.Key, s.Value))
            .ToList();
    }
}
