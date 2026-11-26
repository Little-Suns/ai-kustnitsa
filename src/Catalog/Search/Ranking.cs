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

// How well the query names a card: an extra ranking for RRF, so a named product beats a merely similar one, and the
// signal that lifts the "unavailable" penalty (a card the client names exactly is shown first even without a price).
// Phrase — the card name occurs in the query as whole words, or the whole query occurs in the name.
// Coverage — share of query words found in the name or vendor (1 each) or only in the variant names (½ each);
// numbers weigh a quarter, stop words nothing, and in Rank a word weighs more the fewer candidates have it in the name.
// NameCoverage — share of the card name's own words the query mentions.
// Words match by equality or a shared prefix (morphology: "рабочую" ~ "рабочая").
// Coverage replaced the former "vendor word in the query" rule: vendors like "Linux Center", "Security Force",
// "Postgres Professional" carry generic words and pulled their whole catalog up for "Astra Linux", "Kaspersky Endpoint
// Security", "ScanImager Professional" (T-512).
// IsExact — the query names this card: the card name is in the query, or every word of a 2+ word query (numbers
// aside) is in the card, at least half of them in the name or vendor.
public readonly record struct NameMatch(bool Phrase, double Coverage, double NameCoverage, bool IsExact)
{
    // Ranking key: a phrase match first, then by how much of the query is in the card and of the card name in the query.
    public double Rank => (Phrase ? 1 : 0) + Coverage + NameCoverage;
}

public static partial class ExactMatch
{
    public const int MinNameLength = 4;
    public const int MinPrefixLength = 4;
    public const double NumberWeight = 0.25;
    public const double VariantWeight = 0.5;

    // weights: query word -> weight (see Rank: words rare among the candidates weigh more); absent words weigh 1.
    public static NameMatch Score(
        string query, string name, string? vendor, string? nameTerms = null, IReadOnlyDictionary<string, double>? weights = null)
    {
        var q = Normalize(query);
        var n = Normalize(name);
        var nameInQuery = n.Length >= MinNameLength && ContainsWords(q, n);
        var phrase = nameInQuery || (n.Length >= MinNameLength && q.Length >= MinNameLength && ContainsWords(n, q));

        var queryWords = QueryWords(q);
        if (queryWords.Count == 0)
        {
            return new NameMatch(phrase, 0, 0, nameInQuery);
        }

        var nameWords = NameWords(n, vendor);
        var variantWords = nameTerms is null ? [] : Words(Normalize(nameTerms)).ToList();

        double total = 0, found = 0;
        var contentWords = 0;
        var contentInName = 0;
        var contentInCard = 0;
        foreach (var word in queryWords)
        {
            var isNumber = word.All(char.IsDigit);
            var weight = (isNumber ? NumberWeight : 1.0) * (weights?.GetValueOrDefault(word, 1.0) ?? 1.0);
            total += weight;
            var inName = nameWords.Any(w => WordsMatch(word, w));
            var inVariants = !inName && variantWords.Any(w => WordsMatch(word, w));
            if (inName)
            {
                found += weight;
            }
            else if (inVariants)
            {
                found += weight * VariantWeight;
            }

            if (!isNumber)
            {
                contentWords++;
                contentInName += inName ? 1 : 0;
                contentInCard += inName || inVariants ? 1 : 0;
            }
        }

        // Share of the card name's words (numbers and stop words aside) that the query mentions: "цена за 1 аренду"
        // shares one word of three with "мойофис сколько стоит цена", "МойОфис Стандартный" one of two.
        var ownWords = Words(n).Where(w => !StopWords.Contains(w) && !w.All(char.IsDigit)).Distinct(StringComparer.Ordinal).ToList();
        var nameCoverage = ownWords.Count == 0 ? 0 : (double)ownWords.Count(w => queryWords.Any(qw => WordsMatch(qw, w))) / ownWords.Count;

        // Exact: the name is in the query, or every word of a 2+ word query is in the card — at least half of them in the
        // name or vendor, the rest in variant names ("vMix Pro": "Pro" is an edition of the "VMIX" card).
        var exact = nameInQuery || (contentWords >= 2 && contentInCard == contentWords && contentInName * 2 >= contentWords);
        return new NameMatch(phrase, total == 0 ? 0 : found / total, nameCoverage, exact);
    }

