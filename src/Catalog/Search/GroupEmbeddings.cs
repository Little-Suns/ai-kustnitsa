using System.Diagnostics;
using Catalog.Data;
using Catalog.Feed;
using Llm;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using Npgsql;
using NpgsqlTypes;
using Pgvector;
using Pgvector.Npgsql;

namespace Catalog.Search;

// Npgsql data source of the catalog with the pgvector type mapping (the feed importer uses plain connections).
// Built lazily: services start without a connection string (smoke tests).
public sealed class SearchDataSource(IConfiguration configuration) : IAsyncDisposable
{
    private readonly Lazy<NpgsqlDataSource> _dataSource = new(() =>
    {
        var cs = configuration.GetConnectionString(DatabaseExtensions.ConnectionName)
            ?? throw new InvalidOperationException($"ConnectionStrings:{DatabaseExtensions.ConnectionName} is not configured");
        var builder = new NpgsqlDataSourceBuilder(cs);
        builder.UseVector();
        return builder.Build();
    });

    public ValueTask<NpgsqlConnection> OpenAsync(CancellationToken ct) => _dataSource.Value.OpenConnectionAsync(ct);

    public async ValueTask DisposeAsync()
    {
        if (_dataSource.IsValueCreated)
        {
            await _dataSource.Value.DisposeAsync();
        }
    }
}

public sealed record EmbeddingIndexResult(bool Enabled, string? Reason, int Indexed, int Removed, int Total, double ElapsedSeconds);

