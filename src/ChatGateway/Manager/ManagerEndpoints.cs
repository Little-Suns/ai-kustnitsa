using System.Text.Json;
using System.Text.Json.Nodes;
using ChatGateway.AgentApi;
using ChatGateway.Conversations;
using ChatGateway.Api;
using ChatGateway.Data;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ChatGateway.Manager;

public sealed record LoginRequest(string? Login, string? Password);

// The session itself is only in the HttpOnly cookie: a token in the body would be readable by any script on the page.
public sealed record LoginResponse(DateTimeOffset ExpiresAt, string Name);

public sealed record TicketDto(
    string TicketId,
    Guid ConversationId,
    string Status,
    string Reason,
    string Summary,
    JsonNode? Slots,
    string? ManagerName,
    bool AwaitingManager,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? TakenAt,
    DateTimeOffset? AnsweredAt,
    DateTimeOffset? ClosedAt,
    DateTimeOffset? LastClientMessageAt,
    DateTimeOffset? LastManagerMessageAt);

public sealed record TicketListResponse(IReadOnlyList<TicketDto> Items, int Total, IReadOnlyDictionary<string, int> Counts);

// journal: turns of the agent with tool calls, sources and tokens (null when the agent is unavailable).
public sealed record TicketCardResponse(
    TicketDto Ticket,
    IReadOnlyList<MessageDto> Messages,
    IReadOnlyList<ChatAttachment> Quotes,
    IReadOnlyList<TicketDto> OtherTickets,
    JsonNode? Journal);

public sealed record ReplyRequest(string? Text, string? Name);

public sealed record TicketActionRequest(string? Text, string? Name);

public sealed record TicketActionResponse(TicketDto Ticket, MessageDto? Message);

// Manager cabinet API (docs/manager-api.md): queue of handed-off dialogs, replies into the same chat, metrics.
public static class ManagerEndpoints
{
    public const int MaxListLimit = 200;

    public static IEndpointRouteBuilder MapManagerApi(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/manager").WithTags("Manager");

        api.MapPost("/login", Login)
            .RequireRateLimiting(RateLimitPolicies.ManagerLogin)
            .WithSummary("Log in to the manager cabinet")
            .WithDescription("One login/password from the configuration (Manager:Login, Manager:Password). The session is "
                + "an HttpOnly cookie; the body has only its expiry and the manager name.");
        api.MapPost("/logout", Logout).WithSummary("End the session: revoked on the server, cookie cleared");

        var secured = api.MapGroup("").AddEndpointFilter<ManagerAuthFilter>()
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        secured.MapGet("/tickets", ListTickets)
            .WithSummary("Tickets queue")
            .WithDescription("Filters: status, reason (comma-separated). sort: newest (default) | oldest | updated.");
        secured.MapGet("/tickets/{ticketId}", GetTicket)
            .WithSummary("Ticket card: dialog history, summary, slots, quotes, agent journal");
        secured.MapPost("/tickets/{ticketId}/take", Take).WithSummary("Take the ticket (in_progress)");
        secured.MapPost("/tickets/{ticketId}/reply", Reply)
            .WithSummary("Answer the client")
            .WithDescription("The answer goes to the same chat as a message event with role manager and author {role, name}.");
        secured.MapPost("/tickets/{ticketId}/return", ReturnToAgent)
            .WithSummary("Return the dialog to the agent (returned_to_agent); optional text goes to the client first");
        secured.MapPost("/tickets/{ticketId}/close", Close)
            .WithSummary("Close the ticket (closed); optional text goes to the client first");
        secured.MapGet("/metrics", ManagerMetrics.GetAsync)
            .WithSummary("Dashboard metrics for a period")
            .WithDescription("date=YYYY-MM-DD or from/to (local dates, inclusive). Default: today.");

        return app;
    }

