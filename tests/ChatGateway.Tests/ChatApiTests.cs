using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using ChatGateway.AgentApi;
using ChatGateway.Conversations;
using ChatGateway.Tests.Infrastructure;

namespace ChatGateway.Tests;

[Collection(PostgresCollection.Name)]
public sealed class ChatApiTests(PostgresFixture postgres) : IAsyncLifetime
{
    private readonly GatewayFactory _factory = new(postgres, new Dictionary<string, string?>
    {
        ["Cors:AllowedOrigins:0"] = "https://store.softline.ru",
    });

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await _factory.DisposeAsync();

    [Fact]
    public async Task Full_scenario_create_send_stream_history()
    {
        var (client, conversation) = await _factory.StartConversationAsync();
        Assert.NotEmpty(conversation.Token);
        var url = $"/api/conversations/{conversation.Id}";

        await using var sse = await SseStream.OpenAsync(client, $"{url}/events");
        Assert.Equal("text/event-stream", sse.ContentType);

        var sent = await client.PostAsJsonAsync($"{url}/messages", new { text = "Нужен Microsoft 365 на 10 человек" });
        Assert.Equal(HttpStatusCode.Accepted, sent.StatusCode);
        var accepted = (await sent.Content.ReadFromJsonAsync<SendMessageResponse>())!;

        var events = await sse.ReadTurnsAsync(1);

        Assert.Equal(Enumerable.Range(1, events.Count).Select(i => (long)i), events.Select(e => e.Id));
        Assert.Equal(("message", "user"), (events[0].Type, events[0].Role));
        Assert.Equal(accepted.MessageId, events[0].Data.GetProperty("id").GetGuid());
        Assert.Equal(accepted.EventId, events[0].Id);
        Assert.Equal("status", events[1].Type);
        Assert.Equal("Ищу в каталоге", events[1].Data.GetProperty("text").GetString());

        var final = events[^1];
        Assert.Equal(("message", "assistant"), (final.Type, final.Role));
        Assert.Equal(accepted.MessageId, final.Data.GetProperty("turnId").GetGuid());
        var deltas = events.Where(e => e.Type == "text-delta").Select(e => e.Data.GetProperty("text").GetString());
        Assert.Equal("Эхо: Нужен Microsoft 365 на 10 человек", string.Concat(deltas));
        Assert.Equal(string.Concat(deltas), final.Data.GetProperty("text").GetString());
        Assert.Equal("reply", final.Data.GetProperty("buttons")[0].GetProperty("type").GetString());
        Assert.Equal("kp.pdf", final.Data.GetProperty("attachments")[0].GetProperty("name").GetString());

        // Second turn: the agent gets the previous messages as history.
        await client.PostAsJsonAsync($"{url}/messages", new { text = "А дешевле?" });
        var second = await sse.ReadTurnsAsync(1);
        Assert.Equal(events[^1].Id + 1, second[0].Id);
        var lastRequest = _factory.Agent.Requests.Last();
        Assert.Equal(conversation.Id, lastRequest.ConversationId);
        Assert.Equal(["user", "assistant"], lastRequest.History.Select(h => h.Role));

        var history = (await client.GetFromJsonAsync<HistoryResponse>($"{url}/messages"))!;
        Assert.Equal(["user", "assistant", "user", "assistant"], history.Messages.Select(m => m.Role));
        Assert.Equal("Нужен Microsoft 365 на 10 человек", history.Messages[0].Text);
        Assert.Equal("Повторить", history.Messages[1].Buttons.Single().Label);
        Assert.Equal("application/pdf", history.Messages[1].Attachments.Single().ContentType);
        Assert.Equal(second[^1].Id, history.LastEventId);
    }

