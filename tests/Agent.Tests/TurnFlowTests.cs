using System.Text.Json;
using Agent.Data;
using Agent.Dialog;
using Agent.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Agent.Tests;

// POST /api/turns end to end: fake model (WireMock, OpenAI-compatible), fake Catalog / Knowledge, real Postgres.
[Collection(PostgresCollection.Name)]
public sealed class TurnFlowTests(PostgresFixture postgres) : IAsyncLifetime
{
    private const string GroupId = "16940";
    private const long OfferId = 555001;

    private readonly AgentHost _host = new(postgres);
    private readonly Guid _conversation = Guid.NewGuid();

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await _host.DisposeAsync();

    private static readonly object SearchAnswer = new
    {
        mode = "fulltext",
        results = new[]
        {
            new
            {
                group_id = GroupId, name = "MDaemon Messaging Server Standard", vendor = "MDaemon", @short = "Почтовые серверы",
                price_min = 21500, price_max = 412000, available = true, in_ru_registry = false,
                url = "https://store.softline.ru/mdaemon/mdaemon-standard/",
            },
        },
    };

    private static readonly object MatchAnswer = new
    {
        status = "match", key = GroupId, offer_id = OfferId, name = "MDaemon Standard 50 users 1 year", price = 45990,
        qty = 1, total = 45990, url = "https://store.softline.ru/mdaemon/mdaemon-standard/",
    };

    [Fact]
    public async Task Search_then_pick_offer_then_answer_with_price_from_the_tool()
    {
        _host.CatalogTool("search_products", SearchAnswer);
        _host.CatalogTool("pick_offer", MatchAnswer);
        _host.Model(
            Completions.Tool("search_products", new { query = "MDaemon Standard" }, 1000, 20),
            Completions.Tool("pick_offer", new { group_id = GroupId, slots = new { users = "50", term_months = "12" } }, 1500, 30),
            Completions.Text("MDaemon Standard на 50 пользователей на 1 год — 45 990 ₽.", 2000, 40));

        var events = await _host.TurnAsync(_conversation, "Нужен MDaemon Standard на 50 пользователей на год");

        Assert.Equal(["thinking", "searching_catalog", "picking_offer"], Statuses(events));
        var message = Final(events, "message");
        var text = message.GetProperty("text").GetString()!;
        Assert.Equal("MDaemon Standard на 50 пользователей на 1 год — 45 990 ₽.", text);
        Assert.Equal(text, string.Concat(Deltas(events)));
        Assert.Equal("Сделать КП", message.GetProperty("buttons")[0].GetProperty("label").GetString());
        Assert.Equal("link", message.GetProperty("buttons")[1].GetProperty("type").GetString());

        // The model got the tool answer as-is and the slots it asked for went to Catalog.
        var requests = _host.ModelRequests();
        Assert.Equal(3, requests.Count);
        var toolMessage = requests[2]["messages"]!.AsArray().Last(m => (string?)m!["role"] == "tool")!;
        Assert.Contains("45990", toolMessage["content"]!.ToString());
        Assert.Equal("50", (string?)_host.CatalogRequests("pick_offer").Single()["slots"]!["users"]);
        Assert.Equal(8, requests[0]["tools"]!.AsArray().Count);

        await using var scope = _host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AgentDbContext>();
        var calls = await db.ToolCalls.Where(c => c.ConversationId == _conversation).OrderBy(c => c.Id).ToListAsync();
        Assert.Equal(["search_products", "pick_offer"], calls.Select(c => c.Tool));
        Assert.Equal([1000L, 1500L], calls.Select(c => c.InputTokens));
        Assert.All(calls, c => Assert.Equal("ok", c.Status));
        Assert.Contains("45990", calls[1].Output);

        var turn = await db.Turns.SingleAsync(t => t.ConversationId == _conversation);
        Assert.Equal(("answered", "ok", 2, 3), (turn.Outcome, turn.PriceCheck, turn.Steps, turn.ModelCalls));
        Assert.Equal(4500, turn.InputTokens);
        Assert.Equal((4500 * 100m + 90 * 400m) / 1_000_000m, turn.Cost);
        Assert.Contains("store.softline.ru/mdaemon", turn.Sources);

        var state = DialogState.Parse((await db.Dialogs.SingleAsync(d => d.ConversationId == _conversation)).State);
        Assert.Equal(OfferId, Assert.Single(state.Offers).OfferId);
        Assert.Equal(GroupId, state.CurrentPick?.GroupId);
        Assert.Equal(2, await db.Messages.CountAsync(m => m.ConversationId == _conversation));
    }

