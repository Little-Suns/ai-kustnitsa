using System.Globalization;
using ChatGateway.AgentApi;
using ChatGateway.Conversations;
using ChatGateway.Data;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ChatGateway.Manager;

public sealed class MetricsOptions
{
    public const string Section = "Metrics";

    // Saved hours = (dialogs closed without a person × MinutesPerConversation + quotes × MinutesPerQuote) / 60.
    // Closed without a person: the dialog ended in the period (idle, Conversations:IdleEndHours) and never had a ticket.
    // Manager time a dialog of product selection takes (questions, search, price) when done by hand.
    public double MinutesPerConversation { get; set; } = 10;

    // Manager time to prepare a quote by hand.
    public double MinutesPerQuote { get; set; } = 15;

    // Days are counted in this offset from UTC (Moscow time by default).
    public int UtcOffsetHours { get; set; } = 3;

    public int MaxDays { get; set; } = 92;
}

public sealed record TokenUsage(long Input, long Output, long Total);

public sealed record SavedHoursFormula(double MinutesPerConversation, double MinutesPerQuote, string Text);

public sealed record DayMetrics(DateOnly Date, int Conversations, int Tickets);

// conversations: dialogs with at least one client message in the period; handedOff: dialogs with a ticket opened in the
// period. ended: dialogs that ended in the period; closedWithoutHuman: of them never handed off to a manager;
// withoutHumanShare = closedWithoutHuman / ended. Agent fields are null when the agent is unavailable.
public sealed record MetricsResponse(
    DateOnly From,
    DateOnly To,
    int UtcOffsetHours,
    int Conversations,
    int HandedOff,
    int Tickets,
    int Ended,
    int ClosedWithoutHuman,
    double? WithoutHumanShare,
    IReadOnlyDictionary<string, int> HandoffReasons,
    IReadOnlyDictionary<string, int> TicketsByStatus,
    int? QuotesCreated,
    int? AgentTurns,
    TokenUsage? Tokens,
    decimal? Cost,
    double SavedHours,
    SavedHoursFormula Formula,
    IReadOnlyList<DayMetrics> Days);

public static class ManagerMetrics
{
    private sealed record DayCount(DateOnly Day, int Count);

    public static async Task<Results<Ok<MetricsResponse>, ValidationProblem>> GetAsync(
        string? date, string? from, string? to, GatewayDbContext db, AgentJournalClient agent, IOptions<MetricsOptions> options,
        TimeProvider time, CancellationToken ct)
    {
        var o = options.Value;
        var offset = TimeSpan.FromHours(o.UtcOffsetHours);
        var today = DateOnly.FromDateTime(time.GetUtcNow().ToOffset(offset).DateTime);

        if (!TryDate(date ?? from, today, out var first) || !TryDate(date ?? to, today, out var last))
        {
            return Invalid("Dates are YYYY-MM-DD");
        }

        if (last < first || last.DayNumber - first.DayNumber + 1 > o.MaxDays)
        {
            return Invalid($"Period must be 1..{o.MaxDays} days, from <= to");
        }

        var start = new DateTimeOffset(first.ToDateTime(TimeOnly.MinValue), offset).ToUniversalTime();
        var end = new DateTimeOffset(last.AddDays(1).ToDateTime(TimeOnly.MinValue), offset).ToUniversalTime();

        var conversations = await db.Messages.AsNoTracking()
            .Where(m => m.Role == ChatRoles.User && m.CreatedAt >= start && m.CreatedAt < end)
            .Select(m => m.ConversationId).Distinct().CountAsync(ct);
        var tickets = db.Tickets.AsNoTracking().Where(t => t.CreatedAt >= start && t.CreatedAt < end);
        var ticketCount = await tickets.CountAsync(ct);
        var handedOff = await tickets.Select(t => t.ConversationId).Distinct().CountAsync(ct);
        var reasons = await tickets.GroupBy(t => t.Reason)
            .Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        var statuses = await tickets.GroupBy(t => t.Status)
            .Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);

        // Only a finished dialog is counted as handled without a person: one still going may yet be handed off.
        var endedInPeriod = db.Conversations.AsNoTracking().Where(c => c.EndedAt >= start && c.EndedAt < end);
        var ended = await endedInPeriod.CountAsync(ct);
        var closedWithoutHuman = await endedInPeriod
            .CountAsync(c => !db.Tickets.Any(t => t.ConversationId == c.Id), ct);

        var hours = o.UtcOffsetHours;
        var conversationDays = await db.Database.SqlQuery<DayCount>($"""
            SELECT (created_at AT TIME ZONE 'UTC' + make_interval(hours => {hours}))::date AS "Day",
                   count(DISTINCT conversation_id)::int AS "Count"
            FROM gateway.messages
            WHERE role = 'user' AND created_at >= {start} AND created_at < {end}
            GROUP BY 1
            """).ToDictionaryAsync(d => d.Day, d => d.Count, ct);
        var ticketDays = await db.Database.SqlQuery<DayCount>($"""
            SELECT (created_at AT TIME ZONE 'UTC' + make_interval(hours => {hours}))::date AS "Day", count(*)::int AS "Count"
            FROM gateway.tickets
            WHERE created_at >= {start} AND created_at < {end}
            GROUP BY 1
            """).ToDictionaryAsync(d => d.Day, d => d.Count, ct);
        var days = Enumerable.Range(0, last.DayNumber - first.DayNumber + 1)
            .Select(i => first.AddDays(i))
            .Select(d => new DayMetrics(d, conversationDays.GetValueOrDefault(d), ticketDays.GetValueOrDefault(d)))
            .ToList();

        var stats = await agent.GetStatsAsync(start, end, ct);
        var saved = (closedWithoutHuman * o.MinutesPerConversation + (stats?.QuotesCreated ?? 0) * o.MinutesPerQuote) / 60;

        return TypedResults.Ok(new MetricsResponse(
            first,
            last,
            o.UtcOffsetHours,
            conversations,
            handedOff,
            ticketCount,
            ended,
            closedWithoutHuman,
            ended == 0 ? null : Math.Round((double)closedWithoutHuman / ended, 4),
            reasons,
            statuses,
            stats?.QuotesCreated,
            stats?.Turns,
            stats is null ? null : new TokenUsage(stats.InputTokens, stats.OutputTokens, stats.TotalTokens),
            stats?.Cost,
            Math.Round(saved, 1),
            new SavedHoursFormula(o.MinutesPerConversation, o.MinutesPerQuote,
                "(завершённые диалоги без менеджера × MinutesPerConversation + КП × MinutesPerQuote) / 60"),
            days));
    }

    private static bool TryDate(string? value, DateOnly fallback, out DateOnly result)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            result = fallback;
            return true;
        }

        return DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out result);
    }

    private static ValidationProblem Invalid(string message) =>
        TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["date"] = [message] });
}
