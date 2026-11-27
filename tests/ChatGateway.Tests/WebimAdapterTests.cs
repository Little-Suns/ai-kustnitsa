using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ChatGateway.AgentApi;
using ChatGateway.Conversations;
using ChatGateway.Tests.Infrastructure;
using ChatGateway.Webim;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;

namespace ChatGateway.Tests;

// Webim Smart bot 2.0 adapter (docs/webim.md): webhooks in, bot API calls out (WireMock as the Webim account).
[Collection(PostgresCollection.Name)]
public sealed class WebimAdapterTests(PostgresFixture postgres) : IAsyncLifetime
{
    private readonly WebimFake _webim = new();
    private GatewayFactory _factory = null!;

    public Task InitializeAsync()
    {
        _factory = new GatewayFactory(postgres, _webim.Settings());
        _factory.Agent.Script = Script;
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await _factory.DisposeAsync();
        _webim.Dispose();
    }

    private static async Task Script(AgentTurnRequest request, Func<AgentEvent, Task> send, CancellationToken ct)
    {
        if (request.Text.Contains("без цены", StringComparison.Ordinal))
        {
            await send(new AgentEvent("status", Text: "Подбираю вариант…", Code: "picking_offer"));
            await send(new AgentEvent("handoff", TicketId: "H-" + Guid.NewGuid().ToString("N")[..8], Reason: "no_price",
                Summary: "Нет цены"));
            await send(new AgentEvent("message", Text: "Цену уточнит менеджер, передал ваш вопрос."));
            return;
        }

        if (request.Text.Contains("Dr.Web", StringComparison.Ordinal))
        {
            await send(new AgentEvent("message", Text: "Уточните, пожалуйста, параметры ниже.",
                Form: new ChatForm("offer_params", "Параметры",
                [
                    new ChatFormField("license_type", "Тип лицензии", "select", true,
                        [new ChatFormOption("Полная версия", "Полная версия"), new ChatFormOption("Продление", "Продление")]),
                    new ChatFormField("term_months", "Срок", "select", true, [new ChatFormOption("24", "24 мес.")]),
                ], "Подобрать")));
            return;
        }

        await FakeAgent.Echo(request, send, ct);
    }

    // T-544: Webim has no forms — the fields go into the text, the first choice becomes the keyboard.
    [Fact]
    public async Task Form_becomes_text_and_a_keyboard_of_its_first_choice()
    {
        var client = _factory.CreateClient();
        var chatId = WebimFake.NewChatId();
        await WebimFake.PostHookAsync(client, WebimFake.NewChat(chatId));
        await WebimFake.PostHookAsync(client, WebimFake.NewMessage(chatId, WebimFake.VisitorText("Нужен Dr.Web")));

        var calls = await _webim.WaitAsync(chatId, c => c.Any(x => x.Kind == "keyboard"));
        Assert.Equal("Уточните, пожалуйста, параметры ниже.\n\n— Тип лицензии: Полная версия / Продление\n— Срок: 24 мес.",
            calls.Single(c => c.Kind == "operator" && c.Text!.StartsWith("Уточните", StringComparison.Ordinal)).Text);
        var keyboard = calls.Single(c => c.Kind == "keyboard").Body["message"]!["buttons"]!.AsArray();
        Assert.Equal(["Полная версия", "Продление"], keyboard.Select(row => (string?)row![0]!["text"]));

        var turns = _factory.Agent.Requests.Count;
        await WebimFake.PostHookAsync(client, WebimFake.NewMessage(chatId,
            WebimFake.ButtonPress((string)keyboard[1]![0]!["id"]!, "Продление")));
        await _webim.WaitAsync(chatId, c => c.Count(x => x.Kind == "keyboard") == 2); // the echo answer has its own keyboard
        Assert.Equal("Тип лицензии: Продление", _factory.Agent.Requests.Skip(turns).Single().Text);
    }