    [Fact]
    public async Task Invented_price_is_regenerated_and_never_reaches_the_client()
    {
        _host.CatalogTool("pick_offer", MatchAnswer);
        _host.Model(
            Completions.Tool("pick_offer", new { group_id = GroupId, slots = new { users = "50" } }),
            Completions.Text("Стоит 39 990 ₽, а со скидкой 35 000 руб."),
            Completions.Text("Стоит 45 990 ₽."));

        var events = await _host.TurnAsync(_conversation, "Сколько стоит MDaemon Standard на 50 пользователей?");

        var text = Final(events, "message").GetProperty("text").GetString()!;
        Assert.Equal("Стоит 45 990 ₽.", text);
        Assert.DoesNotContain(events, e => e.ToString().Contains("39 990") || e.ToString().Contains("35 000"));

        var regenerate = _host.ModelRequests()[2]["messages"]!.AsArray().Last()!;
        Assert.Equal("system", (string?)regenerate["role"]); // service instructions are system messages (T-524)
        Assert.Contains("39 990 ₽", (string?)regenerate["content"]);
        Assert.Null(_host.ModelRequests()[2]["tools"]);

        await using var scope = _host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AgentDbContext>();
        Assert.Equal("regenerated", (await db.Turns.SingleAsync(t => t.ConversationId == _conversation)).PriceCheck);
    }

    [Fact]
    public async Task Invented_price_twice_is_cut_out_of_the_text()
    {
        _host.Model(
            Completions.Text("Обычно такое стоит около 12 000 ₽."),
            Completions.Text("Ориентировочно 12 000 ₽."));

        var events = await _host.TurnAsync(_conversation, "Сколько примерно стоит антивирус?");

        var text = Final(events, "message").GetProperty("text").GetString()!;
        Assert.DoesNotContain("12 000", text);
        Assert.Contains(PriceGuard.StripReplacement, text);
    }

    [Fact]
    public async Task Quote_is_made_on_the_next_turn_only_from_the_matched_offer()
    {
        _host.CatalogTool("pick_offer", MatchAnswer);
        _host.CatalogTool("create_quote", new
        {
            quote_id = "q1", number = "КП-0001", url = "/api/quotes/q1.pdf", total = 45990, vat = 8293.11, valid_until = "2026-12-26",
        });
        _host.Model(
            Completions.Tool("pick_offer", new { group_id = GroupId, slots = new { users = "50" } }),
            Completions.Text("Подходит MDaemon Standard на 50 пользователей — 45 990 ₽. Подготовить КП?"));
        await _host.TurnAsync(_conversation, "Нужен MDaemon Standard на 50 пользователей");

        _host.Model(
            // The model first tries an offer it never got from pick_offer: the code rejects it without calling Catalog.
            Completions.Tool("create_quote", new { items = new[] { new { offer_id = 999, qty = 1 } } }),
            Completions.Tool("create_quote", new { items = new[] { new { offer_id = OfferId, qty = 1 } }, customer_name = "ООО Ромашка" }),
            Completions.Text("Готово: КП № КП-0001 на 45 990 ₽, PDF во вложении."));

        var events = await _host.TurnAsync(_conversation, "Да, сделайте КП");

        Assert.Contains("preparing_quote", Statuses(events));
        var message = Final(events, "message");
        var attachment = message.GetProperty("attachments")[0];
        Assert.Equal(AgentHost.PublicBaseUrl + "/api/quotes/q1.pdf", attachment.GetProperty("url").GetString());
        Assert.Equal("application/pdf", attachment.GetProperty("contentType").GetString());
        Assert.Equal("КП № КП-0001.pdf", attachment.GetProperty("name").GetString());

        var quoteRequest = Assert.Single(_host.CatalogRequests("create_quote"));
        Assert.Equal(OfferId, (long)quoteRequest["items"]![0]!["offer_id"]!);
        Assert.Equal("ООО Ромашка", (string?)quoteRequest["customer_name"]);

        // The second turn's system prompt carries the matched offer from the first turn.
        var system = (string?)_host.ModelRequests()[2]["messages"]![0]!["content"];
        Assert.Contains(OfferId.ToString(), system);

        await using var scope = _host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AgentDbContext>();
        var quoteCalls = await db.ToolCalls.Where(c => c.ConversationId == _conversation && c.Tool == "create_quote")
            .OrderBy(c => c.Id).ToListAsync();
        Assert.Equal(["rejected", "ok"], quoteCalls.Select(c => c.Status));
        Assert.Contains("не получен из pick_offer", quoteCalls[0].Output);
    }

