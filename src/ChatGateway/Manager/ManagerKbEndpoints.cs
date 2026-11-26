using System.Net.Http.Json;
using Microsoft.Extensions.Options;

namespace ChatGateway.Manager;

public sealed record KbActionBody(string? Name);

/// <summary>
/// Knowledge service's internal API of learned articles (<c>/api/kb/...</c>), passed through as is.
/// Idempotent GETs and guarded POSTs (a repeated hide / accept answers 409): the standard resilience handler is fine.
/// </summary>
public sealed class KnowledgeAdminClient(HttpClient http, ILogger<KnowledgeAdminClient> logger)
{
    public async Task<IResult> ForwardAsync(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(method, path);
            if (body is not null)
            {
                request.Content = JsonContent.Create(body);
            }

            using var response = await http.SendAsync(request, ct);
            var text = await response.Content.ReadAsStringAsync(ct);
            var contentType = response.Content.Headers.ContentType?.ToString() ?? "application/json";
            return Results.Content(text, contentType, statusCode: (int)response.StatusCode);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException { CancellationToken.IsCancellationRequested: false }
                                       or Polly.Timeout.TimeoutRejectedException)
        {
            logger.LogWarning(ex, "Knowledge service is unavailable for {Path}", path);
            return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "База знаний недоступна");
        }
    }
}

/// <summary>
/// «База знаний» of the manager cabinet (docs/manager-api.md, docs/knowledge-learning.md): articles the knowledge service
/// learned from resolved dialogs (rollback = hide) and the queue of answers that contradict the base (accept / reject).
/// Behind the manager's session; the gateway only proxies to the knowledge service.
/// </summary>
public static class ManagerKbEndpoints
{
    public static IEndpointRouteBuilder MapManagerKb(this IEndpointRouteBuilder app)
    {
        var kb = app.MapGroup("/api/manager/kb").WithTags("Manager")
            .AddEndpointFilter<ManagerAuthFilter>()
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        kb.MapGet("/status", (KnowledgeAdminClient k, CancellationToken ct) => k.ForwardAsync(HttpMethod.Get, "/api/kb/status", null, ct))
            .WithSummary("Auto-learning: on/off and counters (active / hidden articles, pending reviews)");
        kb.MapGet("/articles", (string? status, KnowledgeAdminClient k, CancellationToken ct) =>
                k.ForwardAsync(HttpMethod.Get, "/api/kb/articles" + Query(status), null, ct))
            .WithSummary("Articles learned from dialogs")
            .WithDescription("status: active | hidden | all (default).");
        kb.MapPost("/articles/{id:long}/hide", (long id, KbActionBody? body, KnowledgeAdminClient k, IOptions<ManagerOptions> o,
                CancellationToken ct) => k.ForwardAsync(HttpMethod.Post, $"/api/kb/articles/{id}/hide", new { by = By(body, o.Value) }, ct))
            .WithSummary("Roll an article back: it leaves the search at once");
        kb.MapPost("/articles/{id:long}/restore", (long id, KnowledgeAdminClient k, CancellationToken ct) =>
                k.ForwardAsync(HttpMethod.Post, $"/api/kb/articles/{id}/restore", null, ct))
            .WithSummary("Return a hidden article to the search");
        kb.MapGet("/reviews", (string? status, KnowledgeAdminClient k, CancellationToken ct) =>
                k.ForwardAsync(HttpMethod.Get, "/api/kb/reviews" + Query(status), null, ct))
            .WithSummary("Answers that contradict the base")
            .WithDescription("status: pending | accepted | rejected | all (default).");
        kb.MapPost("/reviews/{id:long}/accept", (long id, KbActionBody? body, KnowledgeAdminClient k, IOptions<ManagerOptions> o,
                CancellationToken ct) => k.ForwardAsync(HttpMethod.Post, $"/api/kb/reviews/{id}/accept", new { by = By(body, o.Value) }, ct))
            .WithSummary("Accept the new answer: it becomes an article, a conflicting auto article is hidden");
        kb.MapPost("/reviews/{id:long}/reject", (long id, KbActionBody? body, KnowledgeAdminClient k, IOptions<ManagerOptions> o,
                CancellationToken ct) => k.ForwardAsync(HttpMethod.Post, $"/api/kb/reviews/{id}/reject", new { by = By(body, o.Value) }, ct))
            .WithSummary("Reject the new answer: the base stays as it is");

        return app;
    }

    private static string Query(string? status) =>
        string.IsNullOrWhiteSpace(status) ? "" : "?status=" + Uri.EscapeDataString(status.Trim());

    private static string By(KbActionBody? body, ManagerOptions o) =>
        body?.Name?.Trim() is { Length: > 0 and <= 128 } n ? n : o.Name;
}
