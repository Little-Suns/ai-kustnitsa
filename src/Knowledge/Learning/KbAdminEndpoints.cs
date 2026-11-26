namespace Knowledge.Learning;

public sealed record KbActionRequest(string? By);

public sealed record KbStatusResponse(bool Enabled, string? DisabledReason, KbLearningCounts Counts);

/// <summary>
/// Internal API of the learned articles for the manager cabinet (the gateway proxies it under /api/manager/kb with the
/// manager's session, docs/manager-api.md). Not exposed to clients, like /admin/reindex.
/// </summary>
public static class KbAdminEndpoints
{
    private const int MaxList = 500;

    public static IEndpointRouteBuilder MapKbAdmin(this IEndpointRouteBuilder app)
    {
        app.MapPost("/admin/learn", async (KbLearner learner, CancellationToken ct) =>
        {
            try
            {
                return Results.Ok(await learner.RunOnceAsync(ct));
            }
            catch (LearnInProgressException ex)
            {
                return Results.Problem(ex.Message, statusCode: StatusCodes.Status409Conflict);
            }
        });

        var kb = app.MapGroup("/api/kb");

        kb.MapGet("/status", async (KbLearner learner, AutoArticleStore store, CancellationToken ct) =>
            Results.Ok(new KbStatusResponse(learner.DisabledReason is null, learner.DisabledReason, await store.CountsAsync(ct))));

        kb.MapGet("/articles", async (string? status, AutoArticleStore store, CancellationToken ct) =>
            status is null or "all" or AutoArticleStore.Active or AutoArticleStore.Hidden
                ? Results.Ok(await store.ListArticlesAsync(status is null or "all" ? null : status, MaxList, ct))
                : BadStatus(status, "active, hidden, all"));

        kb.MapPost("/articles/{id:long}/hide", async (long id, KbActionRequest? request, AutoArticleStore store, CancellationToken ct) =>
            await store.HideAsync(id, By(request), ct)
                ? Results.Ok(await store.GetArticleAsync(id, ct))
                : await NotFoundOrConflict(store.GetArticleAsync(id, ct), "Article is not active"));

        kb.MapPost("/articles/{id:long}/restore", async (long id, AutoArticleStore store, KbLearner learner, CancellationToken ct) =>
        {
            var article = await store.GetArticleAsync(id, ct);
            if (article is null)
            {
                return Results.NotFound();
            }

            var vector = await learner.EmbedArticleAsync(new QaPair(article.Question, article.Answer), ct);
            return await store.RestoreAsync(id, vector, ct)
                ? Results.Ok(await store.GetArticleAsync(id, ct))
                : Results.Problem("Article is not hidden", statusCode: StatusCodes.Status409Conflict);
        });

        kb.MapGet("/reviews", async (string? status, AutoArticleStore store, CancellationToken ct) =>
            status is null or "all" or AutoArticleStore.Pending or AutoArticleStore.Accepted or AutoArticleStore.Rejected
                ? Results.Ok(await store.ListReviewsAsync(status is null or "all" ? null : status, MaxList, ct))
                : BadStatus(status, "pending, accepted, rejected, all"));

        kb.MapPost("/reviews/{id:long}/accept", async (long id, KbActionRequest? request, AutoArticleStore store, KbLearner learner,
            CancellationToken ct) =>
        {
            var review = await store.GetReviewAsync(id, ct);
            if (review is null)
            {
                return Results.NotFound();
            }

            var vector = await learner.EmbedArticleAsync(new QaPair(review.Question, review.Answer), ct);
            return await store.AcceptReviewAsync(id, By(request), vector, ct) is not null
                ? Results.Ok(await store.GetReviewAsync(id, ct))
                : Results.Problem("Review is not pending", statusCode: StatusCodes.Status409Conflict);
        });

        kb.MapPost("/reviews/{id:long}/reject", async (long id, KbActionRequest? request, AutoArticleStore store, CancellationToken ct) =>
            await store.RejectReviewAsync(id, By(request), ct)
                ? Results.Ok(await store.GetReviewAsync(id, ct))
                : await NotFoundOrConflict(store.GetReviewAsync(id, ct), "Review is not pending"));

        return app;
    }

    private static string By(KbActionRequest? request) =>
        request?.By?.Trim() is { Length: > 0 and <= 128 } by ? by : "manager";

    private static IResult BadStatus(string status, string allowed) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { ["status"] = [$"Unknown status {status}; one of {allowed}"] });

    private static async Task<IResult> NotFoundOrConflict<T>(Task<T?> lookup, string conflict) where T : class =>
        await lookup is null ? Results.NotFound() : Results.Problem(conflict, statusCode: StatusCodes.Status409Conflict);
}
