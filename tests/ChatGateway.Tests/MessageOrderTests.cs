using System.Net.Http.Json;
using System.Text.Json;
using ChatGateway.AgentApi;
using ChatGateway.Conversations;
using ChatGateway.Tests.Infrastructure;

namespace ChatGateway.Tests;

// T-513: the client writes while the assistant is still streaming the answer to the previous turn.
// The SSE log keeps the real order of events; the history (client, agent, manager card) keeps the order of turns.
[Collection(PostgresCollection.Name)]
public sealed class MessageOrderTests(PostgresFixture postgres) : IAsyncLifetime
{
    private readonly GatewayFactory _factory = new(postgres);
    private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _streaming = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly string _ticketId = "H-" + Guid.NewGuid().ToString("N")[..8];

    public Task InitializeAsync()
    {
        // "первый" streams a delta and then waits until the test lets it finish.
        _factory.Agent.Script = async (request, send, ct) =>
        {
            if (request.Text.StartsWith("первый", StringComparison.Ordinal))
            {
                await send(new AgentEvent("text-delta", Text: "Отвечаю"));
                _streaming.TrySetResult();
                await _release.Task.WaitAsync(ct);
                if (request.Text.Contains("менеджер", StringComparison.Ordinal))
                {
                    await send(new AgentEvent("handoff", TicketId: _ticketId, Reason: "no_price", Text: "Передаю менеджеру"));
                }

                await send(new AgentEvent("message", Text: "Ответ на первый"));
                return;
            }

            await FakeAgent.Echo(request, send, ct);
        };
        return Task.CompletedTask;
    }

    public async Task DisposeAsync() => await _factory.DisposeAsync();

    [Fact]
    public async Task Message_sent_during_a_turn_goes_after_the_answer_to_that_turn()
    {
        var (client, conversation) = await _factory.StartConversationAsync();
        var url = $"/api/conversations/{conversation.Id}";
        await using var sse = await SseStream.OpenAsync(client, $"{url}/events");

        var first = await SendAsync(client, url, "первый вопрос");
        await _streaming.Task.WaitAsync(TimeSpan.FromSeconds(15));
        var second = await SendAsync(client, url, "второй вопрос");
        _release.SetResult();

        var events = await sse.ReadTurnsAsync(2);

        // The event log is untouched: ids are gap-free, the second user message is logged before the first answer.
        Assert.Equal(Enumerable.Range(1, events.Count).Select(i => (long)i), events.Select(e => e.Id));
        var messages = events.Where(e => e.Type == "message").Select(e => (e.Role, e.Data.GetProperty("turnId").GetGuid())).ToList();
        Assert.Equal([("user", first), ("user", second), ("assistant", first), ("assistant", second)], messages);

        // History is in turn order.
        var history = (await client.GetFromJsonAsync<HistoryResponse>($"{url}/messages", ChatJson.Options))!;
        Assert.Equal(
            [("user", "первый вопрос"), ("assistant", "Ответ на первый"), ("user", "второй вопрос"), ("assistant", "Эхо: второй вопрос")],
            history.Messages.Select(m => (m.Role, m.Text)));
        Assert.Equal(events[^1].Id, history.LastEventId);

        // The agent sees the answer to the first turn when it answers the second.
        var request = _factory.Agent.Requests.Single(r => r.TurnId == second);
        Assert.Equal([("user", "первый вопрос"), ("assistant", "Ответ на первый")], request.History.Select(h => (h.Role, h.Text)));
    }

    [Fact]
    public async Task Manager_card_keeps_turn_order_when_the_client_writes_during_a_handoff()
    {
        var manager = await _factory.ManagerClientAsync();
        var (client, conversation) = await _factory.StartConversationAsync();
        var url = $"/api/conversations/{conversation.Id}";
        await using var sse = await SseStream.OpenAsync(client, $"{url}/events");

        await SendAsync(client, url, "первый, нужен менеджер");
        await _streaming.Task.WaitAsync(TimeSpan.FromSeconds(15));
        await SendAsync(client, url, "жду ответа");
        _release.SetResult();
        await sse.ReadTurnsAsync(1);
        await sse.ReadUntilAsync(e => e.Type == "status" && e.Data.GetProperty("code").GetString() == ChatStatusCodes.WaitingManager);

        var reply = await manager.PostAsJsonAsync($"/api/manager/tickets/{_ticketId}/reply", new { text = "Здравствуйте, смотрю" });
        reply.EnsureSuccessStatusCode();

        string?[] expected = ["первый, нужен менеджер", "Ответ на первый", "жду ответа", "Здравствуйте, смотрю"];
        var card = await manager.GetFromJsonAsync<JsonElement>($"/api/manager/tickets/{_ticketId}");
        Assert.Equal(expected, card.GetProperty("messages").EnumerateArray().Select(m => m.GetProperty("text").GetString()));

        var history = (await client.GetFromJsonAsync<HistoryResponse>($"{url}/messages", ChatJson.Options))!;
        Assert.Equal(expected, history.Messages.Select(m => m.Text));
    }

    private static async Task<Guid> SendAsync(HttpClient client, string url, string text)
    {
        var response = await client.PostAsJsonAsync($"{url}/messages", new { text });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<SendMessageResponse>())!.MessageId;
    }
}
