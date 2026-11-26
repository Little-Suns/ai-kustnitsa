using System.Text.Json;
using Knowledge.Indexing;
using Npgsql;

namespace Knowledge.Learning;

/// <summary>Who said a line of a resolved dialog.</summary>
public enum Speaker
{
    Client,
    Manager,
    Agent,
}

/// <summary>
/// A line of the dialog. <see cref="IsSource"/>: knowledge may be taken from it — a manager's answer, or an agent's answer
/// in a turn where search_kb returned fragments. Agent answers built on the catalog only are never a source.
/// </summary>
public sealed record DialogLine(Speaker Speaker, string Text, bool IsSource);

/// <summary>
/// A finished dialog to learn from. <see cref="SourceKey"/> (<c>ticket:H-0001</c> / <c>dialog:{conversationId}</c>) is the
/// idempotency key in <c>knowledge.learn_log</c>.
/// </summary>
public sealed record ResolvedDialog(
    string SourceKey,
    string Kind,
    string SourceRef,
    Guid ConversationId,
    IReadOnlyList<string> Reasons,
    bool QuoteCreated,
    IReadOnlyList<DialogLine> Lines)
{
    public const string TicketKind = "ticket";
    public const string DialogKind = "dialog";

    public bool IsComplaint => Reasons.Contains("complaint");
}

/// <summary>
/// Finds resolved dialogs in the shared database. This is the only place where Knowledge reads other services' schemas,
/// read-only: <c>gateway.tickets</c> / <c>gateway.messages</c> (tickets closed by a manager who answered) and
/// <c>agent.turns</c> / <c>agent.messages</c> / <c>agent.tool_calls</c> / <c>agent.handoffs</c> (agent dialogs without a
/// handoff that went idle; KB-confirmed answers). Missing tables (a service not deployed) are not an error: that source
/// is just empty.
/// </summary>
public sealed class ResolvedDialogSource(ChunkStore store)
{
    public async Task<IReadOnlyList<ResolvedDialog>> FindAsync(LearningOptions o, CancellationToken ct)
    {
        await using var connection = await store.DataSource.OpenConnectionAsync(ct);
        var tables = await ExistingTablesAsync(connection, ct);
        var result = new List<ResolvedDialog>();

        var hasGateway = tables.Contains("gateway.tickets") && tables.Contains("gateway.messages");
        var hasAgent = tables.Contains("agent.turns") && tables.Contains("agent.messages") && tables.Contains("agent.tool_calls")
                       && tables.Contains("agent.handoffs");

        if (hasGateway)
        {
            foreach (var (ticketId, conversationId, closedAt) in await ClosedTicketsAsync(connection, o, ct))
            {
                result.Add(await LoadTicketAsync(connection, ticketId, conversationId, closedAt, hasAgent, ct));
            }
        }

        if (hasAgent)
        {
            foreach (var conversationId in await IdleDialogsAsync(connection, o, ct))
            {
                result.Add(await LoadDialogAsync(connection, conversationId, ct));
            }
        }

        return result;
    }