    [Fact]
    public async Task Unavailable_offer_gives_the_template_phrase_and_a_handoff()
    {
        _host.CatalogTool("pick_offer", new
        {
            status = "unavailable", key = GroupId, offer_id = OfferId, name = "MDaemon Standard 500 users", reason = "Нет цены в фиде",
        });
        _host.Model(
            Completions.Tool("pick_offer", new { group_id = GroupId, slots = new { users = "500" } }),
            Completions.Text("Такой вариант есть в каталоге."));

        var events = await _host.TurnAsync(_conversation, "MDaemon Standard на 500 пользователей");

        var handoff = Final(events, "handoff");
        Assert.Equal("no_price", handoff.GetProperty("reason").GetString());
        var ticket = handoff.GetProperty("ticketId").GetString()!;
        Assert.Matches(@"^H-\d{4,}$", ticket);
        Assert.Contains("MDaemon Standard 500 users", handoff.GetProperty("summary").GetString());
        Assert.Equal(JsonValueKind.Object, handoff.GetProperty("slots").ValueKind);
        var text = Final(events, "message").GetProperty("text").GetString()!;
        Assert.Contains("уточнит менеджер", text);
        Assert.Contains(ticket, text);

        await using var scope = _host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AgentDbContext>();
        var row = await db.Handoffs.SingleAsync(h => h.TicketId == ticket);
        Assert.Equal(_conversation, row.ConversationId);
        Assert.Equal("handoff", (await db.Turns.SingleAsync(t => t.ConversationId == _conversation)).Outcome);
    }

    // T-511 review: an empty answer before a certain no-price handoff is not asked again — the template phrase is the answer.
    [Fact]
    public async Task Empty_answer_before_a_no_price_handoff_costs_no_extra_model_call()
    {
        _host.CatalogTool("pick_offer", new
        {
            status = "unavailable", key = GroupId, offer_id = OfferId, name = "MDaemon Standard 500 users", reason = "Нет цены в фиде",
        });
        _host.Model(Completions.Tool("pick_offer", new { group_id = GroupId, slots = new { users = "500" } }), Completions.Text(""));

        var events = await _host.TurnAsync(_conversation, "MDaemon Standard на 500 пользователей");

        Assert.Equal(2, _host.ModelRequests().Count);
        Assert.Equal("no_price", Final(events, "handoff").GetProperty("reason").GetString());
        Assert.StartsWith(TurnRunner.NoPricePhrase, Final(events, "message").GetProperty("text").GetString());
    }

