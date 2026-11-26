using System.Globalization;
using System.Text;
using Npgsql;
using NpgsqlTypes;

namespace Knowledge.Indexing;

public sealed record ChunkRow(string Url, int Ordinal, string Title, string HeadingPath, string Text, string ContentHash);

public sealed record StoredChunk(long Id, string Url, string Title, string HeadingPath, string Text);

/// <summary>
/// Plain-SQL access to <c>knowledge.chunks</c> (the table is not mapped in EF because of the dynamic vector size).
/// The data source is created on first use, so the service starts (and its smoke tests run) without a database.
/// </summary>
public sealed class ChunkStore(IConfiguration configuration) : IAsyncDisposable
{
    /// <summary><c>knowledge.chunks.source</c> of the crawl snapshot rows.</summary>
    public const string SiteSource = "site";

    /// <summary><c>knowledge.chunks.source</c> of articles learned from dialogs (Knowledge.Learning).</summary>
    public const string AutoSource = "auto";

    // pgvector HNSW supports up to 2000 dimensions for the vector type.
    public const int MaxHnswDimensions = 2000;

    private readonly Lazy<NpgsqlDataSource> _dataSource = new(() => NpgsqlDataSource.Create(
        configuration.GetConnectionString(DatabaseExtensions.ConnectionName)
        ?? throw new InvalidOperationException($"ConnectionStrings:{DatabaseExtensions.ConnectionName} is not configured")));

    public NpgsqlDataSource DataSource => _dataSource.Value;

    public async ValueTask DisposeAsync()
    {
        if (_dataSource.IsValueCreated)
        {
            await _dataSource.Value.DisposeAsync();
        }
    }

