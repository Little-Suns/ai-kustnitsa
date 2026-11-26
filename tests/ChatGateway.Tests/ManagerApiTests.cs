using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ChatGateway.AgentApi;
using ChatGateway.Conversations;
using ChatGateway.Tests.Infrastructure;

namespace ChatGateway.Tests;

// Manager API (docs/manager-api.md) against FakeAgent: auth, queue, replies into the chat, return to the agent, metrics.
[Collection(PostgresCollection.Name)]
public sealed class ManagerApiTests(PostgresFixture postgres) : IAsyncLifetime
{
    private readonly GatewayFactory _factory = new(postgres);
    private readonly string _ticketId = "H-" + Guid.NewGuid().ToString("N")[..8];

    public Task InitializeAsync()
    {
        _factory.Agent.Script = async (request, send, _) =>
        {
            if (request.Text.Contains("без цены", StringComparison.Ordinal))
            {
                await send(new AgentEvent("handoff", TicketId: _ticketId, Reason: "no_price", Text: "Вопрос передан менеджеру",
                    Summary: "Нет цены: MDaemon на 500 пользователей",
                    Slots: new System.Text.Json.Nodes.JsonObject { ["users"] = "500" }));
                await send(new AgentEvent("message", Text: $"Цену уточнит менеджер, обращение {_ticketId}.",
                    Attachments: [new ChatAttachment("КП № 7.pdf", "/api/quotes/7.pdf", "application/pdf")]));
                return;
            }

            // Echo attaches a PDF to every answer; a dialog without quotes needs a plain answer.
            if (request.Text.StartsWith("Просто ", StringComparison.Ordinal))
            {
                await send(new AgentEvent("message", Text: $"Ответ: {request.Text}"));
                return;
            }

            if (request.Text.Contains("сделайте КП", StringComparison.Ordinal))
            {
                await send(new AgentEvent("message", Text: "КП готово.",
                    Attachments: [new ChatAttachment("КП № 9.pdf", "/api/quotes/9.pdf", "application/pdf")]));
                return;
            }

            await FakeAgent.Echo(request, send, CancellationToken.None);
        };
        return Task.CompletedTask;
    }

    public async Task DisposeAsync() => await _factory.DisposeAsync();

    [Fact]
    public async Task Manager_api_requires_a_session()
    {
        var anonymous = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/manager/tickets")).StatusCode);

        var wrong = await anonymous.PostAsJsonAsync("/api/manager/login", new { login = "manager", password = "nope" });
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);

        anonymous.DefaultRequestHeaders.Authorization = new("Bearer", "forged.token");
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/manager/tickets")).StatusCode);