    // T-544: the agent's form goes through the stream, is saved with the message and comes back in the history.
    [Fact]
    public async Task Form_of_the_agent_message_reaches_the_stream_and_the_history()
    {
        // A message line exactly as the agent writes it (docs/agent-contract.md).
        const string agentLine = """
            {"type":"message","text":"Уточните, пожалуйста, параметры ниже — или напишите их текстом.",
             "form":{"id":"offer_params","title":"Параметры","submitLabel":"Подобрать","fields":[
               {"id":"license_type","label":"Тип лицензии","type":"select","required":true,
                "options":[{"value":"Полная версия","label":"Полная версия"},{"value":"Продление","label":"Продление"}]},
               {"id":"inn","label":"ИНН","type":"text","required":true,"pattern":"^(\\d{10}|\\d{12})$",
                "error":"ИНН — 10 или 12 цифр","placeholder":"10 или 12 цифр","value":"6678147298"}]}}
            """;
        _factory.Agent.Script = async (_, send, _) =>
            await send(JsonSerializer.Deserialize<AgentEvent>(agentLine, ChatJson.Options)!);

        var (client, conversation) = await _factory.StartConversationAsync();
        var url = $"/api/conversations/{conversation.Id}";
        await using var sse = await SseStream.OpenAsync(client, $"{url}/events");
        await client.PostAsJsonAsync($"{url}/messages", new { text = "Нужен Dr.Web" });

        var final = (await sse.ReadTurnsAsync(1))[^1];
        var form = final.Data.GetProperty("form");
        Assert.Equal("offer_params", form.GetProperty("id").GetString());
        Assert.Equal("Подобрать", form.GetProperty("submitLabel").GetString());
        Assert.Equal("Продление", form.GetProperty("fields")[0].GetProperty("options")[1].GetProperty("label").GetString());

        var history = (await client.GetFromJsonAsync<HistoryResponse>($"{url}/messages"))!;
        Assert.Null(history.Messages[0].Form);
        var saved = history.Messages[1].Form!;
        Assert.Equal(("offer_params", "Параметры"), (saved.Id, saved.Title));
        Assert.Equal(["license_type", "inn"], saved.Fields.Select(f => f.Id));
        Assert.Equal(["Полная версия", "Продление"], saved.Fields[0].Options!.Select(o => o.Value));
        var inn = saved.Fields[1];
        Assert.Equal(("text", true, @"^(\d{10}|\d{12})$", "6678147298"), (inn.Type, inn.Required, inn.Pattern, inn.Value));
        Assert.Equal("ИНН — 10 или 12 цифр", inn.Error);
    }

    [Fact]
    public async Task Turns_of_one_conversation_run_in_order()
    {
        var (client, conversation) = await _factory.StartConversationAsync();
        var url = $"/api/conversations/{conversation.Id}";
        await using var sse = await SseStream.OpenAsync(client, $"{url}/events");

        var ids = new List<Guid>();
        foreach (var text in new[] { "раз", "два", "три" })
        {
            var response = await client.PostAsJsonAsync($"{url}/messages", new { text });
            ids.Add((await response.Content.ReadFromJsonAsync<SendMessageResponse>())!.MessageId);
        }

        var events = await sse.ReadTurnsAsync(3);

        var answers = events.Where(e => e.Type == "message" && e.Role == "assistant").ToList();
        Assert.Equal(ids, answers.Select(a => a.Data.GetProperty("turnId").GetGuid()));
        Assert.Equal(["Эхо: раз", "Эхо: два", "Эхо: три"], answers.Select(a => a.Data.GetProperty("text").GetString()));
    }

    [Fact]
    public async Task Handoff_and_agent_error_are_forwarded()
    {
        var ticketId = "H-" + Guid.NewGuid().ToString("N")[..8];
        _factory.Agent.Script = async (request, send, _) =>
        {
            if (request.Text == "/handoff")
            {
                await send(new AgentEvent("handoff", TicketId: ticketId, Reason: "no_price", Text: "Передано менеджеру"));
                await send(new AgentEvent("message", Text: "Менеджер свяжется с вами"));
            }
            else
            {
                await send(new AgentEvent("error", Code: "llm_unavailable", Message: "Сервис временно недоступен"));
            }
        };

        // Separate conversations: after a handoff the conversation belongs to the manager (ManagerApiTests).
        var events = new List<SseEvent>();
        foreach (var text in new[] { "/handoff", "/error" })
        {
            var (client, conversation) = await _factory.StartConversationAsync();
            var url = $"/api/conversations/{conversation.Id}";
            await using var sse = await SseStream.OpenAsync(client, $"{url}/events");
            await client.PostAsJsonAsync($"{url}/messages", new { text });
            events.AddRange(await sse.ReadTurnsAsync(1));
        }

        var handoff = Assert.Single(events, e => e.Type == "handoff");
        Assert.Equal(ticketId, handoff.Data.GetProperty("ticketId").GetString());
        Assert.Equal("no_price", handoff.Data.GetProperty("reason").GetString());
        var error = Assert.Single(events, e => e.Type == "error");
        Assert.Equal("llm_unavailable", error.Data.GetProperty("code").GetString());
        Assert.Equal("Сервис временно недоступен", error.Data.GetProperty("message").GetString());
    }

