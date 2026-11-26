using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ChatGateway.AgentApi;
using ChatGateway.Conversations;
using ChatGateway.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace ChatGateway.Tests;

// Idle conversations end after Conversations:IdleEndHours (docs/chat-api.md, «Завершение диалога»): the sweep, the end
// on a client message, 409 conversation_ended, and what the manager cabinet shows.
[Collection(PostgresCollection.Name)]
public sealed class ConversationEndTests(PostgresFixture postgres) : IAsyncLifetime
{
    // The background sweep runs once at startup and then not again during a test: the tests trigger it themselves,
    // or rely on the end at POST time.
    private readonly GatewayFactory _factory = new(postgres, new Dictionary<string, string?>
    {
        ["Conversations:IdleEndHours"] = "24",
        ["Conversations:IdleSweepMinutes"] = "600",
    });

    private readonly string _ticketId = "H-" + Guid.NewGuid().ToString("N")[..8];

    public Task InitializeAsync()
    {
        _factory.Agent.Script = async (request, send, _) =>
        {
            if (request.Text.Contains("менеджер", StringComparison.Ordinal))
            {
                await send(new AgentEvent("handoff", TicketId: _ticketId, Reason: "client_request", Text: "Передаю менеджеру",
                    Summary: "Клиент просит менеджера"));
                await send(new AgentEvent("message", Text: $"Передал менеджеру, обращение {_ticketId}."));
                return;
            }

            await send(new AgentEvent("message", Text: $"Ответ: {request.Text}"));
        };
        return Task.CompletedTask;
    }

    public async Task DisposeAsync() => await _factory.DisposeAsync();

    [Fact]
    public async Task Sweep_ends_an_idle_dialog_and_a_new_message_gets_409()
    {
        var (client, id) = await DialogAsync("Нужна почта");
        await BackdateAsync(id, hours: 25);

        await SweepAsync();

        var history = await client.GetFromJsonAsync<HistoryResponse>($"/api/conversations/{id}/messages", ChatJson.Options);
        Assert.NotNull(history!.EndedAt);
        Assert.Equal(2, history.Messages.Count);

        var agentCalls = _factory.Agent.Requests.Count;
        var response = await client.PostAsJsonAsync($"/api/conversations/{id}/messages", new { text = "Я вернулся" });
        await AssertEndedAsync(response);
        Assert.Equal(agentCalls, _factory.Agent.Requests.Count);
        history = await client.GetFromJsonAsync<HistoryResponse>($"/api/conversations/{id}/messages", ChatJson.Options);
        Assert.Equal(2, history!.Messages.Count);
    }

    [Fact]
    public async Task Sweep_keeps_a_recent_dialog_and_one_waiting_for_a_manager()
    {
        var (_, recent) = await DialogAsync("Нужна почта");
        await BackdateAsync(recent, hours: 23);
        var (handedClient, handedOff) = await DialogAsync("Позовите менеджера");
        await BackdateAsync(handedOff, hours: 48);

        await SweepAsync();

        Assert.Null(await EndedAtAsync(recent));
        Assert.Null(await EndedAtAsync(handedOff));

        // The client can still write to the manager: the message is accepted, the agent is not called.
        await using (var sse = await SseStream.OpenAsync(handedClient, $"/api/conversations/{handedOff}/events"))
        {
            var response = await handedClient.PostAsJsonAsync($"/api/conversations/{handedOff}/messages", new { text = "Ау?" });
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
            await sse.ReadUntilAsync(e => e.Type == "status"
                && e.Data.TryGetProperty("code", out var code) && code.GetString() == ChatStatusCodes.WaitingManager);
        }

        // Once the manager closes the ticket, silence ends the dialog like any other.
        var manager = await _factory.ManagerClientAsync();
        (await manager.PostAsJsonAsync($"/api/manager/tickets/{_ticketId}/close", new { })).EnsureSuccessStatusCode();
        await BackdateAsync(handedOff, hours: 25);
        await SweepAsync();
        Assert.NotNull(await EndedAtAsync(handedOff));
    }

    [Fact]
    public async Task Sweep_does_not_end_webim_dialogs()
    {
        var (_, id) = await DialogAsync("Нужна почта");
        await DbCommandHook.ExecuteAsync(_factory.ConnectionString, """
            INSERT INTO gateway.webim_chats (chat_id, conversation_id, status, last_event_id, greeted, redirect_pending, created_at, updated_at)
            VALUES ($1, $2, 'closed', 0, true, false, now(), now())
            """, Random.Shared.NextInt64(1, long.MaxValue), id);
        await BackdateAsync(id, hours: 72);

        await SweepAsync();

        Assert.Null(await EndedAtAsync(id));
    }

    [Fact]
    public async Task A_message_to_an_idle_dialog_ends_it_even_before_the_sweep()
    {
        var (client, id) = await DialogAsync("Нужна почта");
        await BackdateAsync(id, hours: 25);
        Assert.Null(await EndedAtAsync(id));

        var response = await client.PostAsJsonAsync($"/api/conversations/{id}/messages", new { text = "Я вернулся" });

        await AssertEndedAsync(response);
        Assert.NotNull(await EndedAtAsync(id));
    }

