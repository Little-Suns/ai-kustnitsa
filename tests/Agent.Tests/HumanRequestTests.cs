using System.Text.Json;
using Agent.Data;
using Agent.Dialog;
using Agent.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Agent.Tests;

// T-543: «нужен оператор» hands off without the model (stand: the model took it for the product «MDaemon Operator»).
public sealed class HumanRequestClassifierTests
{
    [Theory]
    [InlineData("нужен оператор")]
    [InlineData("Нужен оператор")]
    [InlineData("позови оператора")]
    [InlineData("Позовите оператора, пожалуйста!")]
    [InlineData("можно живого человека?")]
    [InlineData("соедините с менеджером")]
    [InlineData("Свяжите меня с менеджером")]
    [InlineData("хочу поговорить с человеком")]
    [InlineData("переключите на оператора")]
    [InlineData("дайте живого консультанта")]
    [InlineData("нужен специалист")]
    [InlineData("а можно с живым сотрудником поговорить?")]
    [InlineData("менеджер")]
    [InlineData("Оператор!")]
    [InlineData("передайте менеджеру")]
    [InlineData("I want to talk to a human")]
    [InlineData("operator please")]
    public void Request_for_a_human_matches(string text) => Assert.True(HumanRequest.IsMatch(text), text);

    [Theory]
    [InlineData("нужен Kaspersky для операторов связи")]
    [InlineData("а менеджер может дать скидку на 10 лицензий?")]
    [InlineData("оператор фискальных данных нужен на 3 кассы")] // ОФД in the feed: «ОФД.ру» Код активации услуги ОФД
    [InlineData("нужен ГИС Оператор")] // Панорама ГИС Оператор
    [InlineData("нужен менеджер ресурсов")] // РОСА «Менеджер ресурсов»
    [InlineData("нужен менеджер паролей")]
    [InlineData("RedHelper на 5 операторов")]
    [InlineData("нужна лицензия на одного оператора")]
    [InlineData("сколько стоит лицензия оператора?")]
    [InlineData("на 50 человек")]
    [InlineData("человек")]
    [InlineData("позовите")]
    [InlineData("живой")]
    [InlineData("нужен антивирус")]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("я хочу поговорить с менеджером про скидку и сроки поставки по нашему заказу")]
    public void Other_messages_do_not_match(string text) => Assert.False(HumanRequest.IsMatch(text), text);
}

[Collection(PostgresCollection.Name)]
public sealed class HumanRequestTurnTests(PostgresFixture postgres) : IAsyncLifetime
{
    private readonly AgentHost _host = new(postgres);
    private readonly Guid _conversation = Guid.NewGuid();

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task Need_an_operator_hands_off_without_the_model_and_the_catalog()
    {
        _host.Model(Completions.Text("MDaemon Standard на 50 пользователей — уточните срок."));
        await _host.TurnAsync(_conversation, "Нужен MDaemon на 50 пользователей");

        var events = await _host.TurnAsync(_conversation, "нужен оператор");

        // Only the first turn went to the model; no tool searched the catalog.
        Assert.Single(_host.ModelRequests());
        Assert.Empty(_host.Catalog.LogEntries);

        Assert.Equal(["handoff"], events.Where(e => Type(e) == "status").Select(e => e.GetProperty("code").GetString()));
        var handoff = Assert.Single(events, e => Type(e) == "handoff");
        Assert.Equal(HandoffReasons.HumanRequested, handoff.GetProperty("reason").GetString());
        var ticket = handoff.GetProperty("ticketId").GetString()!;
        Assert.Matches(@"^H-\d{4,}$", ticket);
        var summary = handoff.GetProperty("summary").GetString()!;
        Assert.Contains("нужен оператор", summary);
        Assert.Contains("Нужен MDaemon на 50 пользователей", summary);

        var message = Assert.Single(events, e => Type(e) == "message");
        var text = message.GetProperty("text").GetString()!;
        Assert.Contains(ticket, text);
        Assert.Contains("менеджер", text);
        Assert.Equal(text, string.Concat(events.Where(e => Type(e) == "text-delta").Select(e => e.GetProperty("text").GetString())));

        await using var scope = _host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AgentDbContext>();
        var turn = await db.Turns.Where(t => t.ConversationId == _conversation).OrderBy(t => t.CreatedAt).LastAsync();
        Assert.Equal(("handoff", 0, 0L), (turn.Outcome, turn.ModelCalls, turn.TotalTokens));
        var row = await db.Handoffs.SingleAsync(h => h.ConversationId == _conversation);
        Assert.Equal((ticket, HandoffReasons.HumanRequested), (row.TicketId, row.Reason));
        var call = await db.ToolCalls.SingleAsync(c => c.ConversationId == _conversation);
        Assert.Equal(("handoff", "ok"), (call.Tool, call.Status));
        var state = DialogState.Parse((await db.Dialogs.SingleAsync(d => d.ConversationId == _conversation)).State);
        Assert.Equal([ticket], state.Handoffs);
        Assert.Equal(4, await db.Messages.CountAsync(m => m.ConversationId == _conversation));
    }

    [Fact]
    public async Task A_product_with_operator_in_the_name_goes_to_the_model()
    {
        _host.Model(Completions.Text("Уточните, пожалуйста, какой продукт нужен."));

        var events = await _host.TurnAsync(_conversation, "нужен Kaspersky для операторов связи");

        Assert.Single(_host.ModelRequests());
        Assert.DoesNotContain(events, e => Type(e) == "handoff");
    }

    private static string? Type(JsonElement e) => e.GetProperty("type").GetString();
}
