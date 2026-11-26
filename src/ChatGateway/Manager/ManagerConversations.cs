using System.Text.Json.Nodes;
using ChatGateway.AgentApi;
using ChatGateway.Conversations;
using ChatGateway.Data;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace ChatGateway.Manager;

// One dialog in the cabinet list: every conversation with at least one message, handed off or not.
// ticket: the latest ticket of the dialog (null — the agent has never handed it off).
// endedAt / endReason: the dialog is over (idle: no messages for Conversations:IdleEndHours); null — still going.
public sealed record ConversationSummaryDto(
    Guid ConversationId,
    DateTimeOffset CreatedAt,
    DateTimeOffset? EndedAt,
    string? EndReason,
    DateTimeOffset LastMessageAt,
    int MessageCount,
    string? FirstUserText,
    string? LastText,
    string? LastRole,
    int QuoteCount,
    TicketDto? Ticket);

// counts: by filter (agent | tickets | quotes | ended | all), regardless of the filter of the request.
public sealed record ConversationListResponse(
    IReadOnlyList<ConversationSummaryDto> Items, int Total, IReadOnlyDictionary<string, int> Counts);

// The dialog card: the same history, quotes and agent journal as the ticket card, plus every ticket of the dialog.
public sealed record ConversationCardResponse(
    ConversationSummaryDto Conversation,
    IReadOnlyList<MessageDto> Messages,
    IReadOnlyList<ChatAttachment> Quotes,
    IReadOnlyList<TicketDto> Tickets,
    JsonNode? Journal);

// All dialogs for the cabinet (docs/manager-api.md, «Диалоги»): the agent journal of a dialog the agent handled alone is
// visible only here.
// EF1002: the SQL text is built only from constants (BaseSql, the where / order fragments picked by a switch); values
// from the request go as parameters {0}, {1}.
#pragma warning disable EF1002
public static class ManagerConversations
{
    public static class Filters
    {
        // Not ended and no active ticket: the agent is answering.
        public const string Agent = "agent";

        // Handed off at least once.
        public const string Tickets = "tickets";

        // At least one quote (PDF) sent to the client.
        public const string Quotes = "quotes";

        // Ended (idle).
        public const string Ended = "ended";

        public const string All = "all";

        public static readonly string[] Values = [Agent, Tickets, Quotes, Ended, All];
    }

    // A quote is a PDF attachment or a link to /api/quotes/ (same rule as the ticket card).
    private const string QuotePath = """'$[*] ? (@.contentType == "application/pdf" || @.url like_regex "/api/quotes/")'""";

    // One row per conversation with messages. Active statuses are inlined: they are constants, not user input.
    private static readonly string BaseSql = $"""
        SELECT c.id AS "ConversationId", c.created_at AS "CreatedAt", c.ended_at AS "EndedAt", c.end_reason AS "EndReason",
               m.last_message_at AS "LastMessageAt", m.message_count AS "MessageCount", m.quote_count AS "QuoteCount",
               (SELECT x.text FROM gateway.messages x WHERE x.conversation_id = c.id AND x.role = 'user'
                ORDER BY x.turn_event_id, x.event_id LIMIT 1) AS "FirstUserText",
               l.text AS "LastText", l.role AS "LastRole",
               t.id AS "TicketId", (t.status IN ({string.Join(", ", TicketStatuses.Active.Select(s => $"'{s}'"))})) AS "HasActiveTicket"
        FROM gateway.conversations c
        JOIN LATERAL (
            SELECT count(*)::int AS message_count, max(x.created_at) AS last_message_at,
                   (count(*) FILTER (WHERE x.attachments IS NOT NULL AND jsonb_path_exists(x.attachments, {QuotePath})))::int AS quote_count
            FROM gateway.messages x WHERE x.conversation_id = c.id
        ) m ON m.message_count > 0
        JOIN LATERAL (
            SELECT x.text, x.role FROM gateway.messages x WHERE x.conversation_id = c.id
            ORDER BY x.turn_event_id DESC, x.event_id DESC LIMIT 1
        ) l ON true
        LEFT JOIN LATERAL (
            SELECT t.id, t.status FROM gateway.tickets t WHERE t.conversation_id = c.id ORDER BY t.created_at DESC LIMIT 1
        ) t ON true
        """;

    private sealed record Row(
        Guid ConversationId,
        DateTimeOffset CreatedAt,
        DateTimeOffset? EndedAt,
        string? EndReason,
        DateTimeOffset LastMessageAt,
        int MessageCount,
        int QuoteCount,
        string? FirstUserText,
        string? LastText,
        string? LastRole,
        string? TicketId,
        bool? HasActiveTicket);

    private sealed record CountsRow(int Agent, int Tickets, int Quotes, int Ended, int All);

    // The agent leads the dialog: it is not over and no manager holds it (a ticket returned to the agent or closed counts
    // as the agent's again, same as the «ведёт ассистент» state of the cabinet).
    private const string AgentWhere = """b."EndedAt" IS NULL AND NOT coalesce(b."HasActiveTicket", false)""";

    public static RouteGroupBuilder MapManagerConversations(this RouteGroupBuilder secured)
    {
        secured.MapGet("/conversations", ListAsync)
            .WithSummary("All dialogs, handed off or not")
            .WithDescription("filter: agent (not ended, no active ticket) | tickets (handed off at least once) | "
                + "quotes (with a quote) | ended (ended as idle) | all (default). sort: updated (default, last message) | newest | oldest.");
        secured.MapGet("/conversations/{conversationId:guid}", GetAsync)
            .WithSummary("Dialog card: history, quotes, tickets, agent journal");
        return secured;
    }