    /// <summary>Size of the embedding column, or null when it does not exist.</summary>
    public static async Task<int?> GetEmbeddingDimensionsAsync(NpgsqlConnection connection, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            SELECT atttypmod FROM pg_attribute
            WHERE attrelid = 'knowledge.chunks'::regclass AND attname = 'embedding' AND NOT attisdropped
            """, connection);
        var result = await cmd.ExecuteScalarAsync(ct);
        return result is int dims ? dims : null;
    }

    /// <summary>
    /// Makes sure <c>embedding vector(dims)</c> exists. A column of another size is dropped with its vectors
    /// (they are useless for the configured model) and recreated. Returns true when the column was (re)created.
    /// </summary>
    public static async Task<bool> EnsureEmbeddingColumnAsync(NpgsqlConnection connection, int dims, ILogger logger, CancellationToken ct)
    {
        var current = await GetEmbeddingDimensionsAsync(connection, ct);
        if (current == dims)
        {
            return false;
        }

        var sql = new StringBuilder();
        if (current is not null)
        {
            logger.LogWarning("knowledge.chunks.embedding is vector({Current}), configured {Dims}: dropping stored embeddings", current, dims);
            sql.AppendLine("ALTER TABLE knowledge.chunks DROP COLUMN embedding;");
        }

        sql.AppendLine(CultureInfo.InvariantCulture, $"ALTER TABLE knowledge.chunks ADD COLUMN embedding vector({dims});");
        if (dims <= MaxHnswDimensions)
        {
            sql.AppendLine("CREATE INDEX ix_chunks_embedding ON knowledge.chunks USING hnsw (embedding vector_cosine_ops);");
        }
        else
        {
            logger.LogWarning("Embedding size {Dims} exceeds the HNSW limit {Max}: vector search will scan the table", dims, MaxHnswDimensions);
        }

        await using var cmd = new NpgsqlCommand(sql.ToString(), connection);
        await cmd.ExecuteNonQueryAsync(ct);
        return true;
    }

    public static async Task<Dictionary<(string Url, int Ordinal), string>> GetHashesAsync(NpgsqlConnection connection, CancellationToken ct)
    {
        var result = new Dictionary<(string, int), string>();
        await using var cmd = new NpgsqlCommand("SELECT url, ordinal, content_hash FROM knowledge.chunks WHERE source = 'site'", connection);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            result[(reader.GetString(0), reader.GetInt32(1))] = reader.GetString(2);
        }

        return result;
    }

    /// <summary>
    /// Replaces the snapshot rows (<c>source = 'site'</c>; learned articles are not touched) with
    /// <paramref name="rows"/> in one transaction: deletes missing (url, ordinal),
    /// upserts changed rows (their embedding is reset), keeps unchanged rows untouched and reuses stored embeddings
    /// of identical text that moved to another position.
    /// </summary>
    public static async Task SyncAsync(NpgsqlConnection connection, IReadOnlyList<ChunkRow> rows, CancellationToken ct)
    {
        await using var tx = await connection.BeginTransactionAsync(ct);

        await Exec("""
            CREATE TEMP TABLE old_embeddings ON COMMIT DROP AS
            SELECT DISTINCT ON (content_hash) content_hash, embedding
            FROM knowledge.chunks WHERE embedding IS NOT NULL
            """);

        await Exec("""
            DELETE FROM knowledge.chunks c
            WHERE c.source = 'site' AND NOT EXISTS (
                SELECT 1 FROM unnest(@urls, @ordinals) AS d(url, ordinal)
                WHERE d.url = c.url AND d.ordinal = c.ordinal)
            """, Urls(), Ordinals());

        await Exec("""
            INSERT INTO knowledge.chunks (url, ordinal, title, heading_path, text, content_hash)
            SELECT * FROM unnest(@urls, @ordinals, @titles, @paths, @texts, @hashes)
            ON CONFLICT (url, ordinal) DO UPDATE
            SET title = excluded.title, heading_path = excluded.heading_path, text = excluded.text,
                content_hash = excluded.content_hash, embedding = NULL, updated_at = now()
            WHERE knowledge.chunks.content_hash <> excluded.content_hash
            """,
            Urls(), Ordinals(),
            Text("titles", rows.Select(r => r.Title)),
            Text("paths", rows.Select(r => r.HeadingPath)),
            Text("texts", rows.Select(r => r.Text)),
            Text("hashes", rows.Select(r => r.ContentHash)));

        await Exec("""
            UPDATE knowledge.chunks c SET embedding = o.embedding
            FROM old_embeddings o
            WHERE c.embedding IS NULL AND c.content_hash = o.content_hash
            """);

        await tx.CommitAsync(ct);
        return;

        NpgsqlParameter Urls() => Text("urls", rows.Select(r => r.Url));

        NpgsqlParameter Ordinals() => new("ordinals", NpgsqlDbType.Array | NpgsqlDbType.Integer) { Value = rows.Select(r => r.Ordinal).ToArray() };

        static NpgsqlParameter Text(string name, IEnumerable<string> values) =>
            new(name, NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = values.ToArray() };

        async Task Exec(string sql, params NpgsqlParameter[] parameters)
        {
            await using var cmd = new NpgsqlCommand(sql, connection, tx);
            cmd.Parameters.AddRange(parameters);
            await cmd.ExecuteNonQueryAsync(ct);
        }
    }

    public static async Task<List<StoredChunk>> GetWithoutEmbeddingAsync(NpgsqlConnection connection, int limit, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(
            "SELECT id, url, title, heading_path, text FROM knowledge.chunks WHERE embedding IS NULL ORDER BY id LIMIT @limit",
            connection);
        cmd.Parameters.AddWithValue("limit", limit);
        return await ReadChunksAsync(cmd, ct);
    }

    public static async Task SetEmbeddingsAsync(NpgsqlConnection connection, IReadOnlyList<(long Id, ReadOnlyMemory<float> Vector)> items, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            UPDATE knowledge.chunks c SET embedding = d.vector::vector
            FROM unnest(@ids, @vectors) AS d(id, vector)
            WHERE c.id = d.id
            """, connection);
        cmd.Parameters.Add(new NpgsqlParameter("ids", NpgsqlDbType.Array | NpgsqlDbType.Bigint) { Value = items.Select(i => i.Id).ToArray() });
        cmd.Parameters.Add(new NpgsqlParameter("vectors", NpgsqlDbType.Array | NpgsqlDbType.Text)
        {
            Value = items.Select(i => VectorLiteral(i.Vector)).ToArray(),
        });
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<long> CountAsync(bool onlyWithoutEmbedding, CancellationToken ct)
    {
        await using var connection = await DataSource.OpenConnectionAsync(ct);
        var dims = await GetEmbeddingDimensionsAsync(connection, ct);
        var sql = onlyWithoutEmbedding && dims is not null
            ? "SELECT count(*) FROM knowledge.chunks WHERE embedding IS NULL"
            : "SELECT count(*) FROM knowledge.chunks WHERE source = 'site'";
        await using var cmd = new NpgsqlCommand(sql, connection);
        return (long)(await cmd.ExecuteScalarAsync(ct))!;
    }

    /// <summary>pgvector text form "[0.1,0.2,...]": no type plugin is needed on the connection.</summary>
    public static string VectorLiteral(ReadOnlyMemory<float> vector)
    {
        var sb = new StringBuilder(vector.Length * 10).Append('[');
        var span = vector.Span;
        for (var i = 0; i < span.Length; i++)
        {
            if (i > 0)
            {
                sb.Append(',');
            }

            sb.Append(span[i].ToString("R", CultureInfo.InvariantCulture));
        }

        return sb.Append(']').ToString();
    }

    public static async Task<List<StoredChunk>> ReadChunksAsync(NpgsqlCommand cmd, CancellationToken ct)
    {
        var result = new List<StoredChunk>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            result.Add(new StoredChunk(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4)));
        }

        return result;
    }
}