    private static Results<Ok<LoginResponse>, ProblemHttpResult> Login(
        LoginRequest request, HttpContext http, IOptions<ManagerOptions> options, TimeProvider time)
    {
        var o = options.Value;
        if (!ManagerAuth.IsConfigured(o))
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status503ServiceUnavailable,
                title: "Manager login is not configured (Manager:Password)");
        }

        if (!ManagerAuth.CheckCredentials(o, request.Login, request.Password))
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Wrong login or password");
        }

        var (token, expires) = ManagerAuth.Issue(o, time.GetUtcNow());
        http.Response.Cookies.Append(ManagerAuth.CookieName, token, new CookieOptions
        {
            HttpOnly = true,
            Secure = http.Request.IsHttps
                || (o.SecureCookie ?? !http.RequestServices.GetRequiredService<IHostEnvironment>().IsDevelopment()),
            SameSite = SameSiteMode.Strict,
            Path = "/api/manager",
            Expires = expires,
        });
        return TypedResults.Ok(new LoginResponse(expires, o.Name));
    }

    // The token stays valid by signature until it expires, so logout records its session id as revoked (a copied cookie
    // stops working too). Expired revocations are cleaned up here — logouts are rare.
    private static async Task<NoContent> Logout(
        HttpContext http, GatewayDbContext db, IOptions<ManagerOptions> options, TimeProvider time, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        if (ManagerAuth.Validate(options.Value, ManagerAuth.Read(http.Request), now) is { } session)
        {
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO gateway.revoked_manager_sessions (session_id, expires_at)
                VALUES ({session.Id}, {session.ExpiresAt})
                ON CONFLICT (session_id) DO NOTHING
                """, ct);
            await db.RevokedManagerSessions.Where(r => r.ExpiresAt < now).ExecuteDeleteAsync(ct);
        }

        http.Response.Cookies.Delete(ManagerAuth.CookieName, new CookieOptions { Path = "/api/manager" });
        return TypedResults.NoContent();
    }

    private static async Task<Results<Ok<TicketListResponse>, ValidationProblem>> ListTickets(
        GatewayDbContext db, string? status, string? reason, string? sort, int? limit, int? offset, CancellationToken ct)
    {
        var statuses = Split(status);
        if (statuses.FirstOrDefault(s => !TicketStatuses.All.Contains(s)) is { } bad)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["status"] = [$"Unknown status {bad}; one of {string.Join(", ", TicketStatuses.All)}"],
            });
        }

        var reasons = Split(reason);
        var query = db.Tickets.AsNoTracking();
        if (statuses.Length > 0)
        {
            query = query.Where(t => statuses.Contains(t.Status));
        }

        if (reasons.Length > 0)
        {
            query = query.Where(t => reasons.Contains(t.Reason));
        }

        var total = await query.CountAsync(ct);
        query = sort switch
        {
            "oldest" => query.OrderBy(t => t.CreatedAt),
            "updated" => query.OrderByDescending(t => t.UpdatedAt),
            _ => query.OrderByDescending(t => t.CreatedAt),
        };
        var items = await query
            .Skip(Math.Max(0, offset ?? 0))
            .Take(Math.Clamp(limit ?? 50, 1, MaxListLimit))
            .ToListAsync(ct);

        var counts = await db.Tickets.AsNoTracking()
            .GroupBy(t => t.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Status, x => x.Count, ct);
        foreach (var s in TicketStatuses.All)
        {
            counts.TryAdd(s, 0);
        }

        return TypedResults.Ok(new TicketListResponse(items.Select(ToDto).ToList(), total, counts));
    }

    private static async Task<Results<Ok<TicketCardResponse>, NotFound>> GetTicket(
        string ticketId, GatewayDbContext db, AgentJournalClient journal, CancellationToken ct)
    {
        var ticket = await db.Tickets.AsNoTracking().FirstOrDefaultAsync(t => t.Id == ticketId, ct);
        if (ticket is null)
        {
            return TypedResults.NotFound();
        }

        var messages = await db.Messages.AsNoTracking()
            .Where(m => m.ConversationId == ticket.ConversationId)
            .OrderBy(m => m.TurnEventId).ThenBy(m => m.EventId)
            .ToListAsync(ct);
        var dtos = messages.Select(EventStore.ToDto).ToList();
        var quotes = dtos.SelectMany(m => m.Attachments)
            .Where(a => a.ContentType == "application/pdf" || a.Url.Contains("/api/quotes/", StringComparison.Ordinal))
            .DistinctBy(a => a.Url)
            .ToList();
        var others = await db.Tickets.AsNoTracking()
            .Where(t => t.ConversationId == ticket.ConversationId && t.Id != ticket.Id)
            .OrderBy(t => t.CreatedAt)
            .ToListAsync(ct);

        var agentJournal = await journal.GetJournalAsync(ticket.ConversationId, ct);
        return TypedResults.Ok(new TicketCardResponse(ToDto(ticket), dtos, quotes, others.Select(ToDto).ToList(), agentJournal));
    }

    private static async Task<Results<Ok<TicketActionResponse>, NotFound, ProblemHttpResult>> Take(
        string ticketId, TicketActionRequest? request, GatewayDbContext db, IOptions<ManagerOptions> options, TimeProvider time,
        CancellationToken ct)
    {
        // One conditional UPDATE: a ticket closed or returned meanwhile by someone else is not reopened.
        var now = time.GetUtcNow();
        var name = Name(request?.Name, options.Value);
        var updated = await db.Tickets
            .Where(t => t.Id == ticketId && TicketStatuses.Active.Contains(t.Status))
            .ExecuteUpdateAsync(u => u
                .SetProperty(t => t.Status, t => t.Status == TicketStatuses.Open ? TicketStatuses.InProgress : t.Status)
                .SetProperty(t => t.ManagerName, name)
                .SetProperty(t => t.TakenAt, t => t.TakenAt ?? now)
                .SetProperty(t => t.UpdatedAt, now), ct);

        var ticket = await db.Tickets.AsNoTracking().FirstOrDefaultAsync(t => t.Id == ticketId, ct);
        if (ticket is null)
        {
            return TypedResults.NotFound();
        }

        return updated == 0 ? NotActive(ticket) : TypedResults.Ok(new TicketActionResponse(ToDto(ticket), null));
    }

    private static async Task<Results<Ok<TicketActionResponse>, NotFound, ProblemHttpResult, ValidationProblem>> Reply(
        string ticketId, ReplyRequest request, GatewayDbContext db, EventStore events, IOptions<ManagerOptions> options,
        TimeProvider time, CancellationToken ct)
    {
        var text = request.Text?.Trim() ?? "";
        if (text.Length is 0 or > Api.ConversationEndpoints.MaxMessageLength)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["text"] = [$"Text must be 1..{Api.ConversationEndpoints.MaxMessageLength} characters"],
            });
        }

        var ticket = await db.Tickets.AsNoTracking().FirstOrDefaultAsync(t => t.Id == ticketId, ct);
        if (ticket is null)
        {
            return TypedResults.NotFound();
        }

        if (!TicketStatuses.IsActive(ticket.Status))
        {
            return NotActive(ticket);
        }

        var message = await SendAsync(events, ticket, text, Name(request.Name, options.Value), TicketStatuses.Answered, time, ct);
        return message is null
            ? NotActive(ticket)
            : TypedResults.Ok(new TicketActionResponse(await ReloadAsync(db, ticketId, ct), message));
    }

    private static Task<Results<Ok<TicketActionResponse>, NotFound, ProblemHttpResult, ValidationProblem>> ReturnToAgent(
        string ticketId, TicketActionRequest? request, GatewayDbContext db, EventStore events, IOptions<ManagerOptions> options,
        TimeProvider time, CancellationToken ct) =>
        FinishAsync(ticketId, TicketStatuses.ReturnedToAgent, request, db, events, options, time, ct);

    private static Task<Results<Ok<TicketActionResponse>, NotFound, ProblemHttpResult, ValidationProblem>> Close(
        string ticketId, TicketActionRequest? request, GatewayDbContext db, EventStore events, IOptions<ManagerOptions> options,
        TimeProvider time, CancellationToken ct) =>
        FinishAsync(ticketId, TicketStatuses.Closed, request, db, events, options, time, ct);

    // returned_to_agent / closed: the dialog goes back to the agent. Optional text is sent to the client first.
    private static async Task<Results<Ok<TicketActionResponse>, NotFound, ProblemHttpResult, ValidationProblem>> FinishAsync(
        string ticketId, string status, TicketActionRequest? request, GatewayDbContext db, EventStore events,
        IOptions<ManagerOptions> options, TimeProvider time, CancellationToken ct)
    {
        var text = request?.Text?.Trim() ?? "";
        if (text.Length > Api.ConversationEndpoints.MaxMessageLength)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["text"] = [$"Text must be up to {Api.ConversationEndpoints.MaxMessageLength} characters"],
            });
        }

        var ticket = await db.Tickets.AsNoTracking().FirstOrDefaultAsync(t => t.Id == ticketId, ct);
        if (ticket is null)
        {
            return TypedResults.NotFound();
        }

        if (!TicketStatuses.IsActive(ticket.Status))
        {
            return NotActive(ticket);
        }

        MessageDto? message = null;
        var name = Name(request?.Name, options.Value);
        if (text.Length > 0)
        {
            message = await SendAsync(events, ticket, text, name, status, time, ct);
            if (message is null)
            {
                return NotActive(ticket);
            }
        }
        else
        {
            var now = time.GetUtcNow();
            var updated = await db.Tickets
                .Where(t => t.Id == ticketId && TicketStatuses.Active.Contains(t.Status))
                .ExecuteUpdateAsync(u => u
                    .SetProperty(t => t.Status, status)
                    .SetProperty(t => t.ClosedAt, now)
                    .SetProperty(t => t.UpdatedAt, now)
                    .SetProperty(t => t.ManagerName, t => t.ManagerName ?? name), ct);
            if (updated == 0)
            {
                return NotActive(ticket);
            }
        }

        return TypedResults.Ok(new TicketActionResponse(await ReloadAsync(db, ticketId, ct), message));
    }

    // Appends the manager message to the conversation (SSE + history) and moves the ticket to `status` in one transaction.
    // Null when the ticket stopped being active meanwhile.
    private static async Task<MessageDto?> SendAsync(EventStore events, Ticket ticket, string text, string name, string status,
        TimeProvider time, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var id = Guid.CreateVersion7();
        var message = new ChatMessage
        {
            Id = id,
            ConversationId = ticket.ConversationId,
            TurnId = id,
            Role = ChatRoles.Manager,
            Text = text,
            AuthorName = name,
            CreatedAt = now,
        };
        var finishing = !TicketStatuses.IsActive(status);
        try
        {
            await events.AppendMessageAsync(message, ct, async (tx, c) =>
            {
                var updated = await tx.Tickets
                    .Where(t => t.Id == ticket.Id && TicketStatuses.Active.Contains(t.Status))
                    .ExecuteUpdateAsync(u => u
                        .SetProperty(t => t.Status, status)
                        .SetProperty(t => t.UpdatedAt, now)
                        .SetProperty(t => t.LastManagerMessageAt, now)
                        .SetProperty(t => t.AnsweredAt, t => t.AnsweredAt ?? now)
                        .SetProperty(t => t.TakenAt, t => t.TakenAt ?? now)
                        .SetProperty(t => t.ClosedAt, t => finishing ? now : t.ClosedAt)
                        .SetProperty(t => t.ManagerName, name), c);
                if (updated == 0)
                {
                    throw new TicketNotActiveException();
                }
            });
        }
        catch (TicketNotActiveException)
        {
            return null;
        }

        return EventStore.ToDto(message);
    }

    private static async Task<TicketDto> ReloadAsync(GatewayDbContext db, string ticketId, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        return ToDto(await db.Tickets.AsNoTracking().SingleAsync(t => t.Id == ticketId, ct));
    }

    private static ProblemHttpResult NotActive(Ticket ticket) =>
        TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "Ticket is not active",
            detail: $"Ticket {ticket.Id} is {ticket.Status}");

    private static string Name(string? requested, ManagerOptions o) =>
        requested?.Trim() is { Length: > 0 and <= 128 } n ? n : o.Name;

    private static string[] Split(string? value) =>
        (value ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public static TicketDto ToDto(Ticket t) => new(
        t.Id,
        t.ConversationId,
        t.Status,
        t.Reason,
        t.Summary,
        ParseSlots(t.Slots),
        t.ManagerName,
        TicketStatuses.IsActive(t.Status)
            && (t.Status == TicketStatuses.Open
                || (t.LastClientMessageAt is { } client && (t.LastManagerMessageAt is not { } manager || client > manager))),
        t.CreatedAt,
        t.UpdatedAt,
        t.TakenAt,
        t.AnsweredAt,
        t.ClosedAt,
        t.LastClientMessageAt,
        t.LastManagerMessageAt);

    private static JsonNode? ParseSlots(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonNode.Parse(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private sealed class TicketNotActiveException() : Exception("Ticket is not active");
}