    private static async Task<Results<Ok<ConversationListResponse>, ValidationProblem>> ListAsync(
        GatewayDbContext db, string? filter, string? sort, int? limit, int? offset, CancellationToken ct)
    {
        filter = string.IsNullOrWhiteSpace(filter) ? Filters.All : filter.Trim();
        if (!Filters.Values.Contains(filter))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["filter"] = [$"Unknown filter {filter}; one of {string.Join(", ", Filters.Values)}"],
            });
        }

        var where = filter switch
        {
            Filters.Agent => "WHERE " + AgentWhere,
            Filters.Ended => """WHERE b."EndedAt" IS NOT NULL""",
            Filters.Tickets => """WHERE b."TicketId" IS NOT NULL""",
            Filters.Quotes => """WHERE b."QuoteCount" > 0""",
            _ => "",
        };
        var order = sort switch
        {
            "newest" => """b."CreatedAt" DESC""",
            "oldest" => """b."CreatedAt" """,
            _ => """b."LastMessageAt" DESC""",
        };
        var take = Math.Clamp(limit ?? 50, 1, ManagerEndpoints.MaxListLimit);
        var skip = Math.Max(0, offset ?? 0);

        var rows = await db.Database
            .SqlQueryRaw<Row>($$"""SELECT b.* FROM ({{BaseSql}}) b {{where}} ORDER BY {{order}}, b."ConversationId" LIMIT {0} OFFSET {1}""", take, skip)
            .ToListAsync(ct);
        var counts = await db.Database.SqlQueryRaw<CountsRow>($"""
            SELECT (count(*) FILTER (WHERE {AgentWhere}))::int AS "Agent",
                   (count(*) FILTER (WHERE b."TicketId" IS NOT NULL))::int AS "Tickets",
                   (count(*) FILTER (WHERE b."QuoteCount" > 0))::int AS "Quotes",
                   (count(*) FILTER (WHERE b."EndedAt" IS NOT NULL))::int AS "Ended",
                   count(*)::int AS "All"
            FROM ({BaseSql}) b
            """).SingleAsync(ct);

        var tickets = await LoadTicketsAsync(db, rows.Select(r => r.TicketId), ct);
        var countsMap = new Dictionary<string, int>
        {
            [Filters.Agent] = counts.Agent,
            [Filters.Tickets] = counts.Tickets,
            [Filters.Quotes] = counts.Quotes,
            [Filters.Ended] = counts.Ended,
            [Filters.All] = counts.All,
        };
        return TypedResults.Ok(new ConversationListResponse(
            rows.Select(r => ToDto(r, tickets)).ToList(), countsMap[filter], countsMap));
    }

    private static async Task<Results<Ok<ConversationCardResponse>, NotFound>> GetAsync(
        Guid conversationId, GatewayDbContext db, AgentJournalClient journal, CancellationToken ct)
    {
        var row = await db.Database
            .SqlQueryRaw<Row>($$"""SELECT b.* FROM ({{BaseSql}}) b WHERE b."ConversationId" = {0}""", conversationId)
            .SingleOrDefaultAsync(ct);
        if (row is null)
        {
            return TypedResults.NotFound();
        }

        var (messages, quotes) = await LoadDialogAsync(db, conversationId, ct);
        var tickets = await db.Tickets.AsNoTracking()
            .Where(t => t.ConversationId == conversationId)
            .OrderByDescending(t => t.CreatedAt)
            .ToListAsync(ct);
        var latest = tickets.FirstOrDefault();
        var summary = ToDto(row, latest is null ? new() : new() { [latest.Id] = ManagerEndpoints.ToDto(latest) });

        var agentJournal = await journal.GetJournalAsync(conversationId, ct);
        return TypedResults.Ok(new ConversationCardResponse(
            summary, messages, quotes, tickets.Select(ManagerEndpoints.ToDto).ToList(), agentJournal));
    }

    // History in turn order and the quotes sent in it: shared by the ticket card and the dialog card.
    internal static async Task<(List<MessageDto> Messages, List<ChatAttachment> Quotes)> LoadDialogAsync(
        GatewayDbContext db, Guid conversationId, CancellationToken ct)
    {
        var messages = await db.Messages.AsNoTracking()
            .Where(m => m.ConversationId == conversationId)
            .OrderBy(m => m.TurnEventId).ThenBy(m => m.EventId)
            .ToListAsync(ct);
        var dtos = messages.Select(EventStore.ToDto).ToList();
        var quotes = dtos.SelectMany(m => m.Attachments)
            .Where(a => a.ContentType == "application/pdf" || a.Url.Contains("/api/quotes/", StringComparison.Ordinal))
            .DistinctBy(a => a.Url)
            .ToList();
        return (dtos, quotes);
    }

    private static async Task<Dictionary<string, TicketDto>> LoadTicketsAsync(
        GatewayDbContext db, IEnumerable<string?> ids, CancellationToken ct)
    {
        var wanted = ids.OfType<string>().Distinct().ToList();
        if (wanted.Count == 0)
        {
            return [];
        }

        var tickets = await db.Tickets.AsNoTracking().Where(t => wanted.Contains(t.Id)).ToListAsync(ct);
        return tickets.ToDictionary(t => t.Id, ManagerEndpoints.ToDto);
    }

    private static ConversationSummaryDto ToDto(Row r, Dictionary<string, TicketDto> tickets) => new(
        r.ConversationId,
        r.CreatedAt,
        r.EndedAt,
        r.EndReason,
        r.LastMessageAt,
        r.MessageCount,
        r.FirstUserText,
        r.LastText,
        r.LastRole,
        r.QuoteCount,
        r.TicketId is { } id && tickets.TryGetValue(id, out var t) ? t : null);
}
#pragma warning restore EF1002
