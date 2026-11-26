using Catalog.Data;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using Npgsql;
using NpgsqlTypes;
using Pgvector;

namespace Catalog.Search;

// Hybrid search over product cards: full-text (russian + simple, IDF-weighted) and pgvector cosine,
// fused with RRF together with an "exact name / vendor mention" ranking. Filters apply to every ranking.
public sealed class ProductSearchService(
    SearchDataSource db,
    GroupEmbeddingIndex embeddings,
    IOptions<ProductSearchOptions> options,
    ILogger<ProductSearchService> logger)
{
    public const string ModeHybrid = "hybrid";
    public const string ModeFullText = "fulltext";

    private const string Groups = CatalogDbContext.Schema + ".product_groups";

    // Russian stems at least this long are matched as prefixes.
    private const int MinPrefixLength = 4;

    // Weight of a bare number in the query relative to a word.
    private const string NumberWeight = "0.25";

    // An article-like word (letters and digits, 8+ chars: "kl4863rapfs") also matches codes that differ in the last
    // 3 characters: vendors encode the license band and term there (Kaspersky KL4863RA + "PFS"/"KDQ"), so a code
    // of another band still finds the product line.
    private const int MinArticleLength = 8;
    private const int ArticleSuffixLength = 3;

    public async Task<SearchProductsResponse> SearchAsync(SearchQuery query, CancellationToken ct)
    {
        var o = options.Value;
        var vector = await EmbedQueryAsync(query.Text, ct);

        await using var conn = await db.OpenAsync(ct);
        var fullText = await FullTextAsync(conn, query, o.CandidateLimit, ct);
        var category = await CategoryAsync(conn, query, o.CandidateLimit, ct);
        List<string> semantic = [];
        if (vector is not null)
        {
            try
            {
                semantic = await VectorAsync(conn, query, vector, o.CandidateLimit, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Vector search failed, search_products falls back to full-text");
                vector = null;
            }
        }

        var exact = ExactMatch.Rank(query.Text, fullText);
        var nameTerms = fullText.ToDictionary(c => c.Key, c => c.NameTerms, StringComparer.Ordinal);
        var rankings = new List<IReadOnlyList<string>> { fullText.Select(c => c.Key).ToList(), exact, category };
        if (vector is not null)
        {
            rankings.Add(semantic);
        }

        var fused = Rrf.Fuse(rankings, o.RrfK);
        var keys = fused.Select(f => f.Key).ToList();
        var cards = await LoadCardsAsync(conn, keys, ct);

        // A card without a price yields to an equally relevant sellable one, but not when the query names it exactly
        // ("Microsoft Power BI" is the Power BI card even though only a manager can price it).
        bool EscapesPenalty(SearchProductHit card) =>
            card.Available || ExactMatch.Score(query.Text, card.Name, card.Vendor, nameTerms.GetValueOrDefault(card.GroupId)).IsExact;

        var top = fused
            .Where(f => cards.ContainsKey(f.Key))
            .Select(f => (Card: cards[f.Key], Score: EscapesPenalty(cards[f.Key]) ? f.Score : f.Score * o.UnavailablePenalty))
            .OrderByDescending(x => x.Score)
            .Take(query.Limit)
            .Select(x => x.Card)
            .ToList();

        return new SearchProductsResponse(vector is null ? ModeFullText : ModeHybrid, top);
    }

    private async Task<Vector?> EmbedQueryAsync(string text, CancellationToken ct)
    {
        if (!embeddings.CanSearch)
        {
            return null;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, options.Value.QueryEmbeddingTimeoutSeconds)));
        try
        {
            var embedding = await embeddings.Generator.GenerateAsync([text], cancellationToken: timeout.Token);
            return new Vector(embedding[0].Vector);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Query embedding failed, search_products falls back to full-text");
            return null;
        }
    }

    // OR over query words. A word matches its russian stem as a prefix ("почту" -> 'почт:*' also finds "почтовый",
    // the snowball stems differ) or its exact token (simple: article numbers, versions, Latin names).
    // Score = sum over matched words of weight * idf * ts_rank (name/vendor A, variant name words B, search_text C/D),
    // so rare words ("mdaemon") outweigh frequent ones ("standard"); bare numbers ("50 сотрудников") weigh a quarter —
    // they mostly hit model numbers of electronics. Russian stop words ("и", "на") are dropped.
    private static async Task<List<(string Key, string Name, string? Vendor, string? NameTerms)>> FullTextAsync(
        NpgsqlConnection conn, SearchQuery query, int limit, CancellationToken ct)
    {
        if (query.Words.Count == 0)
        {
            return [];
        }

        var (filter, parameters) = query.Filters.ToSql();
        await using var cmd = new NpgsqlCommand(
            $"""
             WITH words AS (
                 SELECT w,
                        (SELECT string_agg(quote_literal(l) || CASE WHEN length(l) >= {MinPrefixLength} THEN ':*' ELSE '' END, ' & ')
                         FROM unnest(tsvector_to_array(to_tsvector('russian', w))) l) AS ru,
                        CASE WHEN length(w) >= {MinArticleLength} AND w ~ '^[a-z0-9]+$' AND w ~ '[a-z]' AND w ~ '[0-9]'
                             THEN plainto_tsquery('simple', w) || to_tsquery('simple', quote_literal(left(w, -{ArticleSuffixLength})) || ':*')
                             ELSE plainto_tsquery('simple', w)
                        END AS sp
                 FROM unnest(@words) AS w
             ), terms AS (
                 SELECT DISTINCT to_tsquery('simple', ru) || sp AS q,
                        CASE WHEN w ~ '^[0-9]+$' THEN {NumberWeight} ELSE 1.0 END AS weight
                 FROM words WHERE ru IS NOT NULL
             ), total AS (
                 SELECT count(*)::float8 AS n FROM {Groups}
             ), weighted AS (
                 SELECT t.q, t.weight * ln(1 + (total.n - df.n + 0.5) / (df.n + 0.5)) AS idf
                 FROM terms t
                 CROSS JOIN total
                 CROSS JOIN LATERAL (SELECT count(*)::float8 AS n FROM {Groups} g WHERE g.search_fts @@ t.q) df
                 WHERE df.n > 0
             )
             SELECT g.key, g.name, g.vendor, g.name_terms, sum(w.idf * ts_rank(g.search_fts, w.q, 1)) AS score
             FROM {Groups} g
             JOIN weighted w ON g.search_fts @@ w.q
             WHERE {filter}
             GROUP BY g.key, g.name, g.vendor, g.name_terms
             ORDER BY score DESC, g.key
             LIMIT @limit
             """, conn);
        cmd.Parameters.Add(new NpgsqlParameter("words", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = query.Words.ToArray() });
        cmd.Parameters.Add(new NpgsqlParameter("limit", NpgsqlDbType.Integer) { Value = limit });
        cmd.Parameters.AddRange(parameters.ToArray());

        var result = new List<(string, string, string?, string?)>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            result.Add((r.GetString(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3)));
        }

        return result;
    }

    // Cards whose category names the thing asked for ("антивирус" -> "Антивирусы для организаций", "операционная
    // система" -> "Российские операционные системы"): full-text ranks such cards low when the words are only in the
    // category (weight C) and other cards have them in the name. Score = query words found in the leaf category (2)
    // or higher up the path (1); ties go to cards with more variants (flagship products of a vendor have the most).
    // Only for "российский аналог" (is_russian = true, ~800 software cards): over the whole catalog the variant-count
    // tie-break lets software outrank hardware ("ноутбук для офиса" -> office suites), see T-510.
    private static async Task<List<string>> CategoryAsync(NpgsqlConnection conn, SearchQuery query, int limit, CancellationToken ct)
    {
        if (query.Words.Count == 0 || query.Filters.IsRussian != true)
        {
            return [];
        }

        var (filter, parameters) = query.Filters.ToSql();
        await using var cmd = new NpgsqlCommand(
            $"""
             WITH terms AS (
                 SELECT DISTINCT to_tsquery('simple', ru) AS q
                 FROM (SELECT (SELECT string_agg(quote_literal(l) || CASE WHEN length(l) >= {MinPrefixLength} THEN ':*' ELSE '' END, ' & ')
                               FROM unnest(tsvector_to_array(to_tsvector('russian', w))) l) AS ru
                       FROM unnest(@words) AS w
                       WHERE w !~ '^[0-9]+$') words
                 WHERE ru IS NOT NULL
             )
             SELECT g.key
             FROM {Groups} g
             JOIN terms t ON to_tsvector('russian', g.category_path) @@ t.q
             WHERE g.category_path IS NOT NULL AND {filter}
             GROUP BY g.key, g.offer_count
             ORDER BY sum(CASE WHEN to_tsvector('russian', substring(g.category_path FROM '[^/]*$')) @@ t.q THEN 2 ELSE 1 END) DESC,
                      g.offer_count DESC, g.key
             LIMIT @limit
             """, conn);
        cmd.Parameters.Add(new NpgsqlParameter("words", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = query.Words.ToArray() });
        cmd.Parameters.Add(new NpgsqlParameter("limit", NpgsqlDbType.Integer) { Value = limit });
        cmd.Parameters.AddRange(parameters.ToArray());

        var result = new List<string>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            result.Add(r.GetString(0));
        }

        return result;
    }

    // Cosine distance over HNSW; iterative scan keeps returning rows when filters reject the nearest ones (pgvector 0.8+).
    // JIT off: compiling costs more (~80 ms) than this query runs.
    private static async Task<List<string>> VectorAsync(NpgsqlConnection conn, SearchQuery query, Vector vector, int limit, CancellationToken ct)
    {
        var (filter, parameters) = query.Filters.ToSql();
        await using var tx = await conn.BeginTransactionAsync(ct);
        await using (var set = new NpgsqlCommand(
            "SET LOCAL hnsw.ef_search = 100; SET LOCAL hnsw.iterative_scan = strict_order; SET LOCAL jit = off", conn, tx))
        {
            await set.ExecuteNonQueryAsync(ct);
        }

        await using var cmd = new NpgsqlCommand(
            $"""
             SELECT g.key
             FROM {GroupEmbeddingIndex.Table} e
             JOIN {Groups} g ON g.key = e.key
             WHERE {filter}
             ORDER BY e.embedding <=> @vector
             LIMIT @limit
             """, conn, tx);
        cmd.Parameters.Add(new NpgsqlParameter { ParameterName = "vector", Value = vector });
        cmd.Parameters.Add(new NpgsqlParameter("limit", NpgsqlDbType.Integer) { Value = limit });
        cmd.Parameters.AddRange(parameters.ToArray());

        var result = new List<string>();
        await using (var r = await cmd.ExecuteReaderAsync(ct))
        {
            while (await r.ReadAsync(ct))
            {
                result.Add(r.GetString(0));
            }
        }

        await tx.CommitAsync(ct);
        return result;
    }

    private static async Task<Dictionary<string, SearchProductHit>> LoadCardsAsync(NpgsqlConnection conn, List<string> keys, CancellationToken ct)
    {
        var cards = new Dictionary<string, SearchProductHit>(StringComparer.Ordinal);
        if (keys.Count == 0)
        {
            return cards;
        }

        await using var cmd = new NpgsqlCommand(
            $"""
             SELECT key, name, vendor, category_path, description, price_min, price_max, available, in_ru_registry,
                    varying_params::text, url, is_russian, russian_sources
             FROM {Groups}
             WHERE key = ANY(@keys)
             """, conn);
        cmd.Parameters.Add(new NpgsqlParameter("keys", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = keys.ToArray() });
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var key = r.GetString(0);
            cards[key] = new SearchProductHit(
                GroupId: key,
                Name: r.GetString(1),
                Vendor: r.IsDBNull(2) ? null : r.GetString(2),
                Short: HitFormatter.Short(r.IsDBNull(3) ? null : r.GetString(3), r.IsDBNull(4) ? null : r.GetString(4)),
                PriceMin: HitFormatter.Price(r.IsDBNull(5) ? null : r.GetDecimal(5)),
                PriceMax: HitFormatter.Price(r.IsDBNull(6) ? null : r.GetDecimal(6)),
                Available: r.GetBoolean(7),
                InRuRegistry: r.GetBoolean(8),
                IsRussian: r.GetBoolean(11),
                RussianSources: r.GetFieldValue<string[]>(12) is { Length: > 0 } sources ? sources : null,
                VaryingParams: HitFormatter.Varying(r.GetString(9)),
                Url: r.IsDBNull(10) ? null : r.GetString(10));
        }

        return cards;
    }
}
