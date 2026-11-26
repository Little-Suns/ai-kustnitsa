using System.Net;
using System.Net.Http.Json;
using ChatGateway.AgentApi;
using ChatGateway.Conversations;
using ChatGateway.Tests.Infrastructure;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace ChatGateway.Tests;

// Limits that keep a stand open to the internet affordable: agent turns, messages per IP, SSE connections.
[Collection(PostgresCollection.Name)]
public sealed class GatewayLimitsTests(PostgresFixture postgres) : IAsyncLifetime
{
    private readonly List<GatewayFactory> _factories = [];

    // Agent turns wait here until the test lets them finish.
    private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        _release.TrySetResult();
        foreach (var factory in _factories)
        {
            await factory.DisposeAsync();
        }
    }

    private GatewayFactory Factory(Dictionary<string, string?> settings, bool blockAgent = false)
    {
        var factory = new GatewayFactory(postgres, settings);
        if (blockAgent)
        {
            factory.Agent.Script = async (request, send, ct) =>
            {
                await _release.Task.WaitAsync(ct);
                await FakeAgent.Echo(request, send, ct);
            };
        }

        _factories.Add(factory);
        return factory;
    }

    [Fact]
    public async Task A_conversation_queues_a_bounded_number_of_turns()
    {
        var factory = Factory(new() { ["Turns:MaxQueuedPerConversation"] = "1" }, blockAgent: true);
        var (client, conversation) = await factory.StartConversationAsync();
        var url = $"/api/conversations/{conversation.Id}/messages";

        // One running + one waiting; the third is refused before it is saved.
        Assert.Equal(HttpStatusCode.Accepted, (await client.PostAsJsonAsync(url, new { text = "1" })).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await client.PostAsJsonAsync(url, new { text = "2" })).StatusCode);
        var refused = await client.PostAsJsonAsync(url, new { text = "3" });
        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.NotNull(refused.Headers.RetryAfter);
        var history = await client.GetFromJsonAsync<HistoryResponse>(url);
        Assert.DoesNotContain(history!.Messages, m => m.Text == "3");

        // Once the queue drains, the conversation takes messages again.
        await using var sse = await SseStream.OpenAsync(client, $"/api/conversations/{conversation.Id}/events");
        _release.TrySetResult();
        await sse.ReadTurnsAsync(2);
        Assert.Equal(HttpStatusCode.Accepted, (await client.PostAsJsonAsync(url, new { text = "4" })).StatusCode);
    }

    [Fact]
    public async Task Agent_turns_run_under_a_global_concurrency_limit()
    {
        var factory = Factory(new() { ["Turns:MaxConcurrent"] = "1" }, blockAgent: true);
        var (first, a) = await factory.StartConversationAsync();
        var (second, b) = await factory.StartConversationAsync();
        await using var sseB = await SseStream.OpenAsync(second, $"/api/conversations/{b.Id}/events");

        await first.PostAsJsonAsync($"/api/conversations/{a.Id}/messages", new { text = "первый" });
        await WaitUntilAsync(() => factory.Agent.Requests.Count == 1);
        await second.PostAsJsonAsync($"/api/conversations/{b.Id}/messages", new { text = "второй" });

        // The second turn waits for a slot and tells the client so; the agent is not called meanwhile.
        var queued = await sseB.ReadUntilAsync(e => e.Type == "status");
        Assert.Equal("queued", queued[^1].Data.GetProperty("code").GetString());
        await Task.Delay(500);
        Assert.Single(factory.Agent.Requests);

        _release.TrySetResult();
        await sseB.ReadTurnsAsync(1);
        Assert.Equal(2, factory.Agent.Requests.Count);
    }

    [Fact]
    public async Task Too_many_pending_turns_overall_are_refused()
    {
        var factory = Factory(new() { ["Turns:MaxPendingTotal"] = "2" }, blockAgent: true);
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 3; i++)
        {
            var (client, conversation) = await factory.StartConversationAsync();
            statuses.Add((await client.PostAsJsonAsync($"/api/conversations/{conversation.Id}/messages", new { text = "x" })).StatusCode);
        }

        Assert.Equal([HttpStatusCode.Accepted, HttpStatusCode.Accepted, HttpStatusCode.TooManyRequests], statuses);
    }

    [Fact]
    public async Task Messages_are_limited_per_ip_across_conversations()
    {
        var factory = Factory(new() { ["RateLimits:MessagesPerIpPerMinute"] = "3" });
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 2; i++)
        {
            var (client, conversation) = await factory.StartConversationAsync();
            var url = $"/api/conversations/{conversation.Id}/messages";
            statuses.Add((await client.PostAsJsonAsync(url, new { text = "a" })).StatusCode);
            statuses.Add((await client.PostAsJsonAsync(url, new { text = "b" })).StatusCode);
        }

        Assert.Equal([HttpStatusCode.Accepted, HttpStatusCode.Accepted, HttpStatusCode.Accepted, HttpStatusCode.TooManyRequests],
            statuses);
    }

    [Fact]
    public async Task Sse_connections_are_limited_per_conversation_and_per_ip()
    {
        var factory = Factory(new() { ["Sse:MaxConnectionsPerConversation"] = "2", ["Sse:MaxConnectionsPerIp"] = "3" });
        var (client, conversation) = await factory.StartConversationAsync();
        var url = $"/api/conversations/{conversation.Id}/events";

        var first = await SseStream.OpenAsync(client, url);
        await using var second = await SseStream.OpenAsync(client, url);
        using var third = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal(HttpStatusCode.TooManyRequests, third.StatusCode);
        Assert.NotNull(third.Headers.RetryAfter);

        // A closed stream frees its place.
        await first.DisposeAsync();
        await using var again = await OpenEventuallyAsync(client, url);

        // Per IP: another conversation from the same address gets the third place, not the fourth.
        var (otherClient, other) = await factory.StartConversationAsync();
        var otherUrl = $"/api/conversations/{other.Id}/events";
        await using var otherStream = await SseStream.OpenAsync(otherClient, otherUrl);
        using var overIp = await otherClient.GetAsync(otherUrl, HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal(HttpStatusCode.TooManyRequests, overIp.StatusCode);
    }

    [Fact]
    public async Task Notifier_forgets_a_conversation_when_its_last_subscriber_leaves()
    {
        var factory = Factory([]);
        var (client, conversation) = await factory.StartConversationAsync();
        var notifier = factory.Services.GetRequiredService<ConversationNotifier>();

        var sse = await SseStream.OpenAsync(client, $"/api/conversations/{conversation.Id}/events");
        await WaitUntilAsync(() => notifier.ConversationCount == 1);
        await sse.DisposeAsync();

        await WaitUntilAsync(() => notifier.ConversationCount == 0);
    }

    [Fact]
    public void Kestrel_caps_concurrent_connections_by_default()
    {
        var factory = Factory([]);
        var kestrel = factory.Services.GetRequiredService<IOptions<KestrelServerOptions>>().Value;
        Assert.Equal(1000, kestrel.Limits.MaxConcurrentConnections);
    }

    [Fact]
    public async Task Conversation_token_from_the_query_never_reaches_the_logs()
    {
        // Whoever turns request logging on (the usual first step when debugging) must not get tokens with it.
        var factory = Factory(new() { ["Logging:LogLevel:Microsoft.AspNetCore"] = "Information" });
        var (_, conversation) = await factory.StartConversationAsync();
        var anonymous = factory.CreateClient();

        var history = await anonymous.GetAsync($"/api/conversations/{conversation.Id}/messages?access_token={conversation.Token}");
        Assert.Equal(HttpStatusCode.OK, history.StatusCode);
        var sse = await anonymous.GetAsync(
            $"/api/conversations/{conversation.Id}/events?lastEventId=0&access_token={conversation.Token}",
            HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal(HttpStatusCode.OK, sse.StatusCode);
        sse.Dispose();
        await Task.Delay(300);

        Assert.NotEmpty(factory.Logs.Lines);
        Assert.DoesNotContain(factory.Logs.Lines, line => line.Contains(conversation.Token, StringComparison.Ordinal));
    }

    private static async Task<SseStream> OpenEventuallyAsync(HttpClient client, string url)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (true)
        {
            try
            {
                return await SseStream.OpenAsync(client, url);
            }
            catch (HttpRequestException) when (DateTime.UtcNow < deadline)
            {
                await Task.Delay(100);
            }
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutSeconds = 10)
    {
        var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("Condition not met");
            }

            await Task.Delay(50);
        }
    }
}
