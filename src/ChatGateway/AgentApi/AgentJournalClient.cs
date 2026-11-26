using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using ChatGateway.Conversations;

namespace ChatGateway.AgentApi;

// Usage totals of the agent for a period: GET /api/stats on the agent.
public sealed record AgentStats(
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
    Dictionary<string, int> HandoffReasons);

// Read-only journal of the agent for the manager cabinet (turns, tool calls, sources, tokens).
// Unlike AgentClient this one is an ordinary client with the standard resilience handler: the calls are idempotent GETs.
public sealed class AgentJournalClient(HttpClient http, ILogger<AgentJournalClient> logger)
{
    // The journal as the agent returns it (passed to the cabinet as is); null when the agent is unavailable.
    public async Task<JsonNode?> GetJournalAsync(Guid conversationId, CancellationToken ct)
    {
        try
        {
            return await http.GetFromJsonAsync<JsonNode>($"/api/dialogs/{conversationId}/journal", ChatJson.Options, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException { CancellationToken.IsCancellationRequested: false }
                                       or Polly.Timeout.TimeoutRejectedException or System.Text.Json.JsonException)
        {
            logger.LogWarning(ex, "Agent journal for {ConversationId} is unavailable", conversationId);
            return null;
        }
    }

    public async Task<AgentStats?> GetStatsAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        var query = $"?from={Uri.EscapeDataString(from.ToString("O", CultureInfo.InvariantCulture))}"
            + $"&to={Uri.EscapeDataString(to.ToString("O", CultureInfo.InvariantCulture))}";
        try
        {
            return await http.GetFromJsonAsync<AgentStats>("/api/stats" + query, ChatJson.Options, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException { CancellationToken.IsCancellationRequested: false }
                                       or Polly.Timeout.TimeoutRejectedException or System.Text.Json.JsonException)
        {
            logger.LogWarning(ex, "Agent stats are unavailable");
            return null;
        }
    }
}
