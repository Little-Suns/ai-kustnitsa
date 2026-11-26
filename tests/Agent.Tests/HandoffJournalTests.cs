using System.Net.Http.Json;
using System.Text.Json;
using Agent.Dialog;
using Agent.Tests.Infrastructure;

namespace Agent.Tests;

// T-502: the handoff tool (numbers, reasons, slots), the journal for the manager cabinet, history after the manager.
[Collection(PostgresCollection.Name)]
public sealed class HandoffJournalTests(PostgresFixture postgres) : IAsyncLifetime
{
    private readonly AgentHost _host = new(postgres);
    private readonly Guid _conversation = Guid.NewGuid();

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await _host.DisposeAsync();

    [Theory]
    [InlineData("gov_procurement", "public_procurement")]
    [InlineData("user_request", "human_requested")]
    [InlineData("special_terms", "special_terms")]
    [InlineData("что-то своё", "other")]
    [InlineData(null, "other")]
    public void Reasons_are_normalized_to_the_fixed_list(string? reason, string expected) =>
        Assert.Equal(expected, HandoffReasons.Normalize(reason));

    [Fact]
    public async Task Handoff_tool_gives_a_sequential_number_reason_summary_and_slots()
    {
        _host.Model(
            Completions.Tool("handoff", new
            {
                reason = "gov_procurement",
                summary = "Госзаказчик, 44-ФЗ, нужен Kaspersky на 200 ПК",
                slots = new { users = "200", org_type = "государственная" },
            }),
            Completions.Text("Передал ваш вопрос менеджеру."),
            Completions.Tool("handoff", new { reason = "complaint", summary = "Жалоба" }),
            Completions.Text("Передал менеджеру."));

        var first = Handoff(await _host.TurnAsync(_conversation, "Закупка по 44-ФЗ, Kaspersky на 200 ПК"));
        var second = Handoff(await _host.TurnAsync(Guid.NewGuid(), "Хочу пожаловаться"));

        Assert.Equal("public_procurement", first.GetProperty("reason").GetString());
        Assert.Equal("Госзаказчик, 44-ФЗ, нужен Kaspersky на 200 ПК", first.GetProperty("summary").GetString());
        Assert.Equal("200", first.GetProperty("slots").GetProperty("users").GetString());
        var a = Number(first.GetProperty("ticketId").GetString()!);
        var b = Number(second.GetProperty("ticketId").GetString()!);
        Assert.True(b > a, $"{b} > {a}");
    }

    [Fact]
    public async Task Journal_and_stats_show_turns_tool_calls_and_tokens()
    {
        _host.CatalogTool("search_products", new { mode = "fulltext", results = new[] { new { group_id = "1", url = "https://store.softline.ru/x/" } } });
        _host.Model(
            Completions.Tool("search_products", new { query = "антивирус" }, 1000, 20),
            Completions.Text("Нашёл вариант.", 1200, 30));
        await _host.TurnAsync(_conversation, "Нужен антивирус");

        var client = _host.CreateClient();
        var journal = await client.GetFromJsonAsync<JsonElement>($"/api/dialogs/{_conversation}/journal");
        var turn = journal.GetProperty("turns").EnumerateArray().Single();
        Assert.Equal("answered", turn.GetProperty("outcome").GetString());
        Assert.Equal(2250, turn.GetProperty("totalTokens").GetInt64());
        Assert.Contains("https://store.softline.ru/x/", turn.GetProperty("sources").EnumerateArray().Select(s => s.GetString()));
        var call = turn.GetProperty("toolCalls").EnumerateArray().Single();
        Assert.Equal("search_products", call.GetProperty("tool").GetString());
        Assert.Equal("антивирус", call.GetProperty("input").GetProperty("query").GetString());

        var from = Uri.EscapeDataString(DateTimeOffset.UtcNow.AddHours(-1).ToString("O"));
        var to = Uri.EscapeDataString(DateTimeOffset.UtcNow.AddHours(1).ToString("O"));
        var stats = await client.GetFromJsonAsync<JsonElement>($"/api/stats?from={from}&to={to}");
        Assert.True(stats.GetProperty("totalTokens").GetInt64() >= 2250);
        Assert.True(stats.GetProperty("turns").GetInt32() >= 1);
    }

    [Fact]
    public async Task After_the_manager_the_gateway_transcript_is_the_history_of_the_model()
    {
        _host.Model(Completions.Text("Ок, первый ответ."), Completions.Text("Да, всё верно."));
        await _host.TurnAsync(_conversation, "Привет");

        var response = await _host.CreateClient().PostAsJsonAsync("/api/turns", new
        {
            conversationId = _conversation,
            turnId = Guid.NewGuid(),
            text = "Спасибо, а скидка точно будет?",
            history = new object[]
            {
                new { role = "user", text = "Привет" },
                new { role = "assistant", text = "Ок, первый ответ." },
                new { role = "user", text = "Нужна скидка" },
                new { role = "manager", text = "Согласовали скидку 5%." },
            },
        });
        response.EnsureSuccessStatusCode();
        await response.Content.ReadAsStringAsync();

        var messages = _host.ModelRequests()[^1]["messages"]!.AsArray();
        Assert.Contains(messages, m => (string?)m!["role"] == "assistant" && Content(m).Contains("[Ответ менеджера] Согласовали скидку 5%."));
        Assert.Contains(messages, m => (string?)m!["role"] == "user" && Content(m) == "Нужна скидка");
    }

    private static JsonElement Handoff(List<JsonElement> events) =>
        events.Single(e => e.GetProperty("type").GetString() == "handoff");

    // OpenAI content: a string or an array of {type: text, text} parts.
    private static string Content(System.Text.Json.Nodes.JsonNode? message) => message?["content"] switch
    {
        System.Text.Json.Nodes.JsonValue v => v.GetValue<string>(),
        System.Text.Json.Nodes.JsonArray parts => string.Concat(parts.Select(p => (string?)p?["text"])),
        _ => "",
    };

    private static long Number(string ticket)
    {
        Assert.Matches(@"^H-\d{4,}$", ticket);
        return long.Parse(ticket[2..]);
    }
}
