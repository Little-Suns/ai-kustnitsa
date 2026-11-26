using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using ChatGateway.Tests.Infrastructure;
using E2E.Tests.Infrastructure;

namespace E2E.Tests;

// T-502 acceptance: a position without a price → handoff → the ticket is in the queue → the manager's answer reaches the
// client over SSE → the dialog goes back to the agent → the agent answers again. Gateway + real agent (fake model) + Postgres.
[Collection(PostgresCollection.Name)]
public sealed class HandoffScenarioTests(PostgresFixture postgres) : IAsyncLifetime
{
    private AgentHost _agent = null!;
    private GatewayHost _gateway = null!;

    public Task InitializeAsync()
    {
        _agent = new AgentHost(postgres);
        _ = _agent.Server; // migrate the agent schema first: the services share the database
        _gateway = new GatewayHost(postgres, _agent);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await _gateway.DisposeAsync();
        await _agent.DisposeAsync();
    }

    [Fact]
    public async Task No_price_handoff_manager_reply_and_back_to_the_agent()
    {
        _agent.CatalogTool("pick_offer", new
        {
            status = "unavailable", key = "16940", offer_id = 555001, name = "MDaemon Standard 500 users", reason = "Нет цены в фиде",
        });
        _agent.Model(
            Completions.Tool("pick_offer", new { group_id = "16940", slots = new { users = "500" } }),
            Completions.Text("Такой вариант есть в каталоге."));

        var manager = await _gateway.ManagerClientAsync();
        var (client, conversation) = await _gateway.StartConversationAsync();
        var url = $"/api/conversations/{conversation.Id}";
        await using var sse = await SseStream.OpenAsync(client, $"{url}/events");

        // 1. No price → the agent hands off with a ticket number, the client sees it.
        await client.PostAsJsonAsync($"{url}/messages", new { text = "MDaemon Standard на 500 пользователей" });
        var turn = await sse.ReadTurnsAsync(1, timeoutSeconds: 30);
        var handoff = Assert.Single(turn, e => e.Type == "handoff");
        var ticketId = handoff.Data.GetProperty("ticketId").GetString()!;
        Assert.Matches(@"^H-\d{4,}$", ticketId);
        Assert.Contains(ticketId, turn.Last().Data.GetProperty("text").GetString());

        // 2. The ticket is in the manager's queue.
        var list = await manager.GetFromJsonAsync<JsonElement>("/api/manager/tickets?status=open&reason=no_price");
        var ticket = list.GetProperty("items").EnumerateArray().Single(t => t.GetProperty("ticketId").GetString() == ticketId);
        Assert.Equal(conversation.Id, ticket.GetProperty("conversationId").GetGuid());
        Assert.Contains("MDaemon Standard 500 users", ticket.GetProperty("summary").GetString());

        // The card has the agent journal: the pick_offer call with its answer.
        var card = await manager.GetFromJsonAsync<JsonElement>($"/api/manager/tickets/{ticketId}");
        var calls = card.GetProperty("journal").GetProperty("turns")[0].GetProperty("toolCalls");
        Assert.Equal("pick_offer", calls[0].GetProperty("tool").GetString());
        Assert.Contains("unavailable", calls[0].GetProperty("output").GetString());

        // 3. While the dialog is with the manager the agent stays silent.
        var modelCalls = _agent.ModelRequests().Count;
        await client.PostAsJsonAsync($"{url}/messages", new { text = "Жду цену" });
        var waiting = (await sse.ReadUntilAsync(e => e.Type == "status")).Last();
        Assert.Equal("waiting_manager", waiting.Data.GetProperty("code").GetString());

        // 4. The manager answers: the message arrives in the same chat over SSE, signed with the manager's name.
        (await manager.PostAsJsonAsync($"/api/manager/tickets/{ticketId}/reply",
            new { text = "Цена на 500 пользователей — 380 000 ₽, пришлю счёт.", name = "Ольга" })).EnsureSuccessStatusCode();
        var reply = (await sse.ReadUntilAsync(e => e.Type == "message" && e.Role == "manager")).Last();
        Assert.Equal("Ольга", reply.Data.GetProperty("author").GetProperty("name").GetString());
        Assert.Equal(modelCalls, _agent.ModelRequests().Count);

        // 5. Back to the agent: it answers again and sees the manager's answer.
        (await manager.PostAsJsonAsync($"/api/manager/tickets/{ticketId}/return", new { })).EnsureSuccessStatusCode();
        _agent.Model(Completions.Text("Да, менеджер подготовит счёт. Чем ещё помочь?"));
        await client.PostAsJsonAsync($"{url}/messages", new { text = "Спасибо! А счёт когда?" });
        var again = (await sse.ReadTurnsAsync(1, timeoutSeconds: 30)).Last();
        Assert.Equal("assistant", again.Role);
        Assert.Equal("Да, менеджер подготовит счёт. Чем ещё помочь?", again.Data.GetProperty("text").GetString());

        var messages = _agent.ModelRequests()[^1]["messages"]!.AsArray();
        Assert.Contains(messages, m => Content(m).Contains("[Ответ менеджера] Цена на 500 пользователей — 380 000 ₽"));
        Assert.Contains(messages, m => Content(m) == "Жду цену");

        var final = await manager.GetFromJsonAsync<JsonElement>($"/api/manager/tickets/{ticketId}");
        Assert.Equal("returned_to_agent", final.GetProperty("ticket").GetProperty("status").GetString());
    }

    private static string Content(JsonNode? message) => message?["content"] switch
    {
        JsonValue v => v.GetValue<string>(),
        JsonArray parts => string.Concat(parts.Select(p => (string?)p?["text"])),
        _ => "",
    };
}