    [Fact]
    public async Task New_chat_and_message_get_the_agent_answer_as_text_file_and_keyboard()
    {
        var client = _factory.CreateClient();
        var chatId = WebimFake.NewChatId();

        var created = await WebimFake.PostHookAsync(client, WebimFake.NewChat(chatId));
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        Assert.Equal("ok", (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("result").GetString());

        var answered = await WebimFake.PostHookAsync(client, WebimFake.NewMessage(chatId, WebimFake.VisitorText("Нужен Kaspersky на 25 ПК")));
        Assert.Equal(HttpStatusCode.OK, answered.StatusCode);

        var calls = await _webim.WaitAsync(chatId, c => c.Any(x => x.Kind == "keyboard"));
        Assert.All(calls, c => Assert.Equal("Token " + WebimFake.Token, c.Authorization));
        Assert.All(calls, c => Assert.Equal("send_message", c.Method));

        // Greeting first, then the final answer only (no status / text-delta), its PDF and its reply buttons.
        Assert.Equal(["operator", "operator", "file_operator", "keyboard"], calls.Select(c => c.Kind));
        Assert.Equal("Здравствуйте! Чем помочь?", calls[0].Text);
        Assert.Equal("Эхо: Нужен Kaspersky на 25 ПК", calls[1].Text);
        var file = calls[2].Body["message"]!["data"]!;
        Assert.Equal("https://example.test/kp.pdf", (string?)file["url"]);
        Assert.Equal("kp.pdf", (string?)file["name"]);
        Assert.Equal("application/pdf", (string?)file["media_type"]);
        var button = calls[3].Body["message"]!["buttons"]![0]![0]!;
        Assert.Equal("Повторить", (string?)button["text"]);
        var buttonId = (string)button["id"]!;
        Assert.Matches("^[A-Za-z0-9_-]{1,24}$", buttonId);

        // Pressing the button sends the button's reply value as the visitor message, like the widget.
        var turns = _factory.Agent.Requests.Count;
        await WebimFake.PostHookAsync(client, WebimFake.NewMessage(chatId, WebimFake.ButtonPress(buttonId, "Повторить")));
        await _webim.WaitAsync(chatId, c => c.Count(x => x.Kind == "keyboard") == 2);
        var pressed = _factory.Agent.Requests.Skip(turns).Single();
        Assert.Equal("Нужен Kaspersky на 25 ПК", pressed.Text);
        Assert.Contains(pressed.History, h => h.Role == "assistant" && h.Text == "Эхо: Нужен Kaspersky на 25 ПК");
    }

    [Fact]
    public async Task Messages_of_new_chat_make_one_turn_and_a_redelivered_message_is_not_a_second_turn()
    {
        var client = _factory.CreateClient();
        var chatId = WebimFake.NewChatId();
        var messageId = WebimFake.NewMessageId();

        await WebimFake.PostHookAsync(client, WebimFake.NewChat(chatId, WebimFake.VisitorText("Здравствуйте"), WebimFake.VisitorText("Нужен Office")));
        await _webim.WaitAsync(chatId, c => c.Count(x => x.Kind == "keyboard") == 1);
        Assert.Contains(_factory.Agent.Requests, r => r.Text == "Здравствуйте\nНужен Office");

        var message = WebimFake.NewMessage(chatId, WebimFake.VisitorText("Ещё вопрос", messageId));
        await WebimFake.PostHookAsync(client, message);
        await WebimFake.PostHookAsync(client, message);
        await _webim.WaitAsync(chatId, c => c.Count(x => x.Kind == "keyboard") == 2);
        await Task.Delay(500);
        Assert.Single(_factory.Agent.Requests, r => r.Text == "Ещё вопрос");
        Assert.Equal(2, _webim.Calls(chatId).Count(x => x.Kind == "keyboard"));
    }

    [Fact]
    public async Task Handoff_sends_the_answer_then_redirects_to_the_department()
    {
        var client = _factory.CreateClient();
        var chatId = WebimFake.NewChatId();

        await WebimFake.PostHookAsync(client, WebimFake.NewChat(chatId, WebimFake.VisitorText("MDaemon на 500 пользователей без цены")));
        var calls = await _webim.WaitAsync(chatId, c => c.Any(x => x.Method == "redirect_chat"));

        Assert.Equal(["send_message", "send_message", "redirect_chat"], calls.Select(c => c.Method));
        Assert.Equal("Цену уточнит менеджер, передал ваш вопрос.", calls[1].Text);
        Assert.Equal("sales", (string?)calls[2].Body["dep_key"]);

        // The chat is with Webim operators now: nothing more goes to Webim for it.
        await WebimFake.PostHookAsync(client, WebimFake.NewMessage(chatId, WebimFake.VisitorText("Жду")));
        await Task.Delay(1500);
        Assert.Equal(3, _webim.Calls(chatId).Count);
    }

    [Fact]
    public async Task Unknown_department_falls_back_to_the_general_queue()
    {
        _webim.Server.Given(Request.Create().WithPath("/api/bot/v2/redirect_chat").UsingPost()
                .WithBody(new WireMock.Matchers.JsonPartialMatcher("""{"dep_key":"sales"}""")))
            .AtPriority(1)
            .RespondWith(Response.Create().WithStatusCode(200).WithBody("""{"error":"department-not-found"}"""));
        var client = _factory.CreateClient();
        var chatId = WebimFake.NewChatId();

        await WebimFake.PostHookAsync(client, WebimFake.NewChat(chatId, WebimFake.VisitorText("Нужна позиция без цены")));
        var calls = await _webim.WaitAsync(chatId, c => c.Count(x => x.Method == "redirect_chat") == 2);

        var redirects = calls.Where(c => c.Method == "redirect_chat").ToList();
        Assert.Equal("sales", (string?)redirects[0].Body["dep_key"]);
        Assert.Null(redirects[1].Body["dep_key"]);
    }

    [Fact]
    public async Task Webhook_checks_the_secret_and_the_body()
    {
        var client = _factory.CreateClient();
        var chatId = WebimFake.NewChatId();

        Assert.Equal(HttpStatusCode.Forbidden, (await WebimFake.PostHookAsync(client, WebimFake.NewChat(chatId), "wrong")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/webim/bot", WebimFake.NewChat(chatId))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await WebimFake.PostHookAsync(client, new { @event = "new_message" })).StatusCode);

        // Unknown events are acknowledged so Webim does not move the chat to the queue.
        var updated = await WebimFake.PostHookAsync(client, new { @event = "message_updated", chat_id = chatId, message = new { id = "x", kind = "visitor" } });
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
    }

    [Fact]
    public async Task Without_redirect_the_manager_answers_from_the_cabinet_and_closing_the_ticket_closes_the_chat()
    {
        var webim = new WebimFake();
        await using var factory = new GatewayFactory(postgres, webim.Settings(redirectOnHandoff: false));
        var ticketId = "H-" + Guid.NewGuid().ToString("N")[..8];
        factory.Agent.Script = async (_, send, _) =>
        {
            await send(new AgentEvent("handoff", TicketId: ticketId, Reason: "complaint", Summary: "Жалоба"));
            await send(new AgentEvent("message", Text: $"Передал менеджеру, обращение {ticketId}."));
        };
        var client = factory.CreateClient();
        var chatId = WebimFake.NewChatId();

        await WebimFake.PostHookAsync(client, WebimFake.NewChat(chatId, WebimFake.VisitorText("Хочу пожаловаться")));
        await webim.WaitAsync(chatId, c => c.Count == 2);

        var manager = await factory.ManagerClientAsync();
        (await manager.PostAsJsonAsync($"/api/manager/tickets/{ticketId}/reply", new { text = "Разберёмся сегодня.", name = "Ольга" }))
            .EnsureSuccessStatusCode();
        await webim.WaitAsync(chatId, c => c.Any(x => x.Text == "Разберёмся сегодня."));

        (await manager.PostAsJsonAsync($"/api/manager/tickets/{ticketId}/close", new { })).EnsureSuccessStatusCode();
        var calls = await webim.WaitAsync(chatId, c => c.Any(x => x.Method == "close_chat"));
        Assert.DoesNotContain(calls, c => c.Method == "redirect_chat");
        webim.Dispose();
    }

    [Fact]
    public async Task Webim_turns_obey_the_turn_limits_and_the_visitor_is_told_to_wait()
    {
        var webim = new WebimFake();
        var settings = webim.Settings();
        settings["Turns:MaxQueuedPerConversation"] = "0";
        await using var factory = new GatewayFactory(postgres, settings);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        factory.Agent.Script = async (request, send, ct) =>
        {
            await release.Task.WaitAsync(ct);
            await FakeAgent.Echo(request, send, ct);
        };
        var client = factory.CreateClient();
        var chatId = WebimFake.NewChatId();

        await WebimFake.PostHookAsync(client, WebimFake.NewChat(chatId, WebimFake.VisitorText("Первый вопрос")));
        // Webim always gets 200: the extra message is answered with a request to wait, the agent is not called for it.
        var extra = await WebimFake.PostHookAsync(client, WebimFake.NewMessage(chatId, WebimFake.VisitorText("Ау?")));
        Assert.Equal(HttpStatusCode.OK, extra.StatusCode);
        await webim.WaitAsync(chatId, c => c.Any(x => x.Text == WebimWebhookHandler.TooManyMessagesText));

        release.SetResult();
        await webim.WaitAsync(chatId, c => c.Any(x => x.Text == "Эхо: Первый вопрос"));
        Assert.DoesNotContain(factory.Agent.Requests, r => r.Text == "Ау?");
        webim.Dispose();
    }
}
