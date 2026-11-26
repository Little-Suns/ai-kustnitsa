using Npgsql;

namespace Eval;

/// <summary>Agent journal rows of one turn (agent.turns + agent.tool_calls, see docs/agent-contract.md «Журнал»).</summary>
public sealed record JournalTurn(
    Guid TurnId,
    Guid ConversationId,
    string Outcome,
    string? PriceCheck,
    decimal? Cost,
    long TotalTokens,
    long DurationMs,
    IReadOnlyList<JournalToolCall> ToolCalls);

public sealed record JournalToolCall(string Tool, string Input, string Output, string Status);

/// <summary>Reads the agent journal straight from Postgres: the chat API does not expose tool calls or costs.</summary>
public sealed class Journal(string connectionString)
{
    public async Task<Dictionary<Guid, JournalTurn>> LoadAsync(IReadOnlyCollection<Guid> conversationIds, CancellationToken ct)
    {
        var result = new Dictionary<Guid, JournalTurn>();
        if (conversationIds.Count == 0)
        {
            return result;
        }

        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        var ids = conversationIds.ToArray();

        var calls = new Dictionary<Guid, List<JournalToolCall>>();
        await using (var cmd = new NpgsqlCommand(
                         "SELECT turn_id, tool, input::text, output, status FROM agent.tool_calls " +
                         "WHERE conversation_id = ANY(@ids) ORDER BY id", conn))
        {
            cmd.Parameters.AddWithValue("ids", ids);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var turnId = reader.GetGuid(0);
                if (!calls.TryGetValue(turnId, out var list))
                {
                    calls[turnId] = list = [];
                }

                list.Add(new JournalToolCall(reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4)));
            }
        }

        await using (var cmd = new NpgsqlCommand(
                         "SELECT turn_id, conversation_id, outcome, price_check, cost, total_tokens, duration_ms FROM agent.turns " +
                         "WHERE conversation_id = ANY(@ids)", conn))
        {
            cmd.Parameters.AddWithValue("ids", ids);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var turnId = reader.GetGuid(0);
                result[turnId] = new JournalTurn(turnId, reader.GetGuid(1), reader.GetString(2),
                    reader.IsDBNull(3) ? null : reader.GetString(3),
                    reader.IsDBNull(4) ? null : reader.GetDecimal(4),
                    reader.GetInt64(5), reader.GetInt64(6),
                    calls.TryGetValue(turnId, out var list) ? list : []);
            }
        }

        return result;
    }
}
