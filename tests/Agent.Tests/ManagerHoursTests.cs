using System.Text.Json;
using Agent.Dialog;
using Agent.Tests.Infrastructure;

namespace Agent.Tests;

// T-545: managers answer only in working hours; outside them a handoff tells the client when the answer comes.
public sealed class ManagerHoursTests
{
    private static readonly ManagerHours Weekdays = new() { Days = "1-5", Label = "по будням с 9:00 до 18:00 по Москве" };

    [Theory]
    [InlineData("2026-11-30T07:00:00Z", true)]   // Monday 10:00 MSK
    [InlineData("2026-11-30T05:59:00Z", false)]  // Monday 08:59 MSK
    [InlineData("2026-11-30T15:00:00Z", false)]  // Monday 18:00 MSK — closed
    [InlineData("2026-11-28T07:00:00Z", false)]  // Saturday 10:00 MSK
    [InlineData("2026-11-27T20:30:00Z", false)]  // Friday 23:30 MSK
    public void Weekday_hours_in_moscow_time(string utc, bool open) =>
        Assert.Equal(open, Weekdays.IsOpen(DateTimeOffset.Parse(utc)));

    [Fact]
    public void No_days_means_always_open() =>
        Assert.True(new ManagerHours().IsOpen(DateTimeOffset.Parse("2026-11-28T03:00:00Z")));

    [Fact]
    public void Days_as_a_list_and_the_note_names_the_hours()
    {
        var hours = new ManagerHours { Days = "1, 3,5", Label = "пн, ср, пт" };
        Assert.True(hours.IsOpen(DateTimeOffset.Parse("2026-12-02T07:00:00Z")));  // Wednesday
        Assert.False(hours.IsOpen(DateTimeOffset.Parse("2026-12-01T07:00:00Z"))); // Tuesday
        Assert.Contains("пн, ср, пт", hours.AfterHoursNote(DateTimeOffset.Parse("2026-12-01T07:00:00Z")));
        Assert.Null(hours.AfterHoursNote(DateTimeOffset.Parse("2026-12-02T07:00:00Z")));
    }
}

[Collection(PostgresCollection.Name)]
public sealed class AfterHoursHandoffTests(PostgresFixture postgres) : IAsyncLifetime
{
    // Every day, 00:00–00:00: the managers are never on.
    private readonly AgentHost _host = new(postgres, new Dictionary<string, string?>
    {
        ["Agent:ManagerHours:Days"] = "1-7",
        ["Agent:ManagerHours:From"] = "00:00",
        ["Agent:ManagerHours:To"] = "00:00",
        ["Agent:ManagerHours:Label"] = "по будням с 9:00 до 18:00 по Москве",
    });

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task Request_for_a_human_after_hours_says_when_the_manager_answers()
    {
        var text = Text(await _host.TurnAsync(Guid.NewGuid(), "нужен оператор"));

        Assert.StartsWith("Передал ваш вопрос менеджеру", text);
        Assert.Contains("Сейчас нерабочее время: менеджеры отвечают по будням с 9:00 до 18:00 по Москве", text);
        Assert.Contains("e-mail", text);
    }

    [Fact]
    public async Task Handoff_by_the_model_after_hours_gets_the_note_and_the_prompt_knows_it()
    {
        _host.Model(
            Completions.Tool("handoff", new { reason = "public_procurement", summary = "Госзакупка по 44-ФЗ" }),
            Completions.Text("Передал вопрос менеджеру."));

        var text = Text(await _host.TurnAsync(Guid.NewGuid(), "Закупаем по 44-ФЗ, нужен счёт"));

        Assert.StartsWith("Передал вопрос менеджеру.", text);
        Assert.Contains("Сейчас нерабочее время", text);
        var system = (string?)_host.ModelRequests()[0]["messages"]![0]!["content"];
        Assert.Contains("Сейчас нерабочее время менеджеров", system);
    }

    [Fact]
    public async Task Answer_without_handoff_has_no_note()
    {
        _host.Model(Completions.Text("Уточните, пожалуйста, число пользователей."));

        var text = Text(await _host.TurnAsync(Guid.NewGuid(), "Нужен MDaemon"));

        Assert.DoesNotContain("нерабочее время", text);
    }

    private static string Text(List<JsonElement> events) =>
        events.Single(e => e.GetProperty("type").GetString() == "message").GetProperty("text").GetString()!;
}