    private static async Task<HashSet<string>> ExistingTablesAsync(NpgsqlConnection connection, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            SELECT table_schema || '.' || table_name FROM information_schema.tables
            WHERE table_schema IN ('gateway', 'agent')
            """, connection);
        var result = new HashSet<string>(StringComparer.Ordinal);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            result.Add(reader.GetString(0));
        }

        return result;
    }

    private static async Task<List<(string TicketId, Guid ConversationId, DateTimeOffset ClosedAt)>> ClosedTicketsAsync(
        NpgsqlConnection connection, LearningOptions o, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            SELECT t.id, t.conversation_id, t.closed_at
            FROM gateway.tickets t
            WHERE t.status = 'closed'
              AND t.closed_at IS NOT NULL
              AND t.closed_at >= now() - make_interval(days => @lookback)
              AND EXISTS (SELECT 1 FROM gateway.messages m
                          WHERE m.conversation_id = t.conversation_id AND m.role = 'manager' AND m.created_at <= t.closed_at)
              AND NOT EXISTS (SELECT 1 FROM knowledge.learn_log l
                              WHERE l.source_key = 'ticket:' || t.id AND (l.status <> 'failed' OR l.attempts >= @maxAttempts))
            ORDER BY t.closed_at
            LIMIT @batch
            """, connection);
        cmd.Parameters.AddWithValue("lookback", Math.Max(1, o.LookbackDays));
        cmd.Parameters.AddWithValue("maxAttempts", Math.Max(1, o.MaxAttempts));
        cmd.Parameters.AddWithValue("batch", Math.Max(1, o.BatchSize));
        var result = new List<(string, Guid, DateTimeOffset)>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            result.Add((reader.GetString(0), reader.GetGuid(1), reader.GetFieldValue<DateTimeOffset>(2)));
        }

        return result;
    }

    // Agent dialogs without a handoff (those go through tickets), idle for DialogIdleMinutes.
    private static async Task<List<Guid>> IdleDialogsAsync(NpgsqlConnection connection, LearningOptions o, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            SELECT t.conversation_id
            FROM agent.turns t
            WHERE t.created_at >= now() - make_interval(days => @lookback)
            GROUP BY t.conversation_id
            HAVING max(t.created_at) <= now() - make_interval(mins => @idle)
               AND NOT EXISTS (SELECT 1 FROM agent.handoffs h WHERE h.conversation_id = t.conversation_id)
               AND NOT EXISTS (SELECT 1 FROM knowledge.learn_log l
                               WHERE l.source_key = 'dialog:' || t.conversation_id::text
                                 AND (l.status <> 'failed' OR l.attempts >= @maxAttempts))
            ORDER BY max(t.created_at)
            LIMIT @batch
            """, connection);
        cmd.Parameters.AddWithValue("lookback", Math.Max(1, o.LookbackDays));
        cmd.Parameters.AddWithValue("idle", Math.Max(0, o.DialogIdleMinutes));
        cmd.Parameters.AddWithValue("maxAttempts", Math.Max(1, o.MaxAttempts));
        cmd.Parameters.AddWithValue("batch", Math.Max(1, o.BatchSize));
        var result = new List<Guid>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            result.Add(reader.GetGuid(0));
        }

        return result;
    }

    private static async Task<ResolvedDialog> LoadTicketAsync(
        NpgsqlConnection connection, string ticketId, Guid conversationId, DateTimeOffset closedAt, bool hasAgent, CancellationToken ct)
    {
        var confirmed = hasAgent ? await KbConfirmedTurnsAsync(connection, conversationId, ct) : [];
        var quote = hasAgent && await QuoteCreatedAsync(connection, conversationId, ct);

        await using var reasonsCmd = new NpgsqlCommand(
            "SELECT DISTINCT reason FROM gateway.tickets WHERE conversation_id = @c", connection);
        reasonsCmd.Parameters.AddWithValue("c", conversationId);
        var reasons = await ReadStringsAsync(reasonsCmd, ct);

        // History order of the gateway: (turn_event_id, event_id); everything up to the closing of the ticket.
        await using var cmd = new NpgsqlCommand("""
            SELECT role, text, turn_id FROM gateway.messages
            WHERE conversation_id = @c AND created_at <= @closed
            ORDER BY turn_event_id, event_id
            """, connection);
        cmd.Parameters.AddWithValue("c", conversationId);
        cmd.Parameters.AddWithValue("closed", closedAt);
        var lines = new List<DialogLine>();
        await using (var reader = await cmd.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                var role = reader.GetString(0);
                var text = reader.GetString(1);
                var turnId = reader.GetGuid(2);
                lines.Add(role switch
                {
                    "manager" => new DialogLine(Speaker.Manager, text, IsSource: true),
                    "assistant" => new DialogLine(Speaker.Agent, text, confirmed.Contains(turnId)),
                    _ => new DialogLine(Speaker.Client, text, IsSource: false),
                });
            }
        }

        return new ResolvedDialog($"ticket:{ticketId}", ResolvedDialog.TicketKind, ticketId, conversationId, reasons, quote, lines);
    }

    private static async Task<ResolvedDialog> LoadDialogAsync(NpgsqlConnection connection, Guid conversationId, CancellationToken ct)
    {
        var confirmed = await KbConfirmedTurnsAsync(connection, conversationId, ct);
        var quote = await QuoteCreatedAsync(connection, conversationId, ct);

        await using var cmd = new NpgsqlCommand(
            "SELECT role, text, turn_id FROM agent.messages WHERE conversation_id = @c ORDER BY id", connection);
        cmd.Parameters.AddWithValue("c", conversationId);
        var lines = new List<DialogLine>();
        await using (var reader = await cmd.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                var text = reader.GetString(1);
                lines.Add(reader.GetString(0) == "assistant"
                    ? new DialogLine(Speaker.Agent, text, confirmed.Contains(reader.GetGuid(2)))
                    : new DialogLine(Speaker.Client, text, IsSource: false));
            }
        }

        return new ResolvedDialog($"dialog:{conversationId}", ResolvedDialog.DialogKind, conversationId.ToString(), conversationId,
            [], quote, lines);
    }

    // Turns in which search_kb returned at least one fragment: the agent's answer there is backed by the knowledge base.
    private static async Task<HashSet<Guid>> KbConfirmedTurnsAsync(NpgsqlConnection connection, Guid conversationId, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            SELECT turn_id, output FROM agent.tool_calls
            WHERE conversation_id = @c AND tool = 'search_kb' AND status = 'ok'
            """, connection);
        cmd.Parameters.AddWithValue("c", conversationId);
        var result = new HashSet<Guid>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            if (HasKbResults(reader.GetString(1)))
            {
                result.Add(reader.GetGuid(0));
            }
        }

        return result;
    }

    internal static bool HasKbResults(string output)
    {
        try
        {
            using var doc = JsonDocument.Parse(output);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                   && doc.RootElement.TryGetProperty("results", out var results)
                   && results.ValueKind == JsonValueKind.Array
                   && results.GetArrayLength() > 0;
        }
        catch (JsonException)
        {
            // Output cut by Agent:MaxToolOutputChars: a cut answer still had fragments.
            return output.Contains("\"results\":[{", StringComparison.Ordinal);
        }
    }

    private static async Task<bool> QuoteCreatedAsync(NpgsqlConnection connection, Guid conversationId, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            SELECT EXISTS (SELECT 1 FROM agent.tool_calls
                           WHERE conversation_id = @c AND tool = 'create_quote' AND status = 'ok')
            """, connection);
        cmd.Parameters.AddWithValue("c", conversationId);
        return (bool)(await cmd.ExecuteScalarAsync(ct))!;
    }

    private static async Task<List<string>> ReadStringsAsync(NpgsqlCommand cmd, CancellationToken ct)
    {
        var result = new List<string>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            result.Add(reader.GetString(0));
        }

        return result;
    }
}
