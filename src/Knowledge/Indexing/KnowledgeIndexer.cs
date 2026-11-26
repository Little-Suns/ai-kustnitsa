using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Knowledge.Snapshot;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Knowledge.Indexing;

public sealed record IndexResult(
    int Pages, int Chunks, int Inserted, int Updated, int Deleted, int Unchanged, int Embedded, string EmbeddingStatus, TimeSpan Elapsed);

public sealed class IndexInProgressException() : Exception("Knowledge indexing is already running");

/// <summary>
/// Loads the snapshot, cuts pages into chunks and syncs <c>knowledge.chunks</c> idempotently: rows are keyed by
/// (url, ordinal) and compared by content hash, so a rerun neither duplicates fragments nor recomputes embeddings
/// of unchanged text. Embeddings are computed only for rows that have none, and only when the model is configured.
/// </summary>
public sealed class KnowledgeIndexer(
    ChunkStore store,
    EmbeddingSource embeddings,
    IOptions<KnowledgeOptions> options,
    ILogger<KnowledgeIndexer> logger)
{
    private const long LockKey = 0x6b6e6f776c656467; // "knowledg"
    private const int EmbeddingPage = 256;

    public async Task<IndexResult> IndexAsync(CancellationToken ct) =>
        await IndexAsync(KbSnapshot.ResolvePath(options.Value.SnapshotPath), ct);

    public async Task<IndexResult> IndexAsync(string snapshotPath, CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();
        if (!KbSnapshot.Exists(snapshotPath))
        {
            throw new FileNotFoundException(
                $"Knowledge snapshot not found at {snapshotPath}: run `dotnet run --project src/Knowledge -- crawl` or set Knowledge:SnapshotPath");
        }

        // A half-mounted snapshot would delete the fragments of every missing page: refuse, keep what is indexed.
        var (listed, missing) = KbSnapshot.CountMissing(snapshotPath);
        if (missing > 0 && missing > listed * options.Value.MaxMissingPageShare)
        {
            throw new SnapshotIncompleteException(
                $"Knowledge snapshot {snapshotPath} is incomplete: {missing} of {listed} pages from {KbSnapshot.IndexFile} have no file " +
                $"in {KbSnapshot.PagesDir}/ (allowed {options.Value.MaxMissingPageShare:P0}); knowledge.chunks is left as is");
        }

        if (missing > 0)
        {
            logger.LogWarning("Knowledge snapshot: {Missing} of {Listed} pages have no file, their fragments will be removed", missing, listed);
        }

        var (pages, rows) = BuildRows(snapshotPath);
        if (rows.Count == 0)
        {
            throw new InvalidDataException($"Knowledge snapshot {snapshotPath} has no indexable pages");
        }

        await using var connection = await store.DataSource.OpenConnectionAsync(ct);
        if (!await TryLockAsync(connection, ct))
        {
            throw new IndexInProgressException();
        }

        try
        {
            await ChunkStore.EnsureEmbeddingColumnAsync(connection, embeddings.Dimensions, logger, ct);

            var existing = await ChunkStore.GetHashesAsync(connection, ct);
            var desired = rows.Select(r => (r.Url, r.Ordinal)).ToHashSet();
            var inserted = rows.Count(r => !existing.ContainsKey((r.Url, r.Ordinal)));
            var updated = rows.Count(r => existing.TryGetValue((r.Url, r.Ordinal), out var hash) && hash != r.ContentHash);
            var deleted = existing.Keys.Count(k => !desired.Contains(k));

            await ChunkStore.SyncAsync(connection, rows, ct);

            var (embedded, status) = await EmbedMissingAsync(connection, ct);

            var result = new IndexResult(pages, rows.Count, inserted, updated, deleted,
                rows.Count - inserted - updated, embedded, status, Stopwatch.GetElapsedTime(started));
            logger.LogInformation(
                "Knowledge indexed: {Pages} pages, {Chunks} chunks ({Inserted} new, {Updated} changed, {Deleted} deleted, {Unchanged} unchanged), {Embedded} embeddings computed ({Status}), {Elapsed}",
                result.Pages, result.Chunks, result.Inserted, result.Updated, result.Deleted, result.Unchanged, result.Embedded, result.EmbeddingStatus, result.Elapsed);
            return result;
        }
        finally
        {
            await using var unlock = new NpgsqlCommand("SELECT pg_advisory_unlock(@key)", connection);
            unlock.Parameters.AddWithValue("key", LockKey);
            await unlock.ExecuteScalarAsync(CancellationToken.None);
        }
    }

    /// <summary>Snapshot → rows. Short pages (navigation hubs) are skipped.</summary>
    internal (int Pages, List<ChunkRow> Rows) BuildRows(string snapshotPath)
    {
        var o = options.Value;
        var chunking = new ChunkingOptions(o.ChunkMinTokens, o.ChunkMaxTokens, o.ChunkOverlapTokens);
        var rows = new List<ChunkRow>();
        var pages = 0;
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var doc in KbSnapshot.ReadDocuments(snapshotPath))
        {
            if (doc.Markdown.Trim().Length < o.MinPageChars || !seen.Add(doc.Url))
            {
                continue;
            }

            pages++;
            foreach (var chunk in MarkdownChunker.Split(doc.Markdown, chunking))
            {
                var hash = Hash(EmbeddingSource.EmbeddingInput(doc.Title, chunk.HeadingPath, chunk.Text));
                rows.Add(new ChunkRow(doc.Url, chunk.Ordinal, doc.Title, chunk.HeadingPath, chunk.Text, hash));
            }
        }

        return (pages, rows);
    }

    private async Task<(int Embedded, string Status)> EmbedMissingAsync(NpgsqlConnection connection, CancellationToken ct)
    {
        var generator = embeddings.Generator;
        if (generator is null)
        {
            logger.LogWarning("Llm:BaseUrl / Llm:EmbeddingModel are not configured: knowledge is indexed for full-text search only");
            return (0, "skipped: model not configured");
        }

        var total = 0;
        try
        {
            while (true)
            {
                var batch = await ChunkStore.GetWithoutEmbeddingAsync(connection, EmbeddingPage, ct);
                if (batch.Count == 0)
                {
                    return (total, "ok");
                }

                var vectors = await generator.GenerateAsync(
                    batch.Select(c => EmbeddingSource.EmbeddingInput(c.Title, c.HeadingPath, c.Text)), cancellationToken: ct);
                await ChunkStore.SetEmbeddingsAsync(connection, batch.Select((c, i) => (c.Id, vectors[i].Vector)).ToList(), ct);
                total += batch.Count;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Full-text search still works; missing embeddings are retried on the next index run or restart.
            logger.LogWarning(ex, "Embedding generation failed after {Count} chunks: the rest stays full-text only", total);
            return (total, $"failed: {ex.Message}");
        }
    }

    private static async Task<bool> TryLockAsync(NpgsqlConnection connection, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("SELECT pg_try_advisory_lock(@key)", connection);
        cmd.Parameters.AddWithValue("key", LockKey);
        return (bool)(await cmd.ExecuteScalarAsync(ct))!;
    }

    internal static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}
