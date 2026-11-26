using System.Text.Json;
using Knowledge.Indexing;
using Npgsql;

namespace Knowledge.Learning;

public sealed record AutoArticleDto(
    long Id,
    string Url,
    string Question,
    string Answer,
    string Status,
    string SourceKind,
    string SourceRef,
    Guid? ConversationId,
    IReadOnlyList<string> Sources,
    int MergedCount,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? HiddenAt,
    string? HiddenBy);

public sealed record ReviewDto(
    long Id,
    string Question,
    string Answer,
    string SourceKind,
    string SourceRef,
    Guid? ConversationId,
    string ConflictUrl,
    string ConflictTitle,
    string ConflictText,
    string Reason,
    string Status,
    long? ArticleId,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ResolvedAt,
    string? ResolvedBy);

public sealed record KbLearningCounts(int ActiveArticles, int HiddenArticles, int PendingReviews, int Processed, int Failed);

/// <summary>
/// Plain SQL over <c>knowledge.auto_articles</c>, <c>knowledge.review_queue</c>, <c>knowledge.learn_log</c> and the
/// <c>source = 'auto'</c> rows of <c>knowledge.chunks</c>. An active article has exactly one chunk with url
/// <c>kb://auto/{id}</c>, so search_kb finds it with the same full-text / vector search as the site pages.
/// </summary>
public sealed class AutoArticleStore(ChunkStore store)
{
    public const string UrlPrefix = "kb://auto/";
    public const string Active = "active";
    public const string Hidden = "hidden";
    public const string Pending = "pending";
    public const string Accepted = "accepted";
    public const string Rejected = "rejected";

    public NpgsqlDataSource DataSource => store.DataSource;

    public static string UrlOf(long id) => UrlPrefix + id;

    public static long? IdOf(string url) =>
        url.StartsWith(UrlPrefix, StringComparison.Ordinal) && long.TryParse(url[UrlPrefix.Length..], out var id) ? id : null;

    /// <summary>Text of the article's chunk (what search_kb returns).</summary>
    public static string ChunkText(QaPair qa) => $"Вопрос: {qa.Question}\n\nОтвет: {qa.Answer}";

    /// <summary>Text embedded for the article (same formula as for site chunks).</summary>
    public static string EmbeddingInput(QaPair qa) => EmbeddingSource.EmbeddingInput(qa.Question, "", ChunkText(qa));

    // ---- Learner writes (inside the learner's transaction) ----

    public static async Task<long> InsertArticleAsync(
        NpgsqlConnection c, NpgsqlTransaction tx, QaPair qa, string sourceKind, string sourceRef, Guid? conversationId,
        string sourceKey, float[]? vector, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO knowledge.auto_articles (question, answer, source_kind, source_ref, conversation_id, sources)
            VALUES (@q, @a, @kind, @ref, @conv, jsonb_build_array(@key::text))
            RETURNING id
            """, c, tx);
        cmd.Parameters.AddWithValue("q", qa.Question);
        cmd.Parameters.AddWithValue("a", qa.Answer);
        cmd.Parameters.AddWithValue("kind", sourceKind);
        cmd.Parameters.AddWithValue("ref", sourceRef);
        cmd.Parameters.AddWithValue("conv", (object?)conversationId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("key", sourceKey);
        var id = (long)(await cmd.ExecuteScalarAsync(ct))!;
        await WriteChunkAsync(c, tx, id, qa, vector, ct);
        return id;
    }

    /// <summary>A duplicate of an auto article: the article takes the merged wording (when given) and one more source.</summary>
    public static async Task MergeArticleAsync(
        NpgsqlConnection c, NpgsqlTransaction tx, long id, QaPair? merged, string sourceKey, float[]? vector, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            UPDATE knowledge.auto_articles
            SET question = coalesce(@q, question),
                answer = coalesce(@a, answer),
                merged_count = merged_count + 1,
                sources = CASE WHEN sources ? @key THEN sources ELSE sources || jsonb_build_array(@key::text) END,
                updated_at = now()
            WHERE id = @id
            RETURNING question, answer, status
            """, c, tx);
        cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.AddWithValue("q", (object?)merged?.Question ?? DBNull.Value);
        cmd.Parameters.AddWithValue("a", (object?)merged?.Answer ?? DBNull.Value);
        cmd.Parameters.AddWithValue("key", sourceKey);
        QaPair current;
        string status;
        await using (var reader = await cmd.ExecuteReaderAsync(ct))
        {
            if (!await reader.ReadAsync(ct))
            {
                return;
            }

            current = new QaPair(reader.GetString(0), reader.GetString(1));
            status = reader.GetString(2);
        }

