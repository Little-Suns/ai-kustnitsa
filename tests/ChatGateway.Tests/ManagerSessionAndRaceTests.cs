using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ChatGateway.Data;
using ChatGateway.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ChatGateway.Tests;

// Manager sessions (logout really ends them) and ticket transitions racing with the manager closing the ticket.
[Collection(PostgresCollection.Name)]
public sealed class ManagerSessionAndRaceTests(PostgresFixture postgres) : IAsyncLifetime
{
    private readonly GatewayFactory _factory = new(postgres);

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await _factory.DisposeAsync();

    [Fact]
    public async Task Login_keeps_the_token_out_of_the_body_and_logout_revokes_it()
    {
        var browser = _factory.CreateClient();
        var login = await browser.PostAsJsonAsync("/api/manager/login",
            new { login = GatewayFactory.ManagerLogin, password = GatewayFactory.ManagerPassword });
        login.EnsureSuccessStatusCode();
        var body = await login.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(body.TryGetProperty("token", out _), "the session token is HttpOnly-cookie only");
        Assert.Equal("Менеджер", body.GetProperty("name").GetString());

        var cookie = login.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("manager_session=", StringComparison.Ordinal));
        var session = cookie.Split(';')[0];

        // A copy of the cookie (stolen, or a second tab) works until logout...
        var copy = _factory.CreateClient(new() { HandleCookies = false });
        copy.DefaultRequestHeaders.Add("Cookie", session);
        Assert.Equal(HttpStatusCode.OK, (await copy.GetAsync("/api/manager/tickets")).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await browser.PostAsync("/api/manager/logout", null)).StatusCode);

        // ...and not after it: logout ends the session on the server, not only in this browser.
        Assert.Equal(HttpStatusCode.Unauthorized, (await copy.GetAsync("/api/manager/tickets")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync("/api/manager/tickets")).StatusCode);

        // Other sessions stay alive.
        var other = await _factory.ManagerClientAsync();
        Assert.Equal(HttpStatusCode.OK, (await other.GetAsync("/api/manager/tickets")).StatusCode);
    }

    [Fact]
    public async Task Take_does_not_reopen_a_ticket_closed_meanwhile()
    {
        var (ticketId, _, _) = await OpenTicketAsync();
        var manager = await _factory.ManagerClientAsync();

        // Another manager closes the ticket after Take has read it and before it writes.
        _factory.DbHook.Arm(
            sql => sql.Contains("UPDATE", StringComparison.Ordinal) && sql.Contains("tickets", StringComparison.Ordinal),
            () => CloseTicketAsync(ticketId));
        var take = await manager.PostAsJsonAsync($"/api/manager/tickets/{ticketId}/take", new { name = "Анна" });

        Assert.Equal(HttpStatusCode.Conflict, take.StatusCode);
        Assert.Equal("closed", await TicketStatusAsync(ticketId));
    }

    [Fact]
    public async Task Client_message_goes_to_the_agent_when_the_ticket_is_closed_while_routing()
    {
        var (ticketId, client, conversation) = await OpenTicketAsync();
        var url = $"/api/conversations/{conversation}";
        await using var sse = await SseStream.OpenAsync(client, $"{url}/events");

        // The turn saw an active ticket; the manager closes it before the turn marks the message as waiting.
        _factory.DbHook.Arm(
            sql => sql.Contains("UPDATE", StringComparison.Ordinal) && sql.Contains("last_client_message_at", StringComparison.Ordinal),
            () => CloseTicketAsync(ticketId));
        await client.PostAsJsonAsync($"{url}/messages", new { text = "Есть кто?" });

        // Nobody would ever read a "waiting for the manager" message of a closed ticket: the agent answers instead.
        var turn = await sse.ReadUntilAsync(e => e.IsTurnEnd);
        Assert.DoesNotContain(turn, e => e.Type == "status" && e.Data.GetProperty("code").GetString() == "waiting_manager");
        Assert.Equal("Эхо: Есть кто?", turn[^1].Data.GetProperty("text").GetString());
        Assert.Contains(_factory.Agent.Requests, r => r.Text == "Есть кто?");
    }

    // An open ticket of a new conversation, as after a handoff.
    private async Task<(string TicketId, HttpClient Client, Guid Conversation)> OpenTicketAsync()
    {
        var (client, conversation) = await _factory.StartConversationAsync();
        var ticketId = "H-" + Guid.NewGuid().ToString("N")[..8];
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        db.Tickets.Add(new Ticket
        {
            Id = ticketId,
            ConversationId = conversation.Id,
            TurnId = Guid.NewGuid(),
            Reason = "no_price",
            Summary = "Нет цены",
            Status = "open",
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow,
        });
        await db.SaveChangesAsync();
        return (ticketId, client, conversation.Id);
    }

    private Task CloseTicketAsync(string ticketId) =>
        DbCommandHook.ExecuteAsync(_factory.ConnectionString,
            "UPDATE gateway.tickets SET status = 'closed', closed_at = now(), updated_at = now() WHERE id = $1", ticketId);

    private async Task<string> TicketStatusAsync(string ticketId)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        return await db.Tickets.AsNoTracking().Where(t => t.Id == ticketId).Select(t => t.Status).SingleAsync();
    }
}
