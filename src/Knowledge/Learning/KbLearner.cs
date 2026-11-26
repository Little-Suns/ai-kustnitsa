using Knowledge.Indexing;
using Knowledge.Search;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Knowledge.Learning;

/// <summary>Counters of one learner run (POST /admin/learn answers with them).</summary>
public sealed record LearnRunResult(
    bool Enabled, string? DisabledReason, int Dialogs, int Created, int Merged, int Queued, int Rejected, int Skipped, int Failed);

public sealed class LearnInProgressException() : Exception("Knowledge learning is already running");

/// <summary>
/// Turns resolved dialogs into knowledge base articles (docs/knowledge-learning.md):
/// <list type="number">
/// <item>trigger: a ticket closed by a manager who answered, or an agent dialog with a quote / explicit thanks;</item>
/// <item>exclusions: complaint (ticket reason or rude words), negative tone by the model, no knowledge source;</item>
/// <item>the model generalises the source answers into question/answer pairs without personal data;</item>
/// <item><see cref="PersonalDataGuard"/> rejects pairs that still have sums, contacts, numbers;</item>
/// <item>similar fragments + the judge: duplicate of an auto article — merge, of a site page — skip;
/// contradiction — the cabinet's review queue; otherwise — a new article, indexed at once.</item>
/// </list>
/// Each ticket / dialog is handled once (<c>knowledge.learn_log</c>); article writes and the log row are one transaction.
/// </summary>
public sealed class KbLearner(
    ResolvedDialogSource source,
    LearningModel model,
    KnowledgeSearch search,
    EmbeddingSource embeddings,
    AutoArticleStore articles,
    IOptions<LearningOptions> options,
    ILogger<KbLearner> logger)
{
    private const long LockKey = 0x6b622d6c6561726e; // "kb-learn"

    /// <summary>Null — enabled; otherwise why the learner is off.</summary>
    public string? DisabledReason =>
        !options.Value.Enabled ? "Learning:Enabled = false"
        : !model.IsConfigured ? "Llm:BaseUrl / Llm:ChatModel are not configured"
        : null;

    public async Task<LearnRunResult> RunOnceAsync(CancellationToken ct)
    {
        if (DisabledReason is { } reason)
        {
            return new LearnRunResult(false, reason, 0, 0, 0, 0, 0, 0, 0);
        }

        await using var lockConnection = await articles.DataSource.OpenConnectionAsync(ct);
        if (!await TryLockAsync(lockConnection, ct))
        {
            throw new LearnInProgressException();
        }

        try
        {
            var total = new Tally();
            foreach (var dialog in await source.FindAsync(options.Value, ct))
            {
                total.Dialogs++;
                try
                {
                    await ProcessAsync(dialog, total, ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    total.Failed++;
                    logger.LogWarning(ex, "Learning from {Source} failed", dialog.SourceKey);
                    await using var c = await articles.DataSource.OpenConnectionAsync(ct);
                    await AutoArticleStore.LogAsync(c, null, dialog.SourceKey, "failed", Short(ex.Message), ct);
                }
            }

            var result = new LearnRunResult(true, null, total.Dialogs, total.Created, total.Merged, total.Queued, total.Rejected,
                total.Skipped, total.Failed);
            if (total.Dialogs > 0)
            {
                logger.LogInformation(
                    "Knowledge learning: {Dialogs} dialogs, {Created} new articles, {Merged} merged, {Queued} to review, {Rejected} rejected by the guard, {Skipped} skipped, {Failed} failed",
                    result.Dialogs, result.Created, result.Merged, result.Queued, result.Rejected, result.Skipped, result.Failed);
            }

            return result;
        }
        finally
        {
            await using var unlock = new NpgsqlCommand("SELECT pg_advisory_unlock(@key)", lockConnection);
            unlock.Parameters.AddWithValue("key", LockKey);
            await unlock.ExecuteScalarAsync(CancellationToken.None);
        }
    }

    private async Task ProcessAsync(ResolvedDialog dialog, Tally total, CancellationToken ct)
    {
        // 1. Exclusions that need no model.
        var clientLines = dialog.Lines.Where(l => l.Speaker == Speaker.Client).Select(l => l.Text).ToList();
        string? skip = dialog.IsComplaint ? "complaint"
            : clientLines.Any(LearningModel.LooksNegative) ? "negative: rude or complaining client"
            : !dialog.Lines.Any(l => l.IsSource) ? "no knowledge source: no manager answers, no answers confirmed by search_kb"
            : null;
        if (skip is not null)
        {
            await SkipAsync(dialog, skip, total, ct);
            return;
        }

        // 2. Tone + generalisation in one call.
        var extraction = await model.ExtractAsync(dialog, ct);
        var sentiment = extraction.Sentiment;
        if (sentiment == Sentiment.Unknown && clientLines.Count > 0)
        {
            sentiment = LearningModel.LooksPositive(clientLines[^1]) ? Sentiment.Positive : Sentiment.Neutral;
        }

        skip = sentiment == Sentiment.Negative ? "negative: the client is dissatisfied"
            : dialog.Kind == ResolvedDialog.DialogKind && !dialog.QuoteCreated && sentiment != Sentiment.Positive
                ? "no success signal: no quote, no thanks from the client"
            : extraction.Items.Count == 0 ? "nothing general to learn"
            : null;
        if (skip is not null)
        {
            await SkipAsync(dialog, skip, total, ct);
            return;
        }

        // 3. Guard, similar fragments, judge — all model / embedding calls happen before the transaction.
        var actions = new List<Action>();
        var notes = new List<string>();
        foreach (var item in extraction.Items)
        {
            var broken = PersonalDataGuard.Check(item.Question + "\n" + item.Answer);
            if (broken.Count > 0)
            {
                total.Rejected++;
                notes.Add($"rejected ({string.Join(", ", broken)})");
                logger.LogInformation("Learned answer from {Source} rejected by the guard: {Rules}", dialog.SourceKey, string.Join(", ", broken));
                continue;
            }

            var fragments = await SimilarAsync(item, ct);
            var verdict = await model.JudgeAsync(item, fragments, ct);
            switch (verdict.Kind)
            {
                case VerdictKind.Duplicate when verdict.Fragment?.ArticleId is { } articleId:
                    var merged = verdict.Merged is { } m && PersonalDataGuard.Check(m.Question + "\n" + m.Answer).Count == 0 ? m : null;
                    actions.Add(new Action(ActionKind.Merge, item, verdict, articleId, merged is null ? null : await EmbedAsync(merged, ct), merged));
                    notes.Add($"merged into {AutoArticleStore.UrlOf(articleId)}");
                    break;
                case VerdictKind.Duplicate:
                    total.Skipped++;
                    notes.Add($"already in the base: {verdict.Fragment?.Url}");
                    break;
                case VerdictKind.Contradiction:
                    actions.Add(new Action(ActionKind.Review, item, verdict, null, null, null));
                    notes.Add($"contradicts {verdict.Fragment!.Url}: to review");
                    break;
                default:
                    actions.Add(new Action(ActionKind.Create, item, verdict, null, await EmbedAsync(item, ct), null));
                    break;
            }
        }

        // 4. One transaction: articles, chunks, review queue, log row.
        await using var c = await articles.DataSource.OpenConnectionAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        foreach (var a in actions)
        {
            switch (a.Kind)
            {
                case ActionKind.Create:
                    var id = await AutoArticleStore.InsertArticleAsync(
                        c, tx, a.Item, dialog.Kind, dialog.SourceRef, dialog.ConversationId, dialog.SourceKey, a.Vector, ct);
                    notes.Add($"new {AutoArticleStore.UrlOf(id)}");
                    total.Created++;
                    break;
                case ActionKind.Merge:
                    await AutoArticleStore.MergeArticleAsync(c, tx, a.ArticleId!.Value, a.Merged, dialog.SourceKey, a.Vector, ct);
                    total.Merged++;
                    break;
                case ActionKind.Review:
                    await AutoArticleStore.QueueReviewAsync(c, tx, a.Item, dialog, a.Verdict.Fragment!, a.Verdict.Reason, ct);
                    total.Queued++;
                    break;
            }
        }

        await AutoArticleStore.LogAsync(c, tx, dialog.SourceKey, "processed", Short(string.Join("; ", notes)), ct);
        await tx.CommitAsync(ct);
    }

    private async Task<IReadOnlyList<SimilarFragment>> SimilarAsync(QaPair item, CancellationToken ct)
    {
        var hits = await search.SearchAsync(item.Question, options.Value.SimilarCandidates, ct);
        return hits.Results
            .Select((h, i) => new SimilarFragment(i + 1, h.Url, h.Title, h.Text, AutoArticleStore.IdOf(h.Url)))
            .ToList();
    }

    // The new article is embedded at once, so the vector search finds it too; on failure it stays full-text only
    // (the next index run embeds rows without a vector).
    private async Task<float[]?> EmbedAsync(QaPair qa, CancellationToken ct)
    {
        if (embeddings.Generator is not { } generator)
        {
            return null;
        }

        try
        {
            var result = await generator.GenerateAsync([AutoArticleStore.EmbeddingInput(qa)], cancellationToken: ct);
            return result[0].Vector.ToArray();
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Embedding of a learned article failed: it is searchable by full text only");
            return null;
        }
    }

    public async Task<float[]?> EmbedArticleAsync(QaPair qa, CancellationToken ct) => await EmbedAsync(qa, ct);

    private async Task SkipAsync(ResolvedDialog dialog, string reason, Tally total, CancellationToken ct)
    {
        total.Skipped++;
        logger.LogInformation("Learning: {Source} skipped — {Reason}", dialog.SourceKey, reason);
        await using var c = await articles.DataSource.OpenConnectionAsync(ct);
        await AutoArticleStore.LogAsync(c, null, dialog.SourceKey, "skipped", reason, ct);
    }

    private static async Task<bool> TryLockAsync(NpgsqlConnection connection, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("SELECT pg_try_advisory_lock(@key)", connection);
        cmd.Parameters.AddWithValue("key", LockKey);
        return (bool)(await cmd.ExecuteScalarAsync(ct))!;
    }

    private static string Short(string text) => text.Length <= 1_000 ? text : text[..1_000];

    private enum ActionKind
    {
        Create,
        Merge,
        Review,
    }

    private sealed record Action(ActionKind Kind, QaPair Item, Verdict Verdict, long? ArticleId, float[]? Vector, QaPair? Merged);

    private sealed class Tally
    {
        public int Dialogs { get; set; }
        public int Created { get; set; }
        public int Merged { get; set; }
        public int Queued { get; set; }
        public int Rejected { get; set; }
        public int Skipped { get; set; }
        public int Failed { get; set; }
    }
}
