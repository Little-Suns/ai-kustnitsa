using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Testcontainers.PostgreSql;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;

namespace Agent.Tests.Infrastructure;

// One Postgres container (same image as the stand) for the agent integration tests; requires Docker.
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

/// <summary>
/// The agent against real Postgres, a fake OpenAI-compatible model (WireMock, scripted answers in order) and
/// fake Catalog / Knowledge (WireMock) reached through service discovery.
/// </summary>
public sealed class AgentHost : WebApplicationFactory<Program>
{
    public const string PublicBaseUrl = "https://chat.example.test";

    private readonly PostgresFixture _postgres;
    private readonly IReadOnlyDictionary<string, string?> _settings;
    private readonly ConcurrentQueue<string> _completions = new();

    public AgentHost(PostgresFixture postgres, IReadOnlyDictionary<string, string?>? settings = null)
    {
        _postgres = postgres;
        _settings = settings ?? new Dictionary<string, string?>();
        Llm.Given(Request.Create().WithPath("/v1/chat/completions").UsingPost())
            .RespondWith(Response.Create().WithCallback(_ => new WireMock.ResponseMessage
            {
                StatusCode = _completions.TryDequeue(out var body) ? 200 : 500,
                Headers = new Dictionary<string, WireMock.Types.WireMockList<string>>
                    { ["Content-Type"] = new("application/json") },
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

    public WireMockServer Knowledge { get; } = WireMockServer.Start();

    /// <summary>Scripts the next model answers, in order.</summary>
    public void Model(params string[] completions)
    {
        foreach (var c in completions)
        {
            _completions.Enqueue(c);
        }
    }

    public void CatalogTool(string tool, object answer, int status = 200) =>
        Catalog.Given(Request.Create().WithPath($"/tools/{tool}").UsingPost())
            .RespondWith(Response.Create().WithStatusCode(status).WithHeader("Content-Type", "application/json")
                .WithBody(answer as string ?? JsonSerializer.Serialize(answer)));

    /// <summary>Bodies of the requests the model got, in order.</summary>
    public List<JsonNode> ModelRequests() =>
        Llm.LogEntries.OrderBy(e => e.RequestMessage!.DateTime).Select(e => JsonNode.Parse(e.RequestMessage!.Body!)!).ToList();

    public List<JsonNode> CatalogRequests(string tool) =>
        Catalog.LogEntries.Where(e => e.RequestMessage!.Path == $"/tools/{tool}")
            .Select(e => JsonNode.Parse(e.RequestMessage!.Body!)!).ToList();

    public async Task<List<JsonElement>> TurnAsync(Guid conversationId, string text, Guid? turnId = null, object[]? history = null)
    {
        var client = CreateClient();
        var response = await client.PostAsJsonAsync("/api/turns", new
        {
            conversationId,
            turnId = turnId ?? Guid.NewGuid(),
            text,
            history = history ?? [],
        });
        response.EnsureSuccessStatusCode();
        Assert.StartsWith("application/x-ndjson", response.Content.Headers.ContentType?.ToString());
        var body = await response.Content.ReadAsStringAsync();
        return body.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => JsonDocument.Parse(line).RootElement.Clone())
            .ToList();
    }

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
        builder.UseSetting("services:knowledge:http:0", Knowledge.Url);
        builder.UseSetting("Agent:DeltaDelayMs", "0");
        builder.UseSetting("Agent:PublicBaseUrl", PublicBaseUrl);
        builder.UseSetting("Agent:ManagerHours:Days", ""); // no after-hours note unless a test sets the hours
        foreach (var (key, value) in _settings)
        {
            builder.UseSetting(key, value);
        }
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        Llm.Stop();
        Catalog.Stop();
        Knowledge.Stop();
    }
}

/// <summary>OpenAI chat.completions bodies.</summary>
public static class Completions
{
    public static string Text(string content, int promptTokens = 100, int completionTokens = 20) =>
        Build(new JsonObject { ["role"] = "assistant", ["content"] = content }, "stop", promptTokens, completionTokens);

    public static string Tool(string function, object arguments, int promptTokens = 100, int completionTokens = 10) =>
        Tools([(function, arguments)], promptTokens, completionTokens);

    public static string Tools(IReadOnlyList<(string Function, object Arguments)> calls, int promptTokens = 100, int completionTokens = 10) =>
        Build(
            new JsonObject
            {
                ["role"] = "assistant",
                ["content"] = null,
                ["tool_calls"] = new JsonArray(calls.Select(c => (JsonNode)new JsonObject
                {
                    ["id"] = "call_" + Guid.NewGuid().ToString("N")[..8],
                    ["type"] = "function",
                    ["function"] = new JsonObject
                    {
                        ["name"] = c.Function,
                        ["arguments"] = JsonSerializer.Serialize(c.Arguments),
                    },
                }).ToArray()),
            },
            "tool_calls", promptTokens, completionTokens);

    private static string Build(JsonObject message, string finishReason, int promptTokens, int completionTokens) =>
        new JsonObject
        {
            ["id"] = "chatcmpl-" + Guid.NewGuid().ToString("N"),
            ["object"] = "chat.completion",
            ["created"] = 1_760_000_000,
            ["model"] = "test-chat",
            ["choices"] = new JsonArray(new JsonObject
            {
                ["index"] = 0,
                ["message"] = message,
                ["finish_reason"] = finishReason,
            }),
            ["usage"] = new JsonObject
            {
                ["prompt_tokens"] = promptTokens,
                ["completion_tokens"] = completionTokens,
                ["total_tokens"] = promptTokens + completionTokens,
            },
        }.ToJsonString();
}
