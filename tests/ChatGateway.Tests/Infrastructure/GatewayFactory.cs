using System.Net.Http.Headers;
using System.Net.Http.Json;
using ChatGateway.AgentApi;
using ChatGateway.Conversations;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace ChatGateway.Tests.Infrastructure;

// The gateway against a real Postgres (Testcontainers) with the agent replaced by FakeAgent.
public sealed class GatewayFactory(PostgresFixture postgres, IDictionary<string, string?>? settings = null)
    : WebApplicationFactory<Program>
{
    public FakeAgent Agent { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("ConnectionStrings:db", postgres.ConnectionString);
        builder.UseSetting("services:agent:http:0", "http://agent.test");
        builder.UseSetting("Sse:HeartbeatSeconds", "1");
        foreach (var (key, value) in settings ?? new Dictionary<string, string?>())
        {
            builder.UseSetting(key, value);
        }

        builder.ConfigureTestServices(services =>
            services.AddHttpClient<AgentClient>().ConfigurePrimaryHttpMessageHandler(() => Agent));
    }

    public async Task<(HttpClient Client, CreateConversationResponse Conversation)> StartConversationAsync()
    {
        var client = CreateClient();
        var response = await client.PostAsync("/api/conversations", null);
        response.EnsureSuccessStatusCode();
        var conversation = (await response.Content.ReadFromJsonAsync<CreateConversationResponse>())!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", conversation.Token);
        return (client, conversation);
    }
}
