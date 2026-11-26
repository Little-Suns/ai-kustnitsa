using System.Net.Http.Json;
using ChatGateway.Tests.Infrastructure;
using E2E.Tests.Infrastructure;

namespace E2E.Tests;

// T-508 acceptance: a dialog through Webim (WireMock as the Webim account) gets the same answers as through the widget API,
// and a handoff ends with redirect_chat. Gateway + real agent (fake model) + Postgres.
[Collection(PostgresCollection.Name)]
public sealed class WebimScenarioTests(PostgresFixture postgres) : IAsyncLifetime
{
    private readonly WebimFake _webim = new();
    private AgentHost _agent = null!;
    private GatewayHost _gateway = null!;

    public Task InitializeAsync()
    {
        _agent = new AgentHost(postgres);
        _ = _agent.Server; // migrate the agent schema first: the services share the database
        _gateway = new GatewayHost(postgres, _agent, _webim.Settings());
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await _gateway.DisposeAsync();
        await _agent.DisposeAsync();
        _webim.Dispose();
    }

    [Fact]
    public async Task Webim_chat_gets_the_same_answer_as_the_widget()
    {
        const string question = "Нужен Kaspersky на 25 ПК";
        const string answer = "Подберу Kaspersky на 25 устройств. Нужна защита только ПК или ещё и серверов?";
        _agent.Model(Completions.Text(answer), Completions.Text(answer));

        // Widget path: the chat API and SSE.
        var (client, conversation) = await _gateway.StartConversationAsync();
        var url = $"/api/conversations/{conversation.Id}";
        await using var sse = await SseStream.OpenAsync(client, $"{url}/events");
        await client.PostAsJsonAsync($"{url}/messages", new { text = question });
        var widgetAnswer = (await sse.ReadTurnsAsync(1, timeoutSeconds: 30)).Last();
        Assert.Equal("assistant", widgetAnswer.Role);

        // Webim path: new_chat with the visitor's first message.
        var chatId = WebimFake.NewChatId();
        var hook = await WebimFake.PostHookAsync(_gateway.CreateClient(), WebimFake.NewChat(chatId, WebimFake.VisitorText(question)));
        hook.EnsureSuccessStatusCode();
        var calls = await _webim.WaitAsync(chatId, c => c.Count >= 2, timeoutSeconds: 30);

        Assert.Equal(widgetAnswer.Data.GetProperty("text").GetString(), calls[1].Text);
        Assert.Equal(answer, calls[1].Text);
        Assert.All(calls, c => Assert.Equal("Token " + WebimFake.Token, c.Authorization));
    }

    [Fact]
    public async Task No_price_handoff_redirects_the_webim_chat_after_the_answer()
    {
        _agent.CatalogTool("pick_offer", new
        {
            status = "unavailable", key = "16940", offer_id = 555001, name = "MDaemon Standard 500 users", reason = "Нет цены в фиде",
        });
        _agent.Model(
            Completions.Tool("pick_offer", new { group_id = "16940", slots = new { users = "500" } }),
            Completions.Text("Такой вариант есть в каталоге."));

        var chatId = WebimFake.NewChatId();
        var client = _gateway.CreateClient();
        await WebimFake.PostHookAsync(client, WebimFake.NewChat(chatId));
        await WebimFake.PostHookAsync(client, WebimFake.NewMessage(chatId, WebimFake.VisitorText("MDaemon Standard на 500 пользователей")));

        var calls = await _webim.WaitAsync(chatId, c => c.Any(x => x.Method == "redirect_chat"), timeoutSeconds: 30);
        var redirect = calls.Last();
        Assert.Equal("redirect_chat", redirect.Method);
        Assert.Equal("sales", (string?)redirect.Body["dep_key"]);

        // The answer with the ticket number goes before the redirect; the ticket is in our manager queue too.
        var answer = calls[^2];
        Assert.Equal("send_message", answer.Method);
        Assert.Matches(@"H-\d{4,}", answer.Text);
        var manager = await _gateway.ManagerClientAsync();
        var ticketId = System.Text.RegularExpressions.Regex.Match(answer.Text!, @"H-\d{4,}").Value;
        Assert.Equal(System.Net.HttpStatusCode.OK, (await manager.GetAsync($"/api/manager/tickets/{ticketId}")).StatusCode);
    }
}