    // T-511, stand 27.11: the last pick of the turn had no price while the others did; the forced handoff silenced the agent
    // in the middle of the selection. Priced options in the turn → the model's answer, no handoff.
    [Fact]
    public async Task Unavailable_offer_next_to_a_priced_one_does_not_hand_off()
    {
        _host.CatalogTool("pick_offer", MatchAnswer);
        _host.Catalog.Given(WireMock.RequestBuilders.Request.Create().WithPath("/tools/pick_offer").UsingPost()
                .WithBody(new WireMock.Matchers.WildcardMatcher("*\"3707\"*")))
            .AtPriority(-10)
            .RespondWith(WireMock.ResponseBuilders.Response.Create().WithHeader("Content-Type", "application/json").WithBody(
                JsonSerializer.Serialize(new { status = "unavailable", key = "3707", offer_id = 3853, name = "Kaspersky Security для почтовых серверов", reason = "Нет цены в фиде" })));
        _host.Model(
            Completions.Tools([("pick_offer", new { group_id = GroupId, slots = new { users = "50" } }), ("pick_offer", new { group_id = "3707" })]),
            Completions.Text("MDaemon Standard на 50 пользователей — 45 990 ₽. Защиту почты Kaspersky без цены не предлагаю."));

        var events = await _host.TurnAsync(_conversation, "Защитить почту на 50 пользователей");

        Assert.DoesNotContain(events, e => e.GetProperty("type").GetString() == "handoff");
        var message = Final(events, "message");
        var text = message.GetProperty("text").GetString()!;
        Assert.StartsWith("MDaemon Standard на 50 пользователей — 45 990 ₽.", text);
        Assert.Contains("По позиции «Kaspersky Security для почтовых серверов» цены сейчас нет", text);
        // The priced MDaemon keeps its buttons although the last pick had no price.
        Assert.Contains(message.GetProperty("buttons").EnumerateArray(), b => b.GetProperty("label").GetString() == "Сделать КП");
    }

    [Fact]
    public async Task Need_gives_a_form_and_missing_knowledge_endpoint_does_not_break_the_turn()
    {
        _host.CatalogTool("pick_offer", new
        {
            status = "need", key = GroupId,
            need = new object[]
            {
                new { param = "license_type", label = "Тип лицензии", values = new object[] { "Полная версия", "Продление" } },
                new { param = "users", label = "Число пользователей", values = new object[] { 5, 10, 25, 50 } },
                new { param = "term_months", label = "Срок, мес.", values = new object[] { 24, 36 } },
            },
            remaining = 8, price_min = 21500, price_max = 412000,
        });
        _host.Model(
            Completions.Tools([("search_kb", new { query = "сроки поставки" }), ("pick_offer", new { group_id = GroupId })]),
            Completions.Text("На сколько пользователей нужна лицензия: 5, 10, 25 или 50?"));

        var events = await _host.TurnAsync(_conversation, "Нужен MDaemon Standard, какие сроки поставки?");

        // The form replaces the quick replies; its fields and values are exactly those of need (T-544).
        var message = Final(events, "message");
        Assert.False(message.TryGetProperty("buttons", out _));
        var form = message.GetProperty("form");
        Assert.Equal("offer_params", form.GetProperty("id").GetString());
        var fields = form.GetProperty("fields").EnumerateArray().ToList();
        Assert.Equal(["license_type", "users", "term_months"], fields.Select(f => f.GetProperty("id").GetString()));
        Assert.All(fields, f => Assert.Equal("select", f.GetProperty("type").GetString()));
        Assert.All(fields, f => Assert.True(f.GetProperty("required").GetBoolean()));
        Assert.Equal(["Полная версия", "Продление"], Values(fields[0]));
        Assert.Equal(["5", "10", "25", "50"], Values(fields[1]));
        Assert.Equal(["24", "36"], Values(fields[2]));
        Assert.Equal("Пользователей", fields[1].GetProperty("label").GetString());
        Assert.Equal("24 мес.", fields[2].GetProperty("options")[0].GetProperty("label").GetString());

        var kbResult = _host.ModelRequests()[1]["messages"]!.AsArray()
            .First(m => (string?)m!["role"] == "tool")!["content"]!.ToString();
        Assert.Contains("недоступен", kbResult);
    }

    [Fact]
    public async Task Repeated_turn_id_replays_the_final_event_without_calling_the_model()
    {
        _host.Model(Completions.Text("Здравствуйте! Что подобрать?"));
        var turnId = Guid.NewGuid();
        await _host.TurnAsync(_conversation, "Привет", turnId);

        var replay = await _host.TurnAsync(_conversation, "Привет", turnId);

        Assert.Equal("Здравствуйте! Что подобрать?", Assert.Single(replay).GetProperty("text").GetString());
        Assert.Single(_host.ModelRequests());
    }

