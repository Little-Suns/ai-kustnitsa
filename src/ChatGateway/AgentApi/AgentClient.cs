using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using ChatGateway.Conversations;

namespace ChatGateway.AgentApi;

// Contract with the agent service: docs/agent-contract.md.
public sealed record AgentTurnRequest(Guid ConversationId, Guid TurnId, string Text, IReadOnlyList<AgentHistoryItem> History);

public sealed record AgentHistoryItem(string Role, string Text);

// One NDJSON line of the turn stream. Which fields are set depends on Type.
public sealed record AgentEvent(
    string Type,
    string? Text = null,
    string? Code = null,
    string? Message = null,
    string? TicketId = null,
    string? Reason = null,
    IReadOnlyList<ChatButton>? Buttons = null,
    IReadOnlyList<ChatAttachment>? Attachments = null,
    string? Summary = null,
    JsonObject? Slots = null,
    ChatForm? Form = null);

public sealed class AgentProtocolException(string message, Exception? inner = null) : Exception(message, inner);

public sealed class AgentOptions
{
    public const string Section = "Agent";

    // Hard limit for one turn (whole stream). The HTTP client itself has no timeout and no retries:
    // a turn is not idempotent and its stream can legitimately run for a long time.
    public int TurnTimeoutSeconds { get; set; } = 180;

    // How many previous messages are sent to the agent with each turn.
    public int HistoryLimit { get; set; } = 30;
}

public sealed class AgentClient(HttpClient http)
{
    public const string TurnsPath = "/api/turns";
    public const string NdjsonMediaType = "application/x-ndjson";

    public async IAsyncEnumerable<AgentEvent> RunTurnAsync(
        AgentTurnRequest request, [EnumeratorCancellation] CancellationToken ct)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, TurnsPath)
        {
            Content = JsonContent.Create(request, options: ChatJson.Options),
        };
        message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(NdjsonMediaType));

        using var response = await http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new AgentProtocolException($"Agent returned {(int)response.StatusCode}");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(stream);
        while (await reader.ReadLineAsync(ct) is { } line)
        {
            if (!string.IsNullOrWhiteSpace(line))
            {
                yield return Parse(line);
            }
        }
    }

    private static AgentEvent Parse(string line)
    {
        try
        {
            var ev = JsonSerializer.Deserialize<AgentEvent>(line, ChatJson.Options);
            return ev is { Type.Length: > 0 } ? ev : throw new AgentProtocolException("Agent event without type");
        }
        catch (JsonException ex)
        {
            throw new AgentProtocolException("Agent sent malformed NDJSON line", ex);
        }
    }
}
