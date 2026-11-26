using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Agent.Tests;

// The echo stub of POST /api/turns (docs/agent-contract.md); replaced by the real agent in T-501.
public sealed class EchoTurnTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;

    public EchoTurnTests(WebApplicationFactory<Program> factory)
    {
        _factory = factory.WithWebHostBuilder(b => b
            .UseSetting("Database:MigrateOnStartup", "false")
            .UseSetting("EchoStub:DelayMs", "0"));
    }

    [Fact]
    public async Task Echo_streams_status_deltas_and_final_message()
    {
        var events = await RunTurnAsync("Привет, агент");

        Assert.Equal("status", events[0].GetProperty("type").GetString());
        var deltas = events.Where(e => e.GetProperty("type").GetString() == "text-delta")
            .Select(e => e.GetProperty("text").GetString()).ToList();
        var final = events[^1];
        Assert.Equal("message", final.GetProperty("type").GetString());
        Assert.Equal(string.Concat(deltas), final.GetProperty("text").GetString());
        Assert.Contains("Привет, агент", final.GetProperty("text").GetString());
        Assert.Equal(2, final.GetProperty("buttons").GetArrayLength());
    }

    [Fact]
    public async Task Handoff_command_emits_handoff_and_message()
    {
        var events = await RunTurnAsync("/handoff");

        Assert.Contains(events, e => e.GetProperty("type").GetString() == "handoff");
        Assert.Equal("message", events[^1].GetProperty("type").GetString());
    }

    [Fact]
    public async Task Error_command_emits_error()
    {
        var events = await RunTurnAsync("/error");

        Assert.Equal("error", events[^1].GetProperty("type").GetString());
    }

    private async Task<List<JsonElement>> RunTurnAsync(string text)
    {
        var client = _factory.CreateClient();
        var response = await client.PostAsJsonAsync("/api/turns", new
        {
            conversationId = Guid.NewGuid(),
            turnId = Guid.NewGuid(),
            text,
            history = Array.Empty<object>(),
        });
        response.EnsureSuccessStatusCode();
        Assert.StartsWith("application/x-ndjson", response.Content.Headers.ContentType?.ToString());

        var body = await response.Content.ReadAsStringAsync();
        return body.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => JsonDocument.Parse(line).RootElement.Clone())
            .ToList();
    }
}
