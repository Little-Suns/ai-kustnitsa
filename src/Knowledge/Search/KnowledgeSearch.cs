using System.Text.RegularExpressions;
using Knowledge.Indexing;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Knowledge.Search;

public sealed record SearchKbRequest(string? Query, int? Limit);

public sealed record SearchKbHit(string Url, string Title, string Heading, string Text, double Score);

/// <summary>Mode: "hybrid" (vector + full text, RRF) or "fulltext" (no model, no embeddings, or the model failed).</summary>
public sealed record SearchKbResponse(string Query, string Mode, IReadOnlyList<SearchKbHit> Results);

/// <summary>
/// Hybrid search over <c>knowledge.chunks</c>: full text (russian, falling back to simple when the query has only
/// stop words) and pgvector cosine distance, fused with Reciprocal Rank Fusion. Without embeddings — full text only.
/// </summary>
public sealed partial class KnowledgeSearch(
    ChunkStore store,
    EmbeddingSource embeddings,
    IOptions<KnowledgeOptions> options,
    ILogger<KnowledgeSearch> logger)
{
    private const int MaxQueryTerms = 32;

    public async Task<SearchKbResponse> SearchAsync(string query, int? limit, CancellationToken ct)
    {
        var o = options.Value;
        var take = Math.Clamp(limit ?? o.SearchDefaultLimit, 1, o.SearchMaxLimit);
        var candidates = Math.Max(take, o.SearchCandidates);

        await using var connection = await store.DataSource.OpenConnectionAsync(ct);

        var fullText = await FullTextAsync(connection, query, candidates, ct);
        var vector = await VectorAsync(connection, query, candidates, ct);

        var byId = fullText.Concat(vector ?? []).DistinctBy(c => c.Id).ToDictionary(c => c.Id);
        var rankings = new List<IReadOnlyList<long>> { fullText.Select(c => c.Id).ToList() };
        if (vector is not null)
        {
            rankings.Add(vector.Select(c => c.Id).ToList());
        }

        var hits = Rrf.Fuse(rankings, o.RrfK)
            .Take(take)
            .Select(r =>
            {
                var c = byId[r.Key];
                return new SearchKbHit(c.Url, c.Title, c.HeadingPath, c.Text, Math.Round(r.Score, 5));
            })
            .ToList();

        return new SearchKbResponse(query, vector is null ? "fulltext" : "hybrid", hits);
    }

    /// <summary>
    /// Words of the query joined with OR: natural questions ("можно ли купить физлицу") would never match with AND.
    /// Ranking (ts_rank_cd normalised by length) still prefers fragments that match more words.
    /// </summary>
    internal static string? OrQuery(string query)
    {
        var terms = Word().Matches(query.ToLowerInvariant().Replace('ё', 'е'))
            .Select(m => m.Value)
            .SelectMany(Expand)
            .Distinct()
            .Take(MaxQueryTerms)
            .ToList();
        return terms.Count == 0 ? null : string.Join(" | ", terms);
    }

    // Colloquial words that the stemmer cannot connect with the wording of the sites
    // ("физлицу" vs "физическое лицо", "купить" vs "приобретаете"). Prefix → tsquery terms added next to the word;
    // multi-word terms are phrases, so "лицо" alone does not match every "юридическое лицо".
    private static readonly (string Prefix, string[] Terms)[] Expansions =
    [
        ("физлиц", ["(физическое <-> лицо)"]),
        ("юрлиц", ["(юридическое <-> лицо)"]),
        ("ип", ["(индивидуальный <-> предприниматель)"]),
        ("купит", ["приобретать"]),
        ("купл", ["приобретать"]),
    ];

    private static IEnumerable<string> Expand(string word)
    {
        yield return word;
        foreach (var (prefix, terms) in Expansions)
        {
            if (prefix.Length <= 2 ? word == prefix : word.StartsWith(prefix, StringComparison.Ordinal))
            {
                foreach (var term in terms)
                {
                    yield return term;
                }
            }
        }
    }

    private async Task<List<StoredChunk>> FullTextAsync(NpgsqlConnection connection, string query, int limit, CancellationToken ct)
    {
        var tsQuery = OrQuery(query);
        if (tsQuery is null)
        {
            return [];
        }

        // ts_rank (term frequency with A/B/D weights) ranked the target pages better than ts_rank_cd on the
        // reference questions; the source boost lifts customer-facing pages over vendor/merchant documentation.
        await using var cmd = new NpgsqlCommand("""
            WITH q AS (
                SELECT CASE WHEN numnode(to_tsquery('russian', @q)) > 0
                            THEN to_tsquery('russian', @q)
                            ELSE to_tsquery('simple', @q) END AS q
            )
            SELECT c.id, c.url, c.title, c.heading_path, c.text
            FROM knowledge.chunks c, q
            WHERE c.tsv @@ q.q
            ORDER BY ts_rank(c.tsv, q.q) * coalesce(
                (SELECT max(b.factor) FROM unnest(@prefixes, @factors) AS b(prefix, factor) WHERE starts_with(regexp_replace(c.url, '^https?://', ''), b.prefix)),
                1) DESC, c.id
            LIMIT @limit
            """, connection);
        var boosts = options.Value.SourceBoosts;
        cmd.Parameters.AddWithValue("q", tsQuery);
        cmd.Parameters.AddWithValue("prefixes", boosts.Keys.ToArray());
        cmd.Parameters.AddWithValue("factors", boosts.Values.Select(v => (float)v).ToArray());
        cmd.Parameters.AddWithValue("limit", limit);
        return await ChunkStore.ReadChunksAsync(cmd, ct);
    }

    // Null means "no vector ranking": model not configured, no embedding column of the configured size, or a failure.
    private async Task<List<StoredChunk>?> VectorAsync(NpgsqlConnection connection, string query, int limit, CancellationToken ct)
    {
        var generator = embeddings.Generator;
        if (generator is null)
        {
            return null;
        }

        try
        {
            if (await ChunkStore.GetEmbeddingDimensionsAsync(connection, ct) != embeddings.Dimensions)
            {
                return null;
            }

            // Own budget: a slow or retrying model must not hold the agent's turn; full text answers instead.
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromMilliseconds(Math.Max(1, options.Value.SearchEmbeddingTimeoutMs)));
            var embedding = await generator.GenerateAsync([query], cancellationToken: timeout.Token);
            await using var cmd = new NpgsqlCommand("""
                SELECT id, url, title, heading_path, text
                FROM knowledge.chunks
                WHERE embedding IS NOT NULL
                ORDER BY embedding <=> @v::vector, id
                LIMIT @limit
                """, connection);
            cmd.Parameters.AddWithValue("v", ChunkStore.VectorLiteral(embedding[0].Vector));
            cmd.Parameters.AddWithValue("limit", limit);
            var result = await ChunkStore.ReadChunksAsync(cmd, ct);
            return result.Count == 0 ? null : result;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Vector search failed, falling back to full text");
            return null;
        }
    }

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex Word();
}