        if (merged is not null && status == Active)
        {
            await WriteChunkAsync(c, tx, id, current, vector, ct);
        }
    }

    public static async Task QueueReviewAsync(
        NpgsqlConnection c, NpgsqlTransaction tx, QaPair qa, ResolvedDialog source, SimilarFragment conflict, string reason,
        CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO knowledge.review_queue
                (question, answer, source_kind, source_ref, conversation_id, conflict_url, conflict_title, conflict_text, reason)
            VALUES (@q, @a, @kind, @ref, @conv, @url, @title, @text, @reason)
            """, c, tx);
        cmd.Parameters.AddWithValue("q", qa.Question);
        cmd.Parameters.AddWithValue("a", qa.Answer);
        cmd.Parameters.AddWithValue("kind", source.Kind);
        cmd.Parameters.AddWithValue("ref", source.SourceRef);
        cmd.Parameters.AddWithValue("conv", source.ConversationId);
        cmd.Parameters.AddWithValue("url", conflict.Url);
        cmd.Parameters.AddWithValue("title", conflict.Title);
        cmd.Parameters.AddWithValue("text", conflict.Text);
        cmd.Parameters.AddWithValue("reason", reason);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>Marks a ticket / dialog as handled (status processed | skipped | failed). Failed attempts are counted.</summary>
    public static async Task LogAsync(
        NpgsqlConnection c, NpgsqlTransaction? tx, string sourceKey, string status, string detail, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO knowledge.learn_log (source_key, status, detail) VALUES (@key, @status, @detail)
            ON CONFLICT (source_key) DO UPDATE
            SET status = excluded.status, detail = excluded.detail,
                attempts = knowledge.learn_log.attempts + 1, processed_at = now()
            """, c, tx);
        cmd.Parameters.AddWithValue("key", sourceKey);
        cmd.Parameters.AddWithValue("status", status);
        cmd.Parameters.AddWithValue("detail", detail);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    // One chunk per article: replaced as a whole (title = question, so it gets the A weight of the full-text index).
    private static async Task WriteChunkAsync(
        NpgsqlConnection c, NpgsqlTransaction tx, long id, QaPair qa, float[]? vector, CancellationToken ct)
    {
        var url = UrlOf(id);
        await using (var delete = new NpgsqlCommand("DELETE FROM knowledge.chunks WHERE url = @url", c, tx))
        {
            delete.Parameters.AddWithValue("url", url);
            await delete.ExecuteNonQueryAsync(ct);
        }

        var dims = await ChunkStore.GetEmbeddingDimensionsAsync(c, ct);
        var withVector = vector is not null && dims == vector.Length;
        await using var cmd = new NpgsqlCommand(withVector
            ? """
              INSERT INTO knowledge.chunks (url, ordinal, title, heading_path, text, content_hash, source, embedding)
              VALUES (@url, 0, @title, '', @text, @hash, 'auto', @v::vector)
              """
            : """
              INSERT INTO knowledge.chunks (url, ordinal, title, heading_path, text, content_hash, source)
              VALUES (@url, 0, @title, '', @text, @hash, 'auto')
              """, c, tx);
        cmd.Parameters.AddWithValue("url", url);
        cmd.Parameters.AddWithValue("title", qa.Question);
        cmd.Parameters.AddWithValue("text", ChunkText(qa));
        cmd.Parameters.AddWithValue("hash", KnowledgeIndexer.Hash(EmbeddingInput(qa)));
        if (withVector)
        {
            cmd.Parameters.AddWithValue("v", ChunkStore.VectorLiteral(vector));
        }

        await cmd.ExecuteNonQueryAsync(ct);
    }

    // ---- Cabinet ----

    public async Task<List<AutoArticleDto>> ListArticlesAsync(string? status, int limit, CancellationToken ct)
    {
        await using var c = await DataSource.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            SELECT id, question, answer, status, source_kind, source_ref, conversation_id, sources::text, merged_count,
                   created_at, updated_at, hidden_at, hidden_by
            FROM knowledge.auto_articles
            WHERE @status::text IS NULL OR status = @status
            ORDER BY updated_at DESC, id DESC
            LIMIT @limit
            """, c);
        cmd.Parameters.AddWithValue("status", (object?)status ?? DBNull.Value);
        cmd.Parameters.AddWithValue("limit", limit);
        var result = new List<AutoArticleDto>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var id = reader.GetInt64(0);
            result.Add(new AutoArticleDto(
                id, UrlOf(id), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.GetString(5),
                reader.IsDBNull(6) ? null : reader.GetGuid(6),
                JsonSerializer.Deserialize<List<string>>(reader.GetString(7)) ?? [],
                reader.GetInt32(8), reader.GetFieldValue<DateTimeOffset>(9), reader.GetFieldValue<DateTimeOffset>(10),
                reader.IsDBNull(11) ? null : reader.GetFieldValue<DateTimeOffset>(11),
                reader.IsDBNull(12) ? null : reader.GetString(12)));
        }

        return result;
    }

    public async Task<AutoArticleDto?> GetArticleAsync(long id, CancellationToken ct) =>
        (await ListArticlesAsync(null, int.MaxValue, ct)).FirstOrDefault(a => a.Id == id);

    /// <summary>Rollback: the article leaves the index (its chunk is deleted), the row stays as hidden. False — no such active article.</summary>
    public async Task<bool> HideAsync(long id, string by, CancellationToken ct)
    {
        await using var c = await DataSource.OpenConnectionAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            UPDATE knowledge.auto_articles SET status = 'hidden', hidden_at = now(), hidden_by = @by, updated_at = now()
            WHERE id = @id AND status = 'active'
            """, c, tx);
        cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.AddWithValue("by", by);
        if (await cmd.ExecuteNonQueryAsync(ct) == 0)
        {
            return false;
        }

        await using var delete = new NpgsqlCommand("DELETE FROM knowledge.chunks WHERE url = @url", c, tx);
        delete.Parameters.AddWithValue("url", UrlOf(id));
        await delete.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    }

    /// <summary>Back to the index. False — no such hidden article.</summary>
    public async Task<bool> RestoreAsync(long id, float[]? vector, CancellationToken ct)
    {
        await using var c = await DataSource.OpenConnectionAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            UPDATE knowledge.auto_articles SET status = 'active', hidden_at = NULL, hidden_by = NULL, updated_at = now()
            WHERE id = @id AND status = 'hidden'
            RETURNING question, answer
            """, c, tx);
        cmd.Parameters.AddWithValue("id", id);
        QaPair qa;
        await using (var reader = await cmd.ExecuteReaderAsync(ct))
        {
            if (!await reader.ReadAsync(ct))
            {
                return false;
            }

            qa = new QaPair(reader.GetString(0), reader.GetString(1));
        }

        await WriteChunkAsync(c, tx, id, qa, vector, ct);
        await tx.CommitAsync(ct);
        return true;
    }

    public async Task<List<ReviewDto>> ListReviewsAsync(string? status, int limit, CancellationToken ct)
    {
        await using var c = await DataSource.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            SELECT id, question, answer, source_kind, source_ref, conversation_id, conflict_url, conflict_title, conflict_text,
                   reason, status, article_id, created_at, resolved_at, resolved_by
            FROM knowledge.review_queue
            WHERE @status::text IS NULL OR status = @status
            ORDER BY created_at DESC, id DESC
            LIMIT @limit
            """, c);
        cmd.Parameters.AddWithValue("status", (object?)status ?? DBNull.Value);
        cmd.Parameters.AddWithValue("limit", limit);
        var result = new List<ReviewDto>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            result.Add(new ReviewDto(
                reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetGuid(5),
                reader.GetString(6), reader.GetString(7), reader.GetString(8), reader.GetString(9), reader.GetString(10),
                reader.IsDBNull(11) ? null : reader.GetInt64(11),
                reader.GetFieldValue<DateTimeOffset>(12),
                reader.IsDBNull(13) ? null : reader.GetFieldValue<DateTimeOffset>(13),
                reader.IsDBNull(14) ? null : reader.GetString(14)));
        }

        return result;
    }

    public async Task<ReviewDto?> GetReviewAsync(long id, CancellationToken ct) =>
        (await ListReviewsAsync(null, int.MaxValue, ct)).FirstOrDefault(r => r.Id == id);

    /// <summary>
    /// The manager accepts the new answer: it becomes an active article; a conflicting auto article is hidden
    /// (it said the opposite). Null — the review is not pending.
    /// </summary>
    public async Task<long?> AcceptReviewAsync(long id, string by, float[]? vector, CancellationToken ct)
    {
        await using var c = await DataSource.OpenConnectionAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            UPDATE knowledge.review_queue SET status = 'accepted', resolved_at = now(), resolved_by = @by
            WHERE id = @id AND status = 'pending'
            RETURNING question, answer, source_kind, source_ref, conversation_id, conflict_url
            """, c, tx);
        cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.AddWithValue("by", by);
        QaPair qa;
        string kind, sourceRef, conflictUrl;
        Guid? conversation;
        await using (var reader = await cmd.ExecuteReaderAsync(ct))
        {
            if (!await reader.ReadAsync(ct))
            {
                return null;
            }

            qa = new QaPair(reader.GetString(0), reader.GetString(1));
            kind = reader.GetString(2);
            sourceRef = reader.GetString(3);
            conversation = reader.IsDBNull(4) ? null : reader.GetGuid(4);
            conflictUrl = reader.GetString(5);
        }

        var articleId = await InsertArticleAsync(c, tx, qa, kind, sourceRef, conversation, $"{kind}:{sourceRef}", vector, ct);

        if (IdOf(conflictUrl) is { } conflicting)
        {
            await using var hide = new NpgsqlCommand("""
                UPDATE knowledge.auto_articles SET status = 'hidden', hidden_at = now(), hidden_by = @by, updated_at = now()
                WHERE id = @id AND status = 'active';
                DELETE FROM knowledge.chunks WHERE url = @url;
                """, c, tx);
            hide.Parameters.AddWithValue("id", conflicting);
            hide.Parameters.AddWithValue("by", by);
            hide.Parameters.AddWithValue("url", conflictUrl);
            await hide.ExecuteNonQueryAsync(ct);
        }

        await using (var link = new NpgsqlCommand("UPDATE knowledge.review_queue SET article_id = @a WHERE id = @id", c, tx))
        {
            link.Parameters.AddWithValue("a", articleId);
            link.Parameters.AddWithValue("id", id);
            await link.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return articleId;
    }

    public async Task<bool> RejectReviewAsync(long id, string by, CancellationToken ct)
    {
        await using var c = await DataSource.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            UPDATE knowledge.review_queue SET status = 'rejected', resolved_at = now(), resolved_by = @by
            WHERE id = @id AND status = 'pending'
            """, c);
        cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.AddWithValue("by", by);
        return await cmd.ExecuteNonQueryAsync(ct) > 0;
    }

    public async Task<KbLearningCounts> CountsAsync(CancellationToken ct)
    {
        await using var c = await DataSource.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            SELECT (SELECT count(*) FROM knowledge.auto_articles WHERE status = 'active')::int,
                   (SELECT count(*) FROM knowledge.auto_articles WHERE status = 'hidden')::int,
                   (SELECT count(*) FROM knowledge.review_queue WHERE status = 'pending')::int,
                   (SELECT count(*) FROM knowledge.learn_log WHERE status <> 'failed')::int,
                   (SELECT count(*) FROM knowledge.learn_log WHERE status = 'failed')::int
            """, c);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        await reader.ReadAsync(ct);
        return new KbLearningCounts(reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(2), reader.GetInt32(3), reader.GetInt32(4));
    }
}
