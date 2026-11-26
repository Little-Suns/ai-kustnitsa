extern alias AgentApp;

using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using ChatGateway.AgentApi;
using ChatGateway.Conversations;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Testcontainers.PostgreSql;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;

namespace E2E.Tests.Infrastructure;

// One Postgres container (same image as the stand) shared by both services; requires Docker.
public sealed class PostgresFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("pgvector/pgvector:pg17")
        .WithDatabase("softline")
        .Build();

    public string ConnectionString => _container.GetConnectionString();

    public Task InitializeAsync() => _container.StartAsync();

    public Task DisposeAsync() => _container.DisposeAsync().AsTask();
}

[CollectionDefinition(Name)]
public sealed class PostgresCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "postgres";
}

/// <summary>The real agent with a fake OpenAI-compatible model (scripted answers in order) and a fake Catalog.</summary>
public sealed class AgentHost : WebApplicationFactory<AgentApp::Program>
{
    private readonly PostgresFixture _postgres;
    private readonly ConcurrentQueue<string> _completions = new();

    public AgentHost(PostgresFixture postgres)
    {
        _postgres = postgres;
        Llm.Given(Request.Create().WithPath("/v1/chat/completions").UsingPost())
            .RespondWith(Response.Create().WithCallback(_ => new WireMock.ResponseMessage
            {
                StatusCode = _completions.TryDequeue(out var body) ? 200 : 500,
                Headers = new Dictionary<string, WireMock.Types.WireMockList<string>> { ["Content-Type"] = new("application/json") },
                BodyData = new WireMock.Util.BodyData
                {
                    BodyAsString = body ?? """{"error":{"message":"no scripted completion left"}}""",
                    DetectedBodyType = WireMock.Types.BodyType.String,
                    Encoding = System.Text.Encoding.UTF8,
                },
            }));
    }

    public WireMockServer Llm { get; } = WireMockServer.Start();

    public WireMockServer Catalog { get; } = WireMockServer.Start();

    public void Model(params string[] completions)
    {
        foreach (var c in completions)
        {
            _completions.Enqueue(c);
        }
    }

    public void CatalogTool(string tool, object answer) =>
        Catalog.Given(Request.Create().WithPath($"/tools/{tool}").UsingPost())
            .RespondWith(Response.Create().WithStatusCode(200).WithHeader("Content-Type", "application/json")
                .WithBody(JsonSerializer.Serialize(answer)));

    public List<JsonNode> ModelRequests() =>
        Llm.LogEntries.OrderBy(e => e.RequestMessage!.DateTime).Select(e => JsonNode.Parse(e.RequestMessage!.Body!)!).ToList();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("ConnectionStrings:db", _postgres.ConnectionString);
        builder.UseSetting("Llm:BaseUrl", Llm.Url + "/v1");
        builder.UseSetting("Llm:ApiKey", "test-key");
        builder.UseSetting("Llm:ChatModel", "test-chat");
        builder.UseSetting("Llm:MaxRetries", "0");
        builder.UseSetting("Llm:InputPricePerMillionTokens", "100");
        builder.UseSetting("Llm:OutputPricePerMillionTokens", "400");
        builder.UseSetting("services:catalog:http:0", Catalog.Url);
        builder.UseSetting("services:knowledge:http:0", Catalog.Url);
        builder.UseSetting("Agent:DeltaDelayMs", "0");
        if (Knowledge is { } knowledge)
        {
            // search_kb goes to the real Knowledge service in memory.
            builder.UseSetting("services:knowledge:http:0", "http://knowledge.test");
            builder.ConfigureTestServices(services => services.AddHttpClient("knowledge")
                .ConfigurePrimaryHttpMessageHandler(() => knowledge.Server.CreateHandler()));
        }
    }

    /// <summary>Set before the first request: the real Knowledge service for search_kb instead of the catalog stub.</summary>
    public KnowledgeHost? Knowledge { get; init; }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        Llm.Stop();
        Catalog.Stop();
    }
}

/// <summary>The gateway talking to <see cref="AgentHost"/> in memory (turns and the journal).</summary>
public sealed class GatewayHost(PostgresFixture postgres, AgentHost agent, IDictionary<string, string?>? settings = null)
    : WebApplicationFactory<Program>
{
    /// <summary>Set before the first request: the cabinet's «База знаний» proxies to it.</summary>
    public KnowledgeHost? Knowledge { get; init; }

    public const string ManagerLogin = "manager";
    public const string ManagerPassword = "e2e-pass";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("ConnectionStrings:db", postgres.ConnectionString);
        builder.UseSetting("services:agent:http:0", "http://agent.test");
        builder.UseSetting("Sse:HeartbeatSeconds", "1");
        builder.UseSetting("Manager:Login", ManagerLogin);
        builder.UseSetting("Manager:Password", ManagerPassword);
        builder.UseSetting("services:knowledge:http:0", "http://knowledge.test");
        foreach (var (key, value) in settings ?? new Dictionary<string, string?>())
        {
            builder.UseSetting(key, value);
        }

        builder.ConfigureTestServices(services =>
        {
            services.AddHttpClient<AgentClient>().ConfigurePrimaryHttpMessageHandler(() => agent.Server.CreateHandler());
            services.AddHttpClient<AgentJournalClient>().ConfigurePrimaryHttpMessageHandler(() => agent.Server.CreateHandler());
            if (Knowledge is { } knowledge)
            {
                services.AddHttpClient<ChatGateway.Manager.KnowledgeAdminClient>()
                    .ConfigurePrimaryHttpMessageHandler(() => knowledge.Server.CreateHandler());
            }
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

    public async Task<HttpClient> ManagerClientAsync()
    {
        var client = CreateClient();
        var response = await client.PostAsJsonAsync("/api/manager/login", new { login = ManagerLogin, password = ManagerPassword });
        response.EnsureSuccessStatusCode();
        var token = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }
}

/// <summary>OpenAI chat.completions bodies.</summary>
public static class Completions
{
    public static string Text(string content) =>
        Build(new JsonObject { ["role"] = "assistant", ["content"] = content }, "stop");

    public static string Tool(string function, object arguments) =>
        Build(
            new JsonObject
            {
                ["role"] = "assistant",
                ["content"] = null,
                ["tool_calls"] = new JsonArray(new JsonObject
                {
                    ["id"] = "call_" + Guid.NewGuid().ToString("N")[..8],
                    ["type"] = "function",
                    ["function"] = new JsonObject { ["name"] = function, ["arguments"] = JsonSerializer.Serialize(arguments) },
                }),
            },
            "tool_calls");

    private static string Build(JsonObject message, string finishReason) =>
        new JsonObject
        {
            ["id"] = "chatcmpl-" + Guid.NewGuid().ToString("N"),
            ["object"] = "chat.completion",
            ["created"] = 1_760_000_000,
            ["model"] = "test-chat",
            ["choices"] = new JsonArray(new JsonObject { ["index"] = 0, ["message"] = message, ["finish_reason"] = finishReason }),
            ["usage"] = new JsonObject { ["prompt_tokens"] = 100, ["completion_tokens"] = 20, ["total_tokens"] = 120 },
        }.ToJsonString();
}