        // The cookie set by login works without the bearer header.
        var browser = _factory.CreateClient();
        var login = await browser.PostAsJsonAsync("/api/manager/login",
            new { login = GatewayFactory.ManagerLogin, password = GatewayFactory.ManagerPassword });
        login.EnsureSuccessStatusCode();
        Assert.Contains(login.Headers.GetValues("Set-Cookie"), c => c.StartsWith("manager_session=", StringComparison.Ordinal));
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/api/manager/tickets")).StatusCode);
    }

    [Fact]
    public async Task Handoff_ticket_manager_reply_return_to_agent()
    {
        var manager = await _factory.ManagerClientAsync();
        var (client, conversation) = await _factory.StartConversationAsync();
        var url = $"/api/conversations/{conversation.Id}";
        await using var sse = await SseStream.OpenAsync(client, $"{url}/events");

        // 1. The agent hands the dialog off: the ticket is in the queue with summary and slots.
        await client.PostAsJsonAsync($"{url}/messages", new { text = "MDaemon на 500 пользователей без цены" });
        await sse.ReadTurnsAsync(1);

        var list = await manager.GetFromJsonAsync<JsonElement>("/api/manager/tickets?status=open&reason=no_price&sort=newest&limit=200");
        var ticket = list.GetProperty("items").EnumerateArray().Single(t => t.GetProperty("ticketId").GetString() == _ticketId);
        Assert.Equal(conversation.Id, ticket.GetProperty("conversationId").GetGuid());
        Assert.Equal("Нет цены: MDaemon на 500 пользователей", ticket.GetProperty("summary").GetString());
        Assert.Equal("500", ticket.GetProperty("slots").GetProperty("users").GetString());
        Assert.True(ticket.GetProperty("awaitingManager").GetBoolean());
        Assert.True(list.GetProperty("counts").GetProperty("open").GetInt32() >= 1);

        // 2. The client writes again: the agent is not called, the message waits for the manager.
        var agentCalls = _factory.Agent.Requests.Count;
        await client.PostAsJsonAsync($"{url}/messages", new { text = "А когда ответите?" });
        var waiting = (await sse.ReadUntilAsync(e => e.Type == "status")).Last();
        Assert.Equal(ChatStatusCodes.WaitingManager, waiting.Data.GetProperty("code").GetString());
        Assert.Equal(agentCalls, _factory.Agent.Requests.Count);

        // 3. Card: the whole dialog, quotes from attachments, the agent journal as is.
        _factory.Agent.Journal = """{"conversationId":"x","turns":[{"turnId":"t","toolCalls":[{"tool":"pick_offer"}],"sources":["https://store.softline.ru/a/"]}]}""";
        var card = await manager.GetFromJsonAsync<JsonElement>($"/api/manager/tickets/{_ticketId}");
        Assert.Equal(["user", "assistant", "user"], card.GetProperty("messages").EnumerateArray().Select(m => m.GetProperty("role").GetString()));
        Assert.Equal("/api/quotes/7.pdf", card.GetProperty("quotes")[0].GetProperty("url").GetString());
        Assert.Equal("pick_offer", card.GetProperty("journal").GetProperty("turns")[0].GetProperty("toolCalls")[0].GetProperty("tool").GetString());

        // 4. Take and reply: the answer comes to the client over SSE, signed by the manager.
        (await manager.PostAsJsonAsync($"/api/manager/tickets/{_ticketId}/take", new { name = "Анна" })).EnsureSuccessStatusCode();
        var reply = await manager.PostAsJsonAsync($"/api/manager/tickets/{_ticketId}/reply", new { text = "Цена 120 000 ₽, счёт пришлю.", name = "Анна" });
        reply.EnsureSuccessStatusCode();
        Assert.Equal("answered", (await reply.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("ticket").GetProperty("status").GetString());

        var managerMessage = (await sse.ReadUntilAsync(e => e.Type == "message" && e.Role == "manager")).Last();
        Assert.Equal("Цена 120 000 ₽, счёт пришлю.", managerMessage.Data.GetProperty("text").GetString());
        Assert.Equal("manager", managerMessage.Data.GetProperty("author").GetProperty("role").GetString());
        Assert.Equal("Анна", managerMessage.Data.GetProperty("author").GetProperty("name").GetString());

        var history = await client.GetFromJsonAsync<HistoryResponse>($"{url}/messages", ChatJson.Options);
        Assert.Equal("Анна", history!.Messages[^1].Author?.Name);

        // 5. The client answers the manager: the ticket needs attention again.
        await client.PostAsJsonAsync($"{url}/messages", new { text = "Спасибо!" });
        await sse.ReadUntilAsync(e => e.Type == "status");
        var afterClient = await manager.GetFromJsonAsync<JsonElement>($"/api/manager/tickets/{_ticketId}");
        Assert.Equal("in_progress", afterClient.GetProperty("ticket").GetProperty("status").GetString());
        Assert.True(afterClient.GetProperty("ticket").GetProperty("awaitingManager").GetBoolean());

        // 6. Back to the agent: the next message is a turn again, with the manager's answer in the history.
        var back = await manager.PostAsJsonAsync($"/api/manager/tickets/{_ticketId}/return", new { });
        back.EnsureSuccessStatusCode();
        Assert.Equal("returned_to_agent", (await back.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("ticket").GetProperty("status").GetString());

        await client.PostAsJsonAsync($"{url}/messages", new { text = "Ещё вопрос" });
        var answer = (await sse.ReadTurnsAsync(1)).Last();
        Assert.Equal("Эхо: Ещё вопрос", answer.Data.GetProperty("text").GetString());
        var turn = _factory.Agent.Requests.Last();
        Assert.Contains(turn.History, h => h.Role == "manager" && h.Text == "Цена 120 000 ₽, счёт пришлю.");

        // 7. A finished ticket accepts no more replies.
        var late = await manager.PostAsJsonAsync($"/api/manager/tickets/{_ticketId}/reply", new { text = "Ещё" });
        Assert.Equal(HttpStatusCode.Conflict, late.StatusCode);
    }

    [Fact]
    public async Task Close_with_text_sends_it_and_frees_the_dialog()
    {
        var manager = await _factory.ManagerClientAsync();
        var (client, conversation) = await _factory.StartConversationAsync();
        var url = $"/api/conversations/{conversation.Id}";
        await using var sse = await SseStream.OpenAsync(client, $"{url}/events");
        await client.PostAsJsonAsync($"{url}/messages", new { text = "без цены" });
        await sse.ReadTurnsAsync(1);

        var close = await manager.PostAsJsonAsync($"/api/manager/tickets/{_ticketId}/close", new { text = "Вопрос решён, всего доброго!" });
        close.EnsureSuccessStatusCode();
        var body = await close.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("closed", body.GetProperty("ticket").GetProperty("status").GetString());
        Assert.NotEqual(JsonValueKind.Null, body.GetProperty("ticket").GetProperty("closedAt").ValueKind);
        Assert.Equal("Менеджер", body.GetProperty("message").GetProperty("author").GetProperty("name").GetString());
        var closed = (await sse.ReadUntilAsync(e => e.Type == "message" && e.Role == "manager")).Last();
        Assert.Equal("Вопрос решён, всего доброго!", closed.Data.GetProperty("text").GetString());

        Assert.Equal(HttpStatusCode.NotFound, (await manager.GetAsync("/api/manager/tickets/H-nope")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await manager.GetAsync("/api/manager/tickets?status=bogus")).StatusCode);
    }

    [Fact]
    public async Task Metrics_count_dialogs_tickets_reasons_and_agent_usage()
    {
        var manager = await _factory.ManagerClientAsync();
        foreach (var text in new[] { "без цены", "Нужен антивирус" })
        {
            var (client, conversation) = await _factory.StartConversationAsync();
            var url = $"/api/conversations/{conversation.Id}";
            await using var sse = await SseStream.OpenAsync(client, $"{url}/events");
            await client.PostAsJsonAsync($"{url}/messages", new { text });
            await sse.ReadTurnsAsync(1);
        }

        _factory.Agent.Stats = """
            {"from":"2026-11-26T00:00:00Z","to":"2026-11-27T00:00:00Z","turns":10,"conversations":2,"inputTokens":9000,
             "outputTokens":1000,"totalTokens":10000,"cost":0.42,"quotesCreated":4,"handoffs":1,"handoffReasons":{"no_price":1}}
            """;
        var metrics = await manager.GetFromJsonAsync<JsonElement>("/api/manager/metrics");

        var conversations = metrics.GetProperty("conversations").GetInt32();
        var handedOff = metrics.GetProperty("handedOff").GetInt32();
        Assert.True(conversations >= 2 && handedOff >= 1 && handedOff < conversations, $"{handedOff}/{conversations}");
        Assert.True(metrics.GetProperty("handoffReasons").GetProperty("no_price").GetInt32() >= 1);
        Assert.Equal(4, metrics.GetProperty("quotesCreated").GetInt32());
        Assert.Equal(10000, metrics.GetProperty("tokens").GetProperty("total").GetInt64());
        Assert.Equal(0.42m, metrics.GetProperty("cost").GetDecimal());
        // Without a person: dialogs that ended without a ticket (ConversationEndTests ends them); none may have ended yet.
        var ended = metrics.GetProperty("ended").GetInt32();
        var closedWithoutHuman = metrics.GetProperty("closedWithoutHuman").GetInt32();
        Assert.InRange(closedWithoutHuman, 0, ended);
        var share = metrics.GetProperty("withoutHumanShare");
        if (ended == 0)
        {
            Assert.Equal(JsonValueKind.Null, share.ValueKind);
        }
        else
        {
            Assert.Equal(Math.Round((double)closedWithoutHuman / ended, 4), share.GetDouble());
        }

        var expectedHours = Math.Round((closedWithoutHuman * 10 + 4 * 15) / 60.0, 1);
        Assert.Equal(expectedHours, metrics.GetProperty("savedHours").GetDouble());
        var today = metrics.GetProperty("days").EnumerateArray().Single();
        Assert.True(today.GetProperty("tickets").GetInt32() >= 1);

        Assert.Equal(HttpStatusCode.BadRequest, (await manager.GetAsync("/api/manager/metrics?from=2026-01-01&to=2026-12-31")).StatusCode);
    }

    [Fact]
    public async Task Dialogs_list_has_every_dialog_with_quotes_tickets_and_journal()
    {
        var manager = await _factory.ManagerClientAsync();

        async Task<Guid> DialogAsync(params string[] texts)
        {
            var (client, conversation) = await _factory.StartConversationAsync();
            var url = $"/api/conversations/{conversation.Id}";
            await using var sse = await SseStream.OpenAsync(client, $"{url}/events");
            foreach (var text in texts)
            {
                await client.PostAsJsonAsync($"{url}/messages", new { text });
                await sse.ReadTurnsAsync(1);
            }

            return conversation.Id;
        }

        // The agent answers alone, the agent sends a quote alone, the agent hands off; an empty dialog is not listed.
        var plain = await DialogAsync("Просто нужна почта", "Просто на 20 человек");
        var quoted = await DialogAsync("сделайте КП на почту");
        var handedOff = await DialogAsync("MDaemon без цены");
        var (_, empty) = await _factory.StartConversationAsync();

        async Task<JsonElement[]> ListAsync(string filter) =>
            (await manager.GetFromJsonAsync<JsonElement>($"/api/manager/conversations?filter={filter}&limit=200"))
                .GetProperty("items").EnumerateArray().ToArray();
        static Guid[] Ids(JsonElement[] items) => items.Select(i => i.GetProperty("conversationId").GetGuid()).ToArray();

        var all = await ListAsync("all");
        Assert.Subset(Ids(all).ToHashSet(), new HashSet<Guid> { plain, quoted, handedOff });
        Assert.DoesNotContain(empty.Id, Ids(all));

        var first = all.Single(i => i.GetProperty("conversationId").GetGuid() == plain);
        Assert.Equal(4, first.GetProperty("messageCount").GetInt32());
        Assert.Equal("Просто нужна почта", first.GetProperty("firstUserText").GetString());
        Assert.Equal("Ответ: Просто на 20 человек", first.GetProperty("lastText").GetString());
        Assert.Equal("assistant", first.GetProperty("lastRole").GetString());
        Assert.Equal(0, first.GetProperty("quoteCount").GetInt32());
        Assert.Equal(JsonValueKind.Null, first.GetProperty("ticket").ValueKind);

        // agent: not ended, no active ticket (the handed-off one waits for the manager); tickets: handed off; quotes: with a PDF.
        var agent = Ids(await ListAsync("agent"));
        Assert.Contains(plain, agent);
        Assert.Contains(quoted, agent);
        Assert.DoesNotContain(handedOff, agent);
        var tickets = await ListAsync("tickets");
        Assert.Equal(_ticketId, tickets.Single(i => i.GetProperty("conversationId").GetGuid() == handedOff)
            .GetProperty("ticket").GetProperty("ticketId").GetString());
        Assert.DoesNotContain(plain, Ids(tickets));
        var quotes = Ids(await ListAsync("quotes"));
        Assert.Contains(quoted, quotes);
        Assert.Contains(handedOff, quotes);
        Assert.DoesNotContain(plain, quotes);

        // Dialog card of a dialog the agent handled alone: history, quote, journal.
        _factory.Agent.Journal = """{"conversationId":"x","turns":[{"turnId":"t","toolCalls":[{"tool":"create_quote"}]}]}""";
        var card = await manager.GetFromJsonAsync<JsonElement>($"/api/manager/conversations/{quoted}");
        Assert.Equal(["user", "assistant"], card.GetProperty("messages").EnumerateArray().Select(m => m.GetProperty("role").GetString()));
        Assert.Equal("/api/quotes/9.pdf", card.GetProperty("quotes")[0].GetProperty("url").GetString());
        Assert.Empty(card.GetProperty("tickets").EnumerateArray());
        Assert.Equal(1, card.GetProperty("conversation").GetProperty("quoteCount").GetInt32());
        Assert.Equal("create_quote", card.GetProperty("journal").GetProperty("turns")[0].GetProperty("toolCalls")[0].GetProperty("tool").GetString());

        var handedCard = await manager.GetFromJsonAsync<JsonElement>($"/api/manager/conversations/{handedOff}");
        Assert.Equal(_ticketId, handedCard.GetProperty("tickets")[0].GetProperty("ticketId").GetString());
        Assert.Equal("open", handedCard.GetProperty("conversation").GetProperty("ticket").GetProperty("status").GetString());

        Assert.Equal(HttpStatusCode.NotFound, (await manager.GetAsync($"/api/manager/conversations/{empty.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await manager.GetAsync($"/api/manager/conversations/{Guid.NewGuid()}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await manager.GetAsync("/api/manager/conversations?filter=nope")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _factory.CreateClient().GetAsync("/api/manager/conversations")).StatusCode);
    }
}
