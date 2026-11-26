using ChatGateway.Conversations;
using ChatGateway.Data;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ChatGateway.Api;

public static class ConversationEndpoints
{
    public const int MaxMessageLength = 4000;
    public const int MaxHistoryMessages = 500;
    private const int EventBatchSize = 200;

    public static IEndpointRouteBuilder MapConversationApi(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/conversations").WithTags("Conversations");

        api.MapPost("", CreateConversation)
            .RequireRateLimiting(RateLimitPolicies.CreateConversation)
            .WithSummary("Start a conversation")
            .WithDescription("Returns the conversation id and its access token. The token is required by every other "
                + "endpoint: \"Authorization: Bearer <token>\" or \"?access_token=<token>\".");

        var conversation = api.MapGroup("/{id:guid}")
            .AddEndpointFilter<ConversationAuthFilter>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound);

        conversation.MapPost("/messages", SendMessage)
            .RequireRateLimiting(RateLimitPolicies.SendMessage)
            .WithSummary("Send a user message")
            .WithDescription("Saves the message and starts a turn of the agent. The answer arrives via /events. "
                + "429 with Retry-After when the conversation already has too many messages waiting for an answer "
                + "or the assistant is overloaded; the message is not saved then. 409 with code conversation_ended "
                + "when the conversation is over (no messages for Conversations:IdleEndHours): start a new one.")
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        conversation.MapGet("/messages", GetHistory)
            .WithSummary("Message history")
            .WithDescription("Final user and assistant messages. lastEventId — pass it to /events to continue "
                + "from this point without gaps or duplicates. endedAt — when the conversation ended (null: active).");

