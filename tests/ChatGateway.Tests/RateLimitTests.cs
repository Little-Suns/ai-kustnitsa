using System.Net;
using System.Net.Http.Json;
using ChatGateway.Tests.Infrastructure;

namespace ChatGateway.Tests;

[Collection(PostgresCollection.Name)]
public sealed class RateLimitTests(PostgresFixture postgres) : IAsyncLifetime
{
    private readonly GatewayFactory _factory = new(postgres, new Dictionary<string, string?>
    {
        ["RateLimits:ConversationsPerIpPerMinute"] = "3",
        ["RateLimits:MessagesPerConversationPerMinute"] = "2",
    });

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await _factory.DisposeAsync();

    [Fact]
    public async Task Messages_are_limited_per_conversation()
    {
        var (client, conversation) = await _factory.StartConversationAsync();
        var url = $"/api/conversations/{conversation.Id}/messages";

        Assert.Equal(HttpStatusCode.Accepted, (await client.PostAsJsonAsync(url, new { text = "1" })).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await client.PostAsJsonAsync(url, new { text = "2" })).StatusCode);
        var limited = await client.PostAsJsonAsync(url, new { text = "3" });

        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.True(limited.Headers.RetryAfter is not null);

        // Another conversation has its own budget.
        var (otherClient, other) = await _factory.StartConversationAsync();
        Assert.Equal(HttpStatusCode.Accepted,
            (await otherClient.PostAsJsonAsync($"/api/conversations/{other.Id}/messages", new { text = "1" })).StatusCode);
    }

    [Fact]
    public async Task Conversations_are_limited_per_ip()
    {
        var client = _factory.CreateClient();
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 4; i++)
        {
            statuses.Add((await client.PostAsync("/api/conversations", null)).StatusCode);
        }

        Assert.Equal([HttpStatusCode.Created, HttpStatusCode.Created, HttpStatusCode.Created, HttpStatusCode.TooManyRequests], statuses);
    }
}