    [Fact]
    public async Task Model_failure_ends_the_turn_with_an_error_event()
    {
        // No scripted completion: the fake model answers 500.
        var events = await _host.TurnAsync(_conversation, "Привет");

        var error = Final(events, "error");
        Assert.Equal("agent_error", error.GetProperty("code").GetString());
        Assert.DoesNotContain(events, e => e.GetProperty("type").GetString() == "message");
    }

    [Fact]
    public async Task Create_quote_without_customer_shows_the_requisites_form_prefilled_from_slots()
    {
        _host.CatalogTool("pick_offer", MatchAnswer);
        _host.Model(
            Completions.Tool("pick_offer", new { group_id = GroupId, slots = new { users = "50" } }),
            Completions.Text("Подходит MDaemon Standard на 50 пользователей — 45 990 ₽. Подготовить КП?"));
        await _host.TurnAsync(_conversation, "Нужен MDaemon Standard на 50 пользователей");

        _host.Model(
            Completions.Tool("update_slots", new { slots = new { inn = "6678147298", payment = "постоплата" } }),
            Completions.Tool("create_quote", new { items = new[] { new { offer_id = OfferId, qty = 1 } } }),
            Completions.Text("Заполните, пожалуйста, реквизиты ниже — или напишите их текстом."));

        var events = await _host.TurnAsync(_conversation, "Да, сделайте КП, ИНН 6678147298, постоплата");

        Assert.Empty(_host.CatalogRequests("create_quote"));
        var message = Final(events, "message");
        Assert.False(message.TryGetProperty("buttons", out _)); // no «Сделать КП» next to the form
        var form = message.GetProperty("form");
        Assert.Equal("quote_requisites", form.GetProperty("id").GetString());
        var fields = form.GetProperty("fields").EnumerateArray().ToDictionary(f => f.GetProperty("id").GetString()!);
        Assert.Equal(["customer_name", "inn", "kpp", "payment"], fields.Keys);
        Assert.False(fields["customer_name"].TryGetProperty("value", out _));
        Assert.Equal("6678147298", fields["inn"].GetProperty("value").GetString());
        Assert.Equal(ReplyForms.InnPattern, fields["inn"].GetProperty("pattern").GetString());
        Assert.False(fields["kpp"].GetProperty("required").GetBoolean());
        Assert.Equal("postpay", fields["payment"].GetProperty("value").GetString());
        Assert.Equal(["prepay", "postpay"], Values(fields["payment"]));
    }

    [Fact]
    public async Task Request_details_asks_only_whitelisted_fields()
    {
        _host.Model(
            Completions.Tool("request_details", new { fields = new[] { "inn", "kpp", "price", "customer_name" } }),
            Completions.Text("Заполните, пожалуйста, реквизиты ниже — или напишите их текстом."));

        var events = await _host.TurnAsync(_conversation, "Хочу КП");

        var form = Final(events, "message").GetProperty("form");
        // Whitelist order, the unknown «price» dropped.
        Assert.Equal(["customer_name", "inn", "kpp"],
            form.GetProperty("fields").EnumerateArray().Select(f => f.GetProperty("id").GetString()));
        var toolAnswer = _host.ModelRequests()[1]["messages"]!.AsArray().Last(m => (string?)m!["role"] == "tool")!["content"]!.ToString();
        Assert.Contains("поля не перечисляй", toolAnswer);
    }

    private static List<string?> Values(JsonElement field) =>
        field.GetProperty("options").EnumerateArray().Select(o => o.GetProperty("value").GetString()).ToList();

    private static List<string?> Statuses(List<JsonElement> events) =>
        events.Where(e => e.GetProperty("type").GetString() == "status").Select(e => e.GetProperty("code").GetString()).ToList();

    private static List<string?> Deltas(List<JsonElement> events) =>
        events.Where(e => e.GetProperty("type").GetString() == "text-delta").Select(e => e.GetProperty("text").GetString()).ToList();

    private static JsonElement Final(List<JsonElement> events, string type) =>
        Assert.Single(events, e => e.GetProperty("type").GetString() == type);
}
