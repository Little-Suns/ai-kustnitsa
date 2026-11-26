using System.Text.Json;
using Agent.Data;
using Agent.Dialog;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Agent.Turns;

// Contract: docs/agent-contract.md. POST /api/turns streams the turn as NDJSON.
public sealed record TurnRequest(Guid ConversationId, Guid TurnId, string Text, IReadOnlyList<TurnHistoryItem>? History);

public sealed record TurnHistoryItem(string Role, string Text);

/// <summary>
/// The dialog turn: loads the dialog state from agent.*, runs <see cref="TurnRunner"/> streaming its events,
/// then saves the state, messages and the journal (turn, tool calls, handoffs).
/// A repeated turnId replays the saved final event instead of running the turn again.
/// </summary>
public static class TurnEndpoint
{
    public static IEndpointRouteBuilder MapTurns(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/turns", HandleAsync);
        return app;
    }

    private static async Task HandleAsync(TurnRequest request, HttpContext http, AgentDbContext db, TurnRunner runner,
        IOptions<AgentOptions> options, ILoggerFactory loggerFactory)
    {
        var logger = loggerFactory.CreateLogger("Agent.Turns");
        var ct = http.RequestAborted;
        var text = (request.Text ?? "").Trim();
        if (text.Length == 0 || request.ConversationId == Guid.Empty || request.TurnId == Guid.Empty)
        {
            http.Response.StatusCode = StatusCodes.Status400BadRequest;
            await http.Response.WriteAsJsonAsync(new { error = "conversationId, turnId and text are required" }, ct);
            return;
        }

        http.Response.ContentType = "application/x-ndjson; charset=utf-8";

        var existing = await db.Turns.AsNoTracking().FirstOrDefaultAsync(t => t.TurnId == request.TurnId, ct);
        if (existing is not null)
        {
            await ReplayAsync(http, existing, options.Value, ct);
            return;
        }

        var started = DateTimeOffset.UtcNow;
        var dialog = await db.Dialogs.FirstOrDefaultAsync(d => d.ConversationId == request.ConversationId, ct);
        if (dialog is null)
        {
            dialog = new DialogRow { ConversationId = request.ConversationId, CreatedAt = started };
            db.Dialogs.Add(dialog);
        }

        var state = DialogState.Parse(dialog.State);

        var history = await LoadHistoryAsync(db, request, options.Value.HistoryLimit, ct);

        // Claim the turn: a concurrent duplicate fails on the primary key and replays.
        var turn = new TurnRow
        {
            TurnId = request.TurnId,
            ConversationId = request.ConversationId,
            UserText = text,
            Outcome = "in_progress",
            CreatedAt = started,
        };
        db.Turns.Add(turn);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            db.ChangeTracker.Clear();
            var other = await db.Turns.AsNoTracking().FirstAsync(t => t.TurnId == request.TurnId, ct);
            await ReplayAsync(http, other, options.Value, ct);
            return;
        }

        TurnOutcome outcome;
        if (await OverDailyBudgetAsync(db, options.Value, ct) is { } spent)
        {
            // The paid key must not be drained on an unattended stand: no model call at all.
            logger.LogError("Daily model budget exceeded ({Spent}): turn {TurnId} refused", spent, request.TurnId);
            outcome = new TurnOutcome
            {
                Outcome = "budget_exceeded",
                Error = "daily budget exceeded: " + spent,
                Final = new ErrorEvent("agent_unavailable", "Консультант сейчас недоступен. Попробуйте, пожалуйста, позже."),
            };
            await EmitAsync(http, outcome.Final, ct);
        }
        else
        {
            outcome = await runner.RunAsync(
                new TurnInput(request.ConversationId, request.TurnId, text, history, state),
                ev => EmitAsync(http, ev, ct),
                ct);
        }