// Embeddings of card search_text in catalog.group_embeddings(key, text_hash, embedding vector(N)).
//
// A separate table, not a column of product_groups: the feed import deletes and re-copies all cards, while embeddings
// must survive it — only cards whose md5(model:dimensions:search_text) changed are re-embedded.
// Created here, not by an EF migration: N is Llm:EmbeddingDimensions, known only at runtime. A table of another
// size is dropped and rebuilt (vectors of another model or size are useless anyway).
public sealed class GroupEmbeddingIndex(
    SearchDataSource db,
    IServiceProvider services,
    IOptions<LlmOptions> llmOptions,
    IOptions<ProductSearchOptions> searchOptions,
    ILogger<GroupEmbeddingIndex> logger)
{
    public const string Table = CatalogDbContext.Schema + ".group_embeddings";
    private const string Groups = CatalogDbContext.Schema + ".product_groups";

    // pgvector HNSW supports vector columns of up to 2000 dimensions; larger ones are searched exactly (12.5k rows).
    public const int MaxHnswDimensions = 2000;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile bool _tableReady;
    private volatile int _count;

    public int Dimensions => llmOptions.Value.EmbeddingDimensions;

    // Without an embeddings model (Llm:BaseUrl, Llm:EmbeddingModel) search is full-text only.
    public string? DisabledReason
    {
        get
        {
            var o = llmOptions.Value;
            if (string.IsNullOrWhiteSpace(o.BaseUrl) || string.IsNullOrWhiteSpace(o.EmbeddingModel))
            {
                return "Llm:BaseUrl / Llm:EmbeddingModel are not configured";
            }

            return o.EmbeddingDimensions <= 0 ? "Llm:EmbeddingDimensions must be positive" : null;
        }
    }

    // Vector search is used only when the model is configured and there is something to search in.
    public bool CanSearch => DisabledReason is null && _tableReady && _count > 0;

    public IEmbeddingGenerator<string, Embedding<float>> Generator =>
        services.GetRequiredService<IEmbeddingGenerator<string, Embedding<float>>>();

    // Embeds cards whose search_text (or model / dimensions) changed since the last run, removes vectors of deleted cards.
    public async Task<EmbeddingIndexResult> IndexAsync(CancellationToken ct)
    {
        if (DisabledReason is { } reason)
        {
            return new EmbeddingIndexResult(false, reason, 0, 0, 0, 0);
        }

        await _gate.WaitAsync(ct);
        try
        {
            var sw = Stopwatch.StartNew();
            await using var conn = await db.OpenAsync(ct);
            await EnsureTableAsync(conn, ct);

            var removed = await ExecuteAsync(conn,
                $"DELETE FROM {Table} e WHERE NOT EXISTS (SELECT 1 FROM {Groups} g WHERE g.key = e.key)", ct);

            var indexed = 0;
            var batchSize = Math.Max(1, searchOptions.Value.IndexBatchSize);
            while (true)
            {
                var pending = await PendingAsync(conn, batchSize, ct);
                if (pending.Count == 0)
                {
                    break;
                }

                var embeddings = await Generator.GenerateAsync(pending.Select(p => p.Text), cancellationToken: ct);
                await UpsertAsync(conn, pending, embeddings, ct);
                indexed += pending.Count;
                logger.LogInformation("Embedded {Count} product cards ({Total} so far)", pending.Count, indexed);
            }

            var total = await CountAsync(conn, ct);
            _count = total;
            if (indexed > 0 || removed > 0)
            {
                logger.LogInformation("Embedding index updated in {Elapsed:F1}s: {Indexed} embedded, {Removed} removed, {Total} total",
                    sw.Elapsed.TotalSeconds, indexed, removed, total);
            }

            return new EmbeddingIndexResult(true, null, indexed, removed, total, Math.Round(sw.Elapsed.TotalSeconds, 1));
        }
        finally
        {
            _gate.Release();
        }
    }

    private string HashPrefix => $"{llmOptions.Value.EmbeddingModel}:{Dimensions}:";

    private async Task EnsureTableAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        if (_tableReady)
        {
            return;
        }

        await using (var check = new NpgsqlCommand(
            """
            SELECT format_type(a.atttypid, a.atttypmod)
            FROM pg_attribute a
            WHERE a.attrelid = to_regclass(@table) AND a.attname = 'embedding' AND NOT a.attisdropped
            """, conn))
        {
            check.Parameters.AddWithValue("table", Table);
            var type = await check.ExecuteScalarAsync(ct) as string;
            var expected = $"vector({Dimensions})";
            if (type is not null && type != expected)
            {
                logger.LogWarning("{Table} has {Actual}, Llm:EmbeddingDimensions wants {Expected}: dropping it, all cards will be re-embedded",
                    Table, type, expected);
                await ExecuteAsync(conn, $"DROP TABLE {Table}", ct);
            }
        }

        await ExecuteAsync(conn,
            $"""
             CREATE TABLE IF NOT EXISTS {Table} (
                 key text PRIMARY KEY,
                 text_hash text NOT NULL,
                 embedding vector({Dimensions}) NOT NULL,
                 updated_at timestamptz NOT NULL DEFAULT now())
             """, ct);

        if (Dimensions <= MaxHnswDimensions)
        {
            await ExecuteAsync(conn,
                $"CREATE INDEX IF NOT EXISTS ix_group_embeddings_hnsw ON {Table} USING hnsw (embedding vector_cosine_ops)", ct);
        }
        else
        {
            logger.LogWarning("Embedding size {Dimensions} > {Max}: no HNSW index, vector search scans {Table} exactly",
                Dimensions, MaxHnswDimensions, Table);
        }

        _count = await CountAsync(conn, ct);
        _tableReady = true;
    }

    private async Task<List<(string Key, string Text, string Hash)>> PendingAsync(NpgsqlConnection conn, int limit, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(
            $"""
             SELECT g.key, g.search_text, md5(@prefix || g.search_text) AS hash
             FROM {Groups} g
             LEFT JOIN {Table} e ON e.key = g.key
             WHERE e.text_hash IS DISTINCT FROM md5(@prefix || g.search_text)
             ORDER BY g.key
             LIMIT @limit
             """, conn);
        cmd.Parameters.AddWithValue("prefix", HashPrefix);
        cmd.Parameters.AddWithValue("limit", limit);
        var result = new List<(string, string, string)>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            result.Add((r.GetString(0), r.GetString(1), r.GetString(2)));
        }

        return result;
    }

    private static async Task UpsertAsync(
        NpgsqlConnection conn, IReadOnlyList<(string Key, string Text, string Hash)> rows, GeneratedEmbeddings<Embedding<float>> embeddings,
        CancellationToken ct)
    {
        await using var tx = await conn.BeginTransactionAsync(ct);
        await using var batch = new NpgsqlBatch(conn, tx);
        for (var i = 0; i < rows.Count; i++)
        {
            var cmd = new NpgsqlBatchCommand(
                $"""
                 INSERT INTO {Table} (key, text_hash, embedding) VALUES (@key, @hash, @embedding)
                 ON CONFLICT (key) DO UPDATE SET text_hash = excluded.text_hash, embedding = excluded.embedding, updated_at = now()
                 """);
            cmd.Parameters.Add(new NpgsqlParameter("key", NpgsqlDbType.Text) { Value = rows[i].Key });
            cmd.Parameters.Add(new NpgsqlParameter("hash", NpgsqlDbType.Text) { Value = rows[i].Hash });
            cmd.Parameters.Add(new NpgsqlParameter { ParameterName = "embedding", Value = new Vector(embeddings[i].Vector) });
            batch.BatchCommands.Add(cmd);
        }

        await batch.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
    }

    private static async Task<int> CountAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand($"SELECT count(*) FROM {Table}", conn);
        return (int)(long)(await cmd.ExecuteScalarAsync(ct))!;
    }

    private static async Task<int> ExecuteAsync(NpgsqlConnection conn, string sql, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(sql, conn) { CommandTimeout = 0 };
        return await cmd.ExecuteNonQueryAsync(ct);
    }
}

// Keeps group_embeddings in sync with product_groups: at startup and then every Search:IndexIntervalSeconds
// (a feed import changes search_text; finding changed cards is one cheap query). Skips while an import runs.
// Without an embeddings model it logs a warning once and stops: search works on full-text only.
public sealed class GroupEmbeddingIndexer(
    GroupEmbeddingIndex index,
    FeedImporter importer,
    IOptions<ProductSearchOptions> options,
    ILogger<GroupEmbeddingIndexer> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (index.DisabledReason is { } reason)
        {
            logger.LogWarning("Product embeddings are off ({Reason}): search_products works on full-text only", reason);
            return;
        }

        var interval = TimeSpan.FromSeconds(Math.Max(5, options.Value.IndexIntervalSeconds));
        while (!stoppingToken.IsCancellationRequested)
        {
            if (!importer.IsRunning)
            {
                try
                {
                    await index.IndexAsync(stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Embedding indexing failed, retrying in {Interval}", interval);
                }
            }

            try
            {
                await Task.Delay(interval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
}