        conversation.MapGet("/events", StreamEvents)
            .WithSummary("Event stream (SSE)")
            .WithDescription("text/event-stream with events status, text-delta, message, handoff, error. "
                + "Resume with the Last-Event-ID header or ?lastEventId=N. Heartbeat: comment line every 15 s.")
            .Produces(StatusCodes.Status200OK, contentType: "text/event-stream")
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        return app;
    }

    private static async Task<Created<CreateConversationResponse>> CreateConversation(
        GatewayDbContext db, TimeProvider time, CancellationToken ct)
    {
        var token = ConversationToken.Generate();
        var conversation = new Conversation
        {
            Id = Guid.CreateVersion7(),
            TokenHash = ConversationToken.Hash(token),
            CreatedAt = time.GetUtcNow(),
        };
        db.Conversations.Add(conversation);
        await db.SaveChangesAsync(ct);

        return TypedResults.Created(
            $"/api/conversations/{conversation.Id}",
            new CreateConversationResponse(conversation.Id, token, conversation.CreatedAt));
    }

    private static async Task<Results<Accepted<SendMessageResponse>, ValidationProblem, ProblemHttpResult>> SendMessage(
        Guid id, SendMessageRequest request, EventStore events, TurnDispatcher turns, GatewayDbContext db,
        IOptions<ConversationOptions> conversationOptions, TimeProvider time, HttpContext http, CancellationToken ct)
    {
        var text = request.Text?.Trim() ?? "";
        if (text.Length is 0 or > MaxMessageLength)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["text"] = [$"Text must be 1..{MaxMessageLength} characters"],
            });
        }

        // An idle conversation the sweep has not reached yet ends now: the answer does not depend on the sweep timing.
        if (conversationOptions.Value.IdleEnd is { } idle)
        {
            await IdleConversations.EndIdleAsync(db, time.GetUtcNow(), idle, id, ct);
        }

        var endedAt = await db.Conversations.AsNoTracking().Where(c => c.Id == id).Select(c => c.EndedAt).SingleAsync(ct);
        if (endedAt is not null)
        {
            return ConversationEnded(endedAt.Value);
        }

        // The place in the turn queue is taken before the message is saved: a refused message is not in the history.
        using var admission = turns.TryAdmit(id, out var refusal);
        if (admission is null)
        {
            return TooManyTurns(http, refusal);
        }

        var messageId = Guid.CreateVersion7();
        long eventId;
        try
        {
            eventId = await events.AppendMessageAsync(new ChatMessage
            {
                Id = messageId,
                ConversationId = id,
                TurnId = messageId,
                Role = ChatRoles.User,
                Text = text,
                CreatedAt = time.GetUtcNow(),
            }, ct, (tx, c) => EnsureNotEndedAsync(tx, id, c));
        }
        catch (ConversationEndedException ended)
        {
            return ConversationEnded(ended.EndedAt);
        }

        admission.Start(messageId);

        return TypedResults.Accepted($"/api/conversations/{id}/messages", new SendMessageResponse(messageId, eventId));
    }

    // Runs inside the append transaction, after last_event_id was bumped: the conversation row is locked by us, so the
    // sweep either ended it before (seen here, the message is rolled back) or will see the new last_event_id and skip it.
    private static async Task EnsureNotEndedAsync(GatewayDbContext db, Guid id, CancellationToken ct)
    {
        var endedAt = await db.Database.SqlQuery<DateTimeOffset?>(
            $"""SELECT ended_at AS "Value" FROM gateway.conversations WHERE id = {id}""").SingleAsync(ct);
        if (endedAt is not null)
        {
            throw new ConversationEndedException(endedAt.Value);
        }
    }

    private sealed class ConversationEndedException(DateTimeOffset endedAt) : Exception("Conversation ended")
    {
        public DateTimeOffset EndedAt { get; } = endedAt;
    }

    private static ProblemHttpResult ConversationEnded(DateTimeOffset endedAt) =>
        TypedResults.Problem(statusCode: StatusCodes.Status409Conflict,
            title: "Conversation ended",
            detail: "The conversation is over. Start a new one and send the message there.",
            extensions: new Dictionary<string, object?>
            {
                ["code"] = ConversationErrorCodes.ConversationEnded,
                ["endedAt"] = endedAt,
            });

    private static ProblemHttpResult TooManyTurns(HttpContext http, TurnRefusal refusal)
    {
        var busy = refusal == TurnRefusal.ConversationBusy;
        http.Response.Headers.RetryAfter = busy ? "5" : "30";
        return TypedResults.Problem(statusCode: StatusCodes.Status429TooManyRequests,
            title: busy ? "Too many messages waiting for an answer" : "The assistant is overloaded",
            detail: busy ? "Wait for the answers to the previous messages." : "Try again in a minute.");
    }

    private static async Task<Ok<HistoryResponse>> GetHistory(Guid id, GatewayDbContext db, CancellationToken ct)
    {
        var conversation = await db.Conversations.AsNoTracking()
            .Where(c => c.Id == id).Select(c => new { c.LastEventId, c.EndedAt }).SingleAsync(ct);
        var messages = await db.Messages.AsNoTracking()
            .Where(m => m.ConversationId == id)
            .OrderByDescending(m => m.TurnEventId).ThenByDescending(m => m.EventId)
            .Take(MaxHistoryMessages)
            .ToListAsync(ct);
        messages.Reverse();

        return TypedResults.Ok(new HistoryResponse(
            messages.Select(EventStore.ToDto).ToList(), conversation.LastEventId, conversation.EndedAt));
    }

    private static async Task StreamEvents(
        Guid id,
        HttpContext http,
        GatewayDbContext db,
        ConversationNotifier notifier,
        SseConnectionLimiter limiter,
        IOptions<SseOptions> options,
        [FromHeader(Name = "Last-Event-ID")] string? lastEventIdHeader,
        [FromQuery] long? lastEventId)
    {
        var ct = http.RequestAborted;
        using var lease = limiter.TryAcquire(id, RateLimitPolicies.ClientIp(http));
        if (lease is null)
        {
            http.Response.Headers.RetryAfter = "10";
            await TypedResults.Problem(statusCode: StatusCodes.Status429TooManyRequests, title: "Too many open event streams",
                detail: "Close other tabs of this chat and try again.").ExecuteAsync(http);
            return;
        }

        using var subscription = notifier.Subscribe(id);
        var heartbeat = TimeSpan.FromSeconds(Math.Max(1, options.Value.HeartbeatSeconds));
        var last = long.TryParse(lastEventIdHeader, out var fromHeader) ? fromHeader : lastEventId ?? 0;

        http.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
        http.Response.ContentType = "text/event-stream; charset=utf-8";
        http.Response.Headers.CacheControl = "no-cache, no-transform";
        http.Response.Headers["X-Accel-Buffering"] = "no";

        var writer = new StreamWriter(http.Response.Body) { NewLine = "\n" };
        try
        {
            await writer.WriteAsync("retry: 2000\n\n");
            await writer.FlushAsync(ct);

            while (!ct.IsCancellationRequested)
            {
                // Take the signal before reading so an event committed in between wakes us up.
                var signal = subscription.NextAsync();
                var batch = await db.Events.AsNoTracking()
                    .Where(e => e.ConversationId == id && e.Id > last)
                    .OrderBy(e => e.Id)
                    .Take(EventBatchSize)
                    .ToListAsync(ct);

                foreach (var ev in batch)
                {
                    await writer.WriteAsync($"id: {ev.Id}\nevent: {ev.Type}\ndata: {ev.Data}\n\n");
                    last = ev.Id;
                }

                if (batch.Count > 0)
                {
                    await writer.FlushAsync(ct);
                }

                if (batch.Count == EventBatchSize)
                {
                    continue;
                }

                var woke = await Task.WhenAny(signal, Task.Delay(heartbeat, ct));
                if (woke != signal && !ct.IsCancellationRequested)
                {
                    await writer.WriteAsync(": ping\n\n");
                    await writer.FlushAsync(ct);
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Client went away.
        }
        catch (IOException) when (ct.IsCancellationRequested)
        {
        }
    }
}