    // Keys with a positive match, best first; candidates keep their order (full-text rank) within an equal match.
    // Coverage weighs a query word by how rare it is in the names of the candidates: in "vMix Pro" the word "pro" is in
    // a dozen names (GIGASET N870 IP PRO, Ubiquiti G5 Pro), "vmix" only in the vMix cards.
    public static IReadOnlyList<string> Rank(string query, IEnumerable<(string Key, string Name, string? Vendor, string? NameTerms)> candidates)
    {
        var list = candidates.ToList();
        var weights = CandidateWeights(query, list.Select(c => (c.Name, c.Vendor)));
        return list
            .Select((c, i) => (c.Key, Match: Score(query, c.Name, c.Vendor, c.NameTerms, weights), Index: i))
            .Where(x => x.Match.Rank > 0)
            .OrderByDescending(x => x.Match.Rank)
            .ThenBy(x => x.Index)
            .Select(x => x.Key)
            .ToList();
    }

    // idf of each query word over the candidates' names and vendors: ln(1 + (N + 1) / (n + 1)).
    public static IReadOnlyDictionary<string, double> CandidateWeights(string query, IEnumerable<(string Name, string? Vendor)> candidates)
    {
        var names = candidates.Select(c => NameWords(Normalize(c.Name), c.Vendor)).ToList();
        return QueryWords(Normalize(query)).ToDictionary(
            w => w,
            w => Math.Log(1 + (names.Count + 1.0) / (names.Count(n => n.Any(x => WordsMatch(w, x))) + 1.0)),
            StringComparer.Ordinal);
    }

    private static List<string> QueryWords(string normalized) =>
        Words(normalized).Where(w => !StopWords.Contains(w)).Distinct(StringComparer.Ordinal).ToList();

    private static List<string> NameWords(string normalizedName, string? vendor) =>
        Words(normalizedName).Concat(vendor is null ? [] : Words(Normalize(vendor)).Where(w => !VendorNoise.Contains(w))).ToList();

    // Equal words, or a shared prefix of 4+ letters that leaves at most two letters of the shorter word
    // (endings: "станцию" ~ "станция", "сервер" ~ "серверная"). Numbers and short words match only whole.
    public static bool WordsMatch(string queryWord, string nameWord)
    {
        if (string.Equals(queryWord, nameWord, StringComparison.Ordinal))
        {
            return true;
        }

        var shorter = Math.Min(queryWord.Length, nameWord.Length);
        if (shorter < MinPrefixLength || queryWord.Any(char.IsDigit) || nameWord.Any(char.IsDigit))
        {
            return false;
        }

        var common = 0;
        while (common < shorter && queryWord[common] == nameWord[common])
        {
            common++;
        }

        return common >= MinPrefixLength && common >= shorter - 2;
    }

    private static readonly HashSet<string> StopWords = new(StringComparer.Ordinal)
    {
        "и", "в", "во", "на", "для", "с", "со", "по", "от", "до", "к", "о", "об", "за", "из", "или", "а", "не",
        "the", "for", "and", "of",
    };

    private static readonly HashSet<string> VendorNoise = new(StringComparer.Ordinal)
    {
        "ltd", "inc", "corp", "corporation", "company", "gmbh", "group", "software", "systems", "technologies", "limited",
        "ооо", "ао", "пао", "зао", "группа", "компания", "компаний", "лаборатория",
    };

    private static string Normalize(string text) => string.Join(' ', Words(text.ToLowerInvariant().Replace('ё', 'е')));

    private static IEnumerable<string> Words(string text) => WordRegex().Matches(text).Select(m => m.Value);

    private static bool ContainsWords(string haystack, string needle) =>
        needle.Length > 0 && $" {haystack} ".Contains($" {needle} ", StringComparison.Ordinal);

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex WordRegex();
}