        // Persist even if the client went away: the journal and the state must not depend on the connection.
        try
        {
            await SaveAsync(db, dialog, turn, state, outcome, request, text, started);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to save turn {TurnId}", request.TurnId);
        }
    }

    private static async Task<IReadOnlyList<HistoryItem>> LoadHistoryAsync(AgentDbContext db, TurnRequest request, int limit,
        CancellationToken ct)
    {
        var sent = request.History ?? [];

        // The dialog was with a manager: the gateway transcript has the manager's answers and the client's messages
        // written meanwhile, the agent's own history has neither — the gateway's one is the truth here.
        if (sent.Any(h => h.Role == ManagerRole))
        {
            return FromGateway(sent, limit);
        }

        var own = await db.Messages.AsNoTracking()
            .Where(m => m.ConversationId == request.ConversationId)
            .OrderByDescending(m => m.Id)
            .Take(Math.Max(1, limit))
            .Select(m => new HistoryItem(m.Role, m.Text))
            .ToListAsync(ct);
        if (own.Count > 0)
        {
            own.Reverse();
            return own;
        }

        // A dialog that started before the agent kept its own history: take what the gateway sent.
        return FromGateway(sent, limit);
    }

    public const string ManagerRole = "manager";

    // Manager answers keep their role: TurnRunner gives them to the model as assistant turns marked as the manager's.
    private static List<HistoryItem> FromGateway(IReadOnlyList<TurnHistoryItem> history, int limit) =>
        history
            .Where(h => h.Role is "user" or "assistant" or ManagerRole && !string.IsNullOrWhiteSpace(h.Text))
            .TakeLast(Math.Max(1, limit))
            .Select(h => new HistoryItem(h.Role, h.Text))
            .ToList();

    /// <summary>Tokens / cost of all turns in the last 24 hours when over <see cref="AgentOptions.DailyTokenBudget"/> or
    /// <see cref="AgentOptions.DailyCostBudget"/>; null when within the budget or there is none.</summary>
    private static async Task<string?> OverDailyBudgetAsync(AgentDbContext db, AgentOptions options, CancellationToken ct)
    {
        if (options.DailyTokenBudget <= 0 && options.DailyCostBudget <= 0)
        {
            return null;
        }

        var since = DateTimeOffset.UtcNow.AddHours(-24);
        var spent = await db.Turns.AsNoTracking()
            .Where(t => t.CreatedAt >= since)
            .GroupBy(_ => 1)
            .Select(g => new { Tokens = g.Sum(t => t.TotalTokens), Cost = g.Sum(t => t.Cost) ?? 0m })
            .FirstOrDefaultAsync(ct);
        if (spent is null)
        {
            return null;
        }

        if (options.DailyTokenBudget > 0 && spent.Tokens >= options.DailyTokenBudget)
        {
            return $"{spent.Tokens} tokens of {options.DailyTokenBudget}";
        }

        return options.DailyCostBudget > 0 && spent.Cost >= options.DailyCostBudget
            ? $"cost {spent.Cost} of {options.DailyCostBudget}"
            : null;
    }

    private static async Task SaveAsync(AgentDbContext db, DialogRow dialog, TurnRow turn, DialogState state, TurnOutcome outcome,
        TurnRequest request, string text, DateTimeOffset started)
    {
        var now = DateTimeOffset.UtcNow;
        dialog.State = state.Serialize();
        dialog.UpdatedAt = now;

        turn.Outcome = outcome.Outcome;
        turn.FinalEvent = outcome.Final?.ToJson();
        turn.Steps = outcome.Steps;
        turn.ModelCalls = outcome.ModelCalls;
        turn.InputTokens = outcome.InputTokens;
        turn.OutputTokens = outcome.OutputTokens;
        turn.TotalTokens = outcome.TotalTokens;
        turn.Cost = outcome.Cost;
        turn.Model = outcome.Model;
        turn.PriceCheck = outcome.PriceCheck;
        turn.Sources = JsonSerializer.Serialize(outcome.Sources);
        turn.Error = outcome.Error;
        turn.DurationMs = (long)(now - started).TotalMilliseconds;

        db.ToolCalls.AddRange(outcome.ToolCalls);
        foreach (var handoff in outcome.Handoffs)
        {
            db.Handoffs.Add(new HandoffRow
            {
                TicketId = handoff.TicketId,
                ConversationId = request.ConversationId,
                TurnId = request.TurnId,
                Reason = handoff.Reason,
                Summary = handoff.Summary,
                Slots = JsonSerializer.Serialize(state.Slots, DialogState.Json),
                CreatedAt = now,
            });
        }

        // History of the model: only turns that ended with a message (an error is not part of the dialog).
        if (outcome.Final is MessageEvent message)
        {
            db.Messages.Add(new DialogMessageRow
                { ConversationId = request.ConversationId, TurnId = request.TurnId, Role = "user", Text = text, CreatedAt = started });
            db.Messages.Add(new DialogMessageRow
                { ConversationId = request.ConversationId, TurnId = request.TurnId, Role = "assistant", Text = message.Text, CreatedAt = now });
        }

        await db.SaveChangesAsync(CancellationToken.None);
    }

    private static async Task ReplayAsync(HttpContext http, TurnRow turn, AgentOptions options, CancellationToken ct)
    {
        if (turn.FinalEvent is { Length: > 0 } final)
        {
            await WriteLineAsync(http, final, ct);
            return;
        }

        // Still running only if it is in_progress and younger than the turn timeout (+ room to save); otherwise the
        // turn died with the process or the connection and will never finish.
        var running = turn.Outcome == "in_progress"
                      && DateTimeOffset.UtcNow - turn.CreatedAt < TimeSpan.FromSeconds(Math.Max(5, options.TurnTimeoutSeconds) + 30);
        await SendAsync(http, running
            ? new ErrorEvent("turn_in_progress", "Этот запрос уже обрабатывается.")
            : new ErrorEvent("turn_interrupted", "Ответ на это сообщение прервался — отправьте его, пожалуйста, ещё раз."), ct);
    }

    // A client that went away does not stop the bookkeeping: the runner sees the cancelled token and finishes.
    private static async Task EmitAsync(HttpContext http, TurnEvent ev, CancellationToken ct)
    {
        if (ct.IsCancellationRequested)
        {
            return;
        }

        try
        {
            await SendAsync(http, ev, ct);
        }
        catch (Exception) when (ct.IsCancellationRequested)
        {
        }
    }

    private static Task SendAsync(HttpContext http, TurnEvent ev, CancellationToken ct) => WriteLineAsync(http, ev.ToJson(), ct);

    private static async Task WriteLineAsync(HttpContext http, string json, CancellationToken ct)
    {
        await http.Response.WriteAsync(json + "\n", ct);
        await http.Response.Body.FlushAsync(ct);
    }
}
