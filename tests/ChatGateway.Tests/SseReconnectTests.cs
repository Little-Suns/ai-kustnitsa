using System.Net.Http.Json;
using ChatGateway.AgentApi;
using ChatGateway.Conversations;
using ChatGateway.Tests.Infrastructure;

namespace ChatGateway.Tests;

// Acceptance: an SSE drop in the middle of a turn and a reconnect with Last-Event-ID lose no events.
[Collection(PostgresCollection.Name)]
public sealed class SseReconnectTests(PostgresFixture postgres) : IAsyncLifetime
{
    private readonly GatewayFactory _factory = new(postgres);
    private readonly TaskCompletionSource _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task InitializeAsync()
    {
        // The turn streams 3 deltas, waits for the gate (the client is disconnected meanwhile), then finishes.
        _factory.Agent.Script = async (_, send, ct) =>
        {
            await send(new AgentEvent("status", Text: "Ищу в каталоге"));
            foreach (var word in new[] { "один", " два", " три" })
            {
                await send(new AgentEvent("text-delta", Text: word));
            }

            await _gate.Task.WaitAsync(ct);
            foreach (var word in new[] { " четыре", " пять", " шесть" })
            {
                await send(new AgentEvent("text-delta", Text: word));
            }

            await send(new AgentEvent("message", Text: "один два три четыре пять шесть"));
        };
        return Task.CompletedTask;
    }

    public async Task DisposeAsync() => await _factory.DisposeAsync();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Reconnect_with_last_event_id_loses_nothing(bool viaHeader)
    {
        var (client, conversation) = await _factory.StartConversationAsync();
        var url = $"/api/conversations/{conversation.Id}";

        // 1. Listen until the third delta, then drop the connection mid-turn.
        var sse = await SseStream.OpenAsync(client, $"{url}/events");
        await client.PostAsJsonAsync($"{url}/messages", new { text = "Привет" });
        var beforeDrop = await sse.ReadUntilAsync(e => e.Type == "text-delta" && e.Data.GetProperty("text").GetString() == " три");
        await sse.DisposeAsync();

        // 2. The rest of the turn happens while nobody is listening.
        _gate.SetResult();
        await WaitForAnswerAsync(client, url);

        // 3. Reconnect from the last seen id: exactly the missing tail, no gaps, no duplicates.
        var lastSeen = beforeDrop[^1].Id;
        await using var resumed = viaHeader
            ? await SseStream.OpenAsync(client, $"{url}/events", lastEventId: lastSeen)
            : await SseStream.OpenAsync(client, $"{url}/events?lastEventId={lastSeen}");
        var afterReconnect = await resumed.ReadTurnsAsync(1);

        var combined = beforeDrop.Concat(afterReconnect).ToList();
        Assert.Equal(Enumerable.Range(1, combined.Count).Select(i => (long)i), combined.Select(e => e.Id));
        Assert.Equal(lastSeen + 1, afterReconnect[0].Id);

        var text = string.Concat(combined.Where(e => e.Type == "text-delta").Select(e => e.Data.GetProperty("text").GetString()));
        Assert.Equal("один два три четыре пять шесть", text);
        Assert.Equal("один два три четыре пять шесть", combined[^1].Data.GetProperty("text").GetString());

        // A full replay from scratch returns the very same log.
        await using var replay = await SseStream.OpenAsync(client, $"{url}/events", lastEventId: 0);
        var full = await replay.ReadTurnsAsync(1);
        Assert.Equal(combined.Select(e => (e.Id, e.Type, e.Data.GetRawText())), full.Select(e => (e.Id, e.Type, e.Data.GetRawText())));
    }

    [Fact]
    public async Task History_then_events_from_its_last_event_id_has_no_gaps()
    {
        _gate.SetResult();
        var (client, conversation) = await _factory.StartConversationAsync();
        var url = $"/api/conversations/{conversation.Id}";
        await client.PostAsJsonAsync($"{url}/messages", new { text = "Первый" });
        await WaitForAnswerAsync(client, url);

        // Page reload: the widget loads history, then subscribes from history.lastEventId.
        var history = (await client.GetFromJsonAsync<HistoryResponse>($"{url}/messages"))!;
        await using var sse = await SseStream.OpenAsync(client, $"{url}/events?lastEventId={history.LastEventId}");
        await client.PostAsJsonAsync($"{url}/messages", new { text = "Второй" });
        var events = await sse.ReadTurnsAsync(1);

        Assert.Equal(history.LastEventId + 1, events[0].Id);
        Assert.Equal("Второй", events[0].Data.GetProperty("text").GetString());
    }

    private static async Task WaitForAnswerAsync(HttpClient client, string url)
    {
        for (var i = 0; i < 100; i++)
        {
            var history = await client.GetFromJsonAsync<HistoryResponse>($"{url}/messages");
            if (history!.Messages.Count > 0 && history.Messages[^1].Role == ChatRoles.Assistant)
            {
                return;
            }

            await Task.Delay(100);
        }

        throw new TimeoutException("The turn did not finish");
    }
}