    [Fact]
    public async Task A_message_racing_with_the_end_is_refused_and_not_saved()
    {
        var (client, id) = await DialogAsync("Нужна почта");

        // The sweep ends the dialog after the POST has checked it and before the message is appended.
        _factory.DbHook.Arm(
            sql => sql.Contains("last_event_id = last_event_id + 1", StringComparison.Ordinal),
            () => DbCommandHook.ExecuteAsync(_factory.ConnectionString,
                "UPDATE gateway.conversations SET ended_at = now(), end_reason = 'idle' WHERE id = $1", id));

        var response = await client.PostAsJsonAsync($"/api/conversations/{id}/messages", new { text = "Успею?" });

        await AssertEndedAsync(response);
        var history = await client.GetFromJsonAsync<HistoryResponse>($"/api/conversations/{id}/messages", ChatJson.Options);
        Assert.Equal(2, history!.Messages.Count);
    }

    [Fact]
    public async Task Cabinet_shows_ended_dialogs_and_counts_them_in_the_metrics()
    {
        var manager = await _factory.ManagerClientAsync();
        var before = await manager.GetFromJsonAsync<JsonElement>("/api/manager/metrics");

        var (alone, aloneId) = await DialogAsync("Нужна почта");
        var (handed, handedId) = await DialogAsync("Позовите менеджера");
        (await manager.PostAsJsonAsync($"/api/manager/tickets/{_ticketId}/close", new { })).EnsureSuccessStatusCode();
        var (_, activeId) = await DialogAsync("Нужен антивирус");

        // Both are agent's dialogs while they go on (the closed ticket gave the second one back to the agent).
        Assert.Contains(aloneId, await ListAsync(manager, "agent"));
        Assert.Contains(handedId, await ListAsync(manager, "agent"));

        foreach (var (client, id) in new[] { (alone, aloneId), (handed, handedId) })
        {
            await BackdateAsync(id, hours: 25);
            await AssertEndedAsync(await client.PostAsJsonAsync($"/api/conversations/{id}/messages", new { text = "Ещё вопрос" }));
        }

        var agent = await ListAsync(manager, "agent");
        Assert.DoesNotContain(aloneId, agent);
        Assert.DoesNotContain(handedId, agent);
        Assert.Contains(activeId, agent);
        var ended = await ListAsync(manager, "ended");
        Assert.Contains(aloneId, ended);
        Assert.Contains(handedId, ended);
        Assert.DoesNotContain(activeId, ended);

        var card = await manager.GetFromJsonAsync<JsonElement>($"/api/manager/conversations/{aloneId}");
        Assert.Equal("idle", card.GetProperty("conversation").GetProperty("endReason").GetString());
        Assert.NotEqual(JsonValueKind.Null, card.GetProperty("conversation").GetProperty("endedAt").ValueKind);
        var active = await manager.GetFromJsonAsync<JsonElement>($"/api/manager/conversations/{activeId}");
        Assert.Equal(JsonValueKind.Null, active.GetProperty("conversation").GetProperty("endedAt").ValueKind);

        // Closed without a person: ended and never handed off. The handed-off one ended too, but a manager was involved.
        var after = await manager.GetFromJsonAsync<JsonElement>("/api/manager/metrics");
        Assert.Equal(before.GetProperty("ended").GetInt32() + 2, after.GetProperty("ended").GetInt32());
        Assert.Equal(before.GetProperty("closedWithoutHuman").GetInt32() + 1, after.GetProperty("closedWithoutHuman").GetInt32());
        var endedCount = after.GetProperty("ended").GetInt32();
        var withoutHuman = after.GetProperty("closedWithoutHuman").GetInt32();
        Assert.Equal(Math.Round((double)withoutHuman / endedCount, 4), after.GetProperty("withoutHumanShare").GetDouble());
    }

    private async Task<(HttpClient Client, Guid Id)> DialogAsync(string text)
    {
        var (client, conversation) = await _factory.StartConversationAsync();
        var url = $"/api/conversations/{conversation.Id}";
        await using var sse = await SseStream.OpenAsync(client, $"{url}/events");
        (await client.PostAsJsonAsync($"{url}/messages", new { text })).EnsureSuccessStatusCode();
        await sse.ReadTurnsAsync(1);
        return (client, conversation.Id);
    }

    // Moves the whole dialog into the past: the conversation, its messages and tickets.
    private async Task BackdateAsync(Guid id, int hours)
    {
        foreach (var table in new[] { "conversations", "messages", "tickets" })
        {
            var key = table == "conversations" ? "id" : "conversation_id";
            await DbCommandHook.ExecuteAsync(_factory.ConnectionString,
                $"UPDATE gateway.{table} SET created_at = now() - make_interval(hours => $2) WHERE {key} = $1", id, hours);
        }
    }

    private Task<int> SweepAsync() =>
        _factory.Services.GetRequiredService<IdleConversationSweeper>().SweepAsync(CancellationToken.None);

    private async Task<DateTimeOffset?> EndedAtAsync(Guid id)
    {
        await using var connection = new Npgsql.NpgsqlConnection(_factory.ConnectionString);
        await connection.OpenAsync();
        await using var command = new Npgsql.NpgsqlCommand("SELECT ended_at FROM gateway.conversations WHERE id = $1", connection);
        command.Parameters.Add(new Npgsql.NpgsqlParameter { Value = id });
        var value = await command.ExecuteScalarAsync();
        return value is DateTime dt ? new DateTimeOffset(dt, TimeSpan.Zero) : null;
    }

    private static async Task AssertEndedAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("conversation_ended", problem.GetProperty("code").GetString());
        Assert.NotEqual(JsonValueKind.Null, problem.GetProperty("endedAt").ValueKind);
    }

    private static async Task<Guid[]> ListAsync(HttpClient manager, string filter) =>
        (await manager.GetFromJsonAsync<JsonElement>($"/api/manager/conversations?filter={filter}&limit=200"))
            .GetProperty("items").EnumerateArray().Select(i => i.GetProperty("conversationId").GetGuid()).ToArray();
}
