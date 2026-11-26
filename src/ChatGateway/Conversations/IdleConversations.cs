using ChatGateway.Data;
using ChatGateway.Manager;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;
using NpgsqlTypes;

namespace ChatGateway.Conversations;

public sealed class ConversationOptions
{
    public const string Section = "Conversations";

    // A web chat conversation ends after this many hours without messages (and without an active ticket).
    // 0 or less turns ending off.
    public double IdleEndHours { get; set; } = 24;

    // How often the background sweep looks for idle conversations.
    public double IdleSweepMinutes { get; set; } = 5;

    public TimeSpan? IdleEnd => IdleEndHours > 0 ? TimeSpan.FromHours(IdleEndHours) : null;
}

public static class ConversationEndReasons
{
    // No messages for Conversations:IdleEndHours.
    public const string Idle = "idle";
}

// Ending idle web chat conversations (docs/chat-api.md, «Завершение диалога»). A conversation is idle when its last
// message (or its creation, if it has none) is older than the cutoff and it has no active ticket: a dialog that waits for
// a manager never ends by itself. Webim conversations are never ended here — Webim opens and closes its chats itself
// (docs/webim.md), and a Webim chat stays bound to one conversation.
//
// Race with a client message: the update only applies if conversations.last_event_id is still the value seen by the
// candidate scan. Appending an event (EventStore) bumps last_event_id under the row lock, so a message committed after
// the scan makes the row no longer match (Postgres re-checks the WHERE on the new row version), and a message appended
// after the end sees ended_at under the same row lock (ConversationEndpoints.SendMessage) and is refused.
public static class IdleConversations
{
    // EF1002: the SQL text is constants only; values go as parameters.
#pragma warning disable EF1002
    private static readonly string EndSql = $$"""
        UPDATE gateway.conversations c SET ended_at = {0}, end_reason = '{{ConversationEndReasons.Idle}}'
        FROM (
            SELECT x.id, x.last_event_id FROM gateway.conversations x
            WHERE x.ended_at IS NULL AND x.created_at < {1} AND ({2}::uuid IS NULL OR x.id = {2}::uuid)
              AND NOT EXISTS (SELECT 1 FROM gateway.messages m WHERE m.conversation_id = x.id AND m.created_at >= {1})
              AND NOT EXISTS (SELECT 1 FROM gateway.tickets t WHERE t.conversation_id = x.id
                              AND t.status IN ({{string.Join(", ", TicketStatuses.Active.Select(s => $"'{s}'"))}}))
              AND NOT EXISTS (SELECT 1 FROM gateway.webim_chats w WHERE w.conversation_id = x.id)
        ) s
        WHERE c.id = s.id AND c.last_event_id = s.last_event_id AND c.ended_at IS NULL
        """;

    // Ends every idle conversation (conversationId null) or just this one; returns how many were ended.
    public static Task<int> EndIdleAsync(
        GatewayDbContext db, DateTimeOffset now, TimeSpan idle, Guid? conversationId, CancellationToken ct) =>
        db.Database.ExecuteSqlRawAsync(EndSql,
            [now, now - idle, new NpgsqlParameter<Guid?>("id", NpgsqlDbType.Uuid) { TypedValue = conversationId }], ct);
#pragma warning restore EF1002
}

// Periodic sweep: Conversations:IdleSweepMinutes. A client message also ends an idle conversation on the spot
// (ConversationEndpoints.SendMessage), so the behaviour does not depend on when the sweep last ran.
public sealed class IdleConversationSweeper(
    IServiceScopeFactory scopes, IOptions<ConversationOptions> options, TimeProvider time, ILogger<IdleConversationSweeper> logger)
    : BackgroundService
{
    public async Task<int> SweepAsync(CancellationToken ct)
    {
        if (options.Value.IdleEnd is not { } idle)
        {
            return 0;
        }

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var ended = await IdleConversations.EndIdleAsync(db, time.GetUtcNow(), idle, null, ct);
        if (ended > 0)
        {
            logger.LogInformation("Ended {Count} idle conversations (no messages for {Hours} h)", ended, idle.TotalHours);
        }

        return ended;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var period = TimeSpan.FromMinutes(Math.Max(0.05, options.Value.IdleSweepMinutes));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await SweepAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Idle conversation sweep failed; retrying in {Period}", period);
            }

            try
            {
                await Task.Delay(period, time, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
}