    [Theory]
    [InlineData("throw", "agent_unavailable")]
    [InlineData("no-final", "agent_incomplete")]
    public async Task Broken_agent_ends_the_turn_with_error(string mode, string expectedCode)
    {
        _factory.Agent.Script = async (_, send, _) =>
        {
            await send(new AgentEvent("text-delta", Text: "Начал отвечать"));
            if (mode == "throw")
            {
                throw new HttpRequestException("connection reset");
            }
        };
        var (client, conversation) = await _factory.StartConversationAsync();
        var url = $"/api/conversations/{conversation.Id}";
        await using var sse = await SseStream.OpenAsync(client, $"{url}/events");

        await client.PostAsJsonAsync($"{url}/messages", new { text = "Привет" });
        var events = await sse.ReadTurnsAsync(1);

        Assert.Equal("error", events[^1].Type);
        Assert.Equal(expectedCode, events[^1].Data.GetProperty("code").GetString());
        Assert.Equal(TurnRunner.AgentUnavailableMessage, events[^1].Data.GetProperty("message").GetString());
    }

    [Fact]
    public async Task Conversation_endpoints_require_its_token()
    {
        var (_, conversation) = await _factory.StartConversationAsync();
        var (_, other) = await _factory.StartConversationAsync();
        var anonymous = _factory.CreateClient();
        var url = $"/api/conversations/{conversation.Id}/messages";

        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(url)).StatusCode);

        anonymous.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", other.Token);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await anonymous.PostAsJsonAsync(url, new { text = "чужой диалог" })).StatusCode);

        anonymous.DefaultRequestHeaders.Authorization = null;
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync($"{url}?access_token={conversation.Token}")).StatusCode);
        await using var sse = await SseStream.OpenAsync(anonymous,
            $"/api/conversations/{conversation.Id}/events?access_token={conversation.Token}");
        Assert.Equal("text/event-stream", sse.ContentType);

        Assert.Equal(HttpStatusCode.NotFound,
            (await anonymous.GetAsync($"/api/conversations/{Guid.NewGuid()}/messages?access_token={conversation.Token}")).StatusCode);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Empty_message_is_rejected(string text)
    {
        var (client, conversation) = await _factory.StartConversationAsync();

        var response = await client.PostAsJsonAsync($"/api/conversations/{conversation.Id}/messages", new { text });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Too_long_message_is_rejected()
    {
        var (client, conversation) = await _factory.StartConversationAsync();

        var response = await client.PostAsJsonAsync($"/api/conversations/{conversation.Id}/messages",
            new { text = new string('a', 4001) });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData("https://store.softline.ru", true)]
    [InlineData("https://evil.example", false)]
    public async Task Cors_allows_only_configured_origins(string origin, bool allowed)
    {
        var client = _factory.CreateClient();
        var request = new HttpRequestMessage(HttpMethod.Options, "/api/conversations");
        request.Headers.Add("Origin", origin);
        request.Headers.Add("Access-Control-Request-Method", "POST");
        request.Headers.Add("Access-Control-Request-Headers", "authorization,content-type");

        var response = await client.SendAsync(request);

        Assert.Equal(allowed, response.Headers.Contains("Access-Control-Allow-Origin"));
    }

    [Fact]
    public async Task OpenApi_document_describes_chat_api()
    {
        var client = _factory.CreateClient();

        var document = await client.GetStringAsync("/openapi/v1.json");

        Assert.Contains("/api/conversations/{id}/events", document);
        Assert.Contains("/api/conversations/{id}/messages", document);
    }
}
