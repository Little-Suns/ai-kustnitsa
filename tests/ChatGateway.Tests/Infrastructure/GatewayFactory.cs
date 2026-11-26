using System.Net.Http.Headers;
using System.Net.Http.Json;
using ChatGateway.AgentApi;
using ChatGateway.Conversations;
using ChatGateway.Data;
using Microsoft.Extensions.Logging;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace ChatGateway.Tests.Infrastructure;

// The gateway against a real Postgres (Testcontainers) with the agent replaced by FakeAgent.
public sealed class GatewayFactory(PostgresFixture postgres, IDictionary<string, string?>? settings = null)
    : WebApplicationFactory<Program>
{
    public const string ManagerLogin = "manager";
    public const string ManagerPassword = "secret-pass";

    public FakeAgent Agent { get; } = new();

    public DbCommandHook DbHook { get; } = new();

    public LogCapture Logs { get; } = new();

    public string ConnectionString => postgres.ConnectionString;

    // A client with a manager session: the HttpOnly cookie set by POST /api/manager/login (the client keeps cookies).
    public async Task<HttpClient> ManagerClientAsync()
    {
        var client = CreateClient();
        var response = await client.PostAsJsonAsync("/api/manager/login", new { login = ManagerLogin, password = ManagerPassword });
        response.EnsureSuccessStatusCode();
        return client;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("ConnectionStrings:db", postgres.ConnectionString);
        builder.UseSetting("services:agent:http:0", "http://agent.test");
        builder.UseSetting("Sse:HeartbeatSeconds", "1");
        builder.UseSetting("Manager:Login", ManagerLogin);
        builder.UseSetting("Manager:Password", ManagerPassword);
        foreach (var (key, value) in settings ?? new Dictionary<string, string?>())
        {
            builder.UseSetting(key, value);
        }

        builder.ConfigureLogging(logging => logging.AddProvider(Logs));
        builder.ConfigureTestServices(services =>
        {
            services.ConfigureDbContext<GatewayDbContext>(o => o.AddInterceptors(DbHook));
            services.AddHttpClient<AgentClient>().ConfigurePrimaryHttpMessageHandler(() => Agent);
            services.AddHttpClient<AgentJournalClient>().ConfigurePrimaryHttpMessageHandler(() => Agent);
        });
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
