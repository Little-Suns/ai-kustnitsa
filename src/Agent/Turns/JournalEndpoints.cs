using System.Text.Json;
using System.Text.Json.Nodes;
using Agent.Data;
using Agent.Dialog;
using Microsoft.EntityFrameworkCore;

namespace Agent.Turns;

/// <summary>
/// Read-only journal for the manager cabinet (the gateway calls it, docs/manager-api.md): turns and tool calls of a dialog
/// with sources, and usage totals for the dashboard. Internal API, not exposed to clients.
/// </summary>
public static class JournalEndpoints
{
    public static IEndpointRouteBuilder MapJournal(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/dialogs/{conversationId:guid}/journal", GetJournalAsync);
        app.MapGet("/api/stats", GetStatsAsync);
        return app;
    }

    public sealed record ToolCallDto(
        int Step, string Tool, JsonNode? Input, string Output, string Status, long DurationMs, DateTimeOffset CreatedAt);

    public sealed record TurnDto(
        Guid TurnId,
        string UserText,
        string Outcome,
        int Steps,
        int ModelCalls,
        long InputTokens,
        long OutputTokens,
        long TotalTokens,
        decimal? Cost,
        string? Model,
        string? PriceCheck,
        IReadOnlyList<string> Sources,
        string? Error,
        long DurationMs,
        DateTimeOffset CreatedAt,
        IReadOnlyList<ToolCallDto> ToolCalls);

    public sealed record JournalDto(
        Guid ConversationId, JsonNode? State, IReadOnlyList<TurnDto> Turns, long TotalTokens, decimal? Cost);

    public sealed record StatsDto(
        DateTimeOffset From,
        DateTimeOffset To,
        int Turns,
        int Conversations,
        long InputTokens,
        long OutputTokens,
        long TotalTokens,
        decimal Cost,
        int QuotesCreated,
        int Handoffs,
        IReadOnlyDictionary<string, int> HandoffReasons);

    private static async Task<IResult> GetJournalAsync(Guid conversationId, AgentDbContext db, CancellationToken ct)
    {
        var turns = await db.Turns.AsNoTracking()
            .Where(t => t.ConversationId == conversationId)
            .OrderBy(t => t.CreatedAt)
            .ToListAsync(ct);
        var calls = await db.ToolCalls.AsNoTracking()
            .Where(c => c.ConversationId == conversationId)
            .OrderBy(c => c.Id)
            .ToListAsync(ct);
        var state = await db.Dialogs.AsNoTracking()
            .Where(d => d.ConversationId == conversationId)
            .Select(d => d.State)
            .FirstOrDefaultAsync(ct);

        var byTurn = calls.ToLookup(c => c.TurnId);
        var dto = new JournalDto(
            conversationId,
            Parse(state),
            turns.Select(t => new TurnDto(
                t.TurnId, t.UserText, t.Outcome, t.Steps, t.ModelCalls, t.InputTokens, t.OutputTokens, t.TotalTokens, t.Cost,
                t.Model, t.PriceCheck, Sources(t.Sources), t.Error, t.DurationMs, t.CreatedAt,
                byTurn[t.TurnId]
                    .Select(c => new ToolCallDto(c.Step, c.Tool, Parse(c.Input), c.Output, c.Status, c.DurationMs, c.CreatedAt))
                    .ToList())).ToList(),
            turns.Sum(t => t.TotalTokens),
            turns.Any(t => t.Cost is not null) ? turns.Sum(t => t.Cost ?? 0) : null);
        return Results.Json(dto, TurnEvent.Json);
    }

    private static async Task<IResult> GetStatsAsync(DateTimeOffset? from, DateTimeOffset? to, AgentDbContext db,
        CancellationToken ct)
    {
        var end = (to ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var start = (from ?? end.AddDays(-1)).ToUniversalTime();

        var turns = db.Turns.AsNoTracking().Where(t => t.CreatedAt >= start && t.CreatedAt < end);
        var totals = await turns
            .GroupBy(_ => 1)
            .Select(g => new
            {
                Turns = g.Count(),
                Input = g.Sum(t => t.InputTokens),
                Output = g.Sum(t => t.OutputTokens),
                Total = g.Sum(t => t.TotalTokens),
                Cost = g.Sum(t => t.Cost ?? 0),
            })
            .FirstOrDefaultAsync(ct);
        var conversations = await turns.Select(t => t.ConversationId).Distinct().CountAsync(ct);
        var quotes = await db.ToolCalls.AsNoTracking()
            .CountAsync(c => c.CreatedAt >= start && c.CreatedAt < end && c.Tool == ToolNames.CreateQuote && c.Status == "ok", ct);
        var reasons = await db.Handoffs.AsNoTracking()
            .Where(h => h.CreatedAt >= start && h.CreatedAt < end)
            .GroupBy(h => h.Reason)
            .Select(g => new { Reason = g.Key, Count = g.Count() })
            .ToListAsync(ct);

        return Results.Json(new StatsDto(
            start, end, totals?.Turns ?? 0, conversations, totals?.Input ?? 0, totals?.Output ?? 0, totals?.Total ?? 0,
            totals?.Cost ?? 0, quotes, reasons.Sum(r => r.Count), reasons.ToDictionary(r => r.Reason, r => r.Count)),
            TurnEvent.Json);
    }

    private static JsonNode? Parse(string? json)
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
            return JsonValue.Create(json);
        }
    }

    private static IReadOnlyList<string> Sources(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<List<string>>(json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}
