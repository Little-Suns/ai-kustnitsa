using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using WireMock;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Types;
using WireMock.Util;

namespace Llm.Tests;

public sealed class LlmClientTests : IDisposable
{
    private const string ChatPath = "/v1/chat/completions";
    private const string EmbeddingsPath = "/v1/embeddings";

    private readonly FakeOpenAiServer _fake = new();

    [Fact]
    public async Task Chat_returns_answer_and_usage()
    {
        _fake.Server.Given(Request.Create().WithPath(ChatPath).UsingPost())
            .RespondWith(Json(FakeOpenAiServer.ChatCompletion("Здравствуйте!", promptTokens: 12, completionTokens: 3)));
        using var host = _fake.CreateHost();
        var chat = host.Services.GetRequiredService<IChatClient>();

        var response = await chat.GetResponseAsync("Привет");

        Assert.Equal("Здравствуйте!", response.Text);
        var usage = host.Services.GetRequiredService<LlmUsageCalculator>().From(response);
        Assert.Equal(new LlmUsage(FakeOpenAiServer.ChatModel, 12, 3, 15, (12 * 100m + 3 * 400m) / 1_000_000m), usage);

        var request = Assert.Single(_fake.Server.LogEntries).RequestMessage!;
        Assert.Equal($"Bearer {FakeOpenAiServer.ApiKey}", request.Headers!["Authorization"].Single());
        var body = JsonNode.Parse(request.Body!)!;
        Assert.Equal(FakeOpenAiServer.ChatModel, (string?)body["model"]);
        Assert.Equal("Привет", (string?)body["messages"]![0]!["content"]);

        Assert.Contains(_fake.Logs, l => l.StartsWith("Llm.Chat:") && l.Contains("12 in / 3 out"));
    }

    [Fact]
    public async Task Chat_invokes_tool_and_sends_result_back_to_model()
    {
        _fake.Server.Given(Request.Create().WithPath(ChatPath).UsingPost())
            .InScenario("tools").WillSetStateTo("tool-called")
            .RespondWith(Json(FakeOpenAiServer.ToolCallCompletion(
                "call_1", "get_price", new { sku = "KAS-1" }, promptTokens: 20, completionTokens: 7)));
        _fake.Server.Given(Request.Create().WithPath(ChatPath).UsingPost())
            .InScenario("tools").WhenStateIs("tool-called")
            .RespondWith(Json(FakeOpenAiServer.ChatCompletion("Цена 12990 ₽", promptTokens: 30, completionTokens: 5)));
        using var host = _fake.CreateHost();
        var chat = host.Services.GetRequiredService<IChatClient>();
        string? calledWith = null;
        var tool = AIFunctionFactory.Create(
            (string sku) =>
            {
                calledWith = sku;
                return 12990;
            },
            "get_price",
            "Returns product price in rubles");

        var response = await chat.GetResponseAsync("Сколько стоит KAS-1?", new ChatOptions { Tools = [tool] });

        Assert.Equal("Цена 12990 ₽", response.Text);
        Assert.Equal("KAS-1", calledWith);

        var requests = _fake.Server.LogEntries.Select(e => JsonNode.Parse(e.RequestMessage!.Body!)!).ToList();
        Assert.Equal(2, requests.Count);
        Assert.Equal("get_price", (string?)requests[0]["tools"]![0]!["function"]!["name"]);
        var toolMessage = requests[1]["messages"]!.AsArray().Single(m => (string?)m!["role"] == "tool")!;
        Assert.Equal("call_1", (string?)toolMessage["tool_call_id"]);
        Assert.Contains("12990", toolMessage["content"]!.ToJsonString());

        // Usage of a call with tools covers both round-trips: the agent writes it to the journal as one line.
        var usage = host.Services.GetRequiredService<LlmUsageCalculator>().From(response);
        Assert.Equal(50, usage.InputTokens);
        Assert.Equal(12, usage.OutputTokens);
    }

    [Fact]
    public async Task Embeddings_are_batched_with_limited_parallelism_and_keep_order()
    {
        var inFlight = 0;
        var maxInFlight = 0;
        _fake.Server.Given(Request.Create().WithPath(EmbeddingsPath).UsingPost())
            .RespondWith(Response.Create().WithCallback(request =>
            {
                var current = Interlocked.Increment(ref inFlight);
                InterlockedMax(ref maxInFlight, current);
                Thread.Sleep(150);
                Interlocked.Decrement(ref inFlight);
                return EmbeddingsResponse(request);
            }));
        using var host = _fake.CreateHost(new Dictionary<string, string?>
        {
            ["Llm:EmbeddingBatchSize"] = "3",
            ["Llm:MaxParallelEmbeddings"] = "2",
        });
        var generator = host.Services.GetRequiredService<IEmbeddingGenerator<string, Embedding<float>>>();
        var inputs = Enumerable.Range(0, 10).Select(i => $"text {i}").ToArray();

        var embeddings = await generator.GenerateAsync(inputs);

        Assert.Equal(10, embeddings.Count);
        for (var i = 0; i < inputs.Length; i++)
        {
            Assert.Equal(FakeOpenAiServer.Dimensions, embeddings[i].Vector.Length);
            Assert.Equal(i, embeddings[i].Vector.Span[0]);
        }

        var requests = _fake.Server.LogEntries.Select(e => JsonNode.Parse(e.RequestMessage!.Body!)!).ToList();
        Assert.Equal([3, 3, 3, 1], requests.Select(r => r["input"]!.AsArray().Count).Order().Reverse());
        Assert.All(requests, r => Assert.Equal(FakeOpenAiServer.Dimensions, (int)r["dimensions"]!));
        Assert.All(requests, r => Assert.Equal(FakeOpenAiServer.EmbeddingModel, (string?)r["model"]));
        Assert.InRange(maxInFlight, 1, 2);
        Assert.Equal(10, embeddings.Usage?.InputTokenCount);
        Assert.Equal(4, _fake.Logs.Count(l => l.StartsWith("Llm.Embeddings:")));
    }

    [Fact]
    public async Task Embeddings_with_wrong_dimensions_fail()
    {
        _fake.Server.Given(Request.Create().WithPath(EmbeddingsPath).UsingPost())
            .RespondWith(Response.Create().WithCallback(request => EmbeddingsResponse(request, dimensions: 3)));
        using var host = _fake.CreateHost();
        var generator = host.Services.GetRequiredService<IEmbeddingGenerator<string, Embedding<float>>>();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => generator.GenerateAsync(["text 0"]));

        Assert.Contains("EmbeddingDimensions", error.Message);
    }

    [Fact]
    public async Task Chat_retries_on_429()
    {
        _fake.Server.Given(Request.Create().WithPath(ChatPath).UsingPost())
            .InScenario("retry").WillSetStateTo("rate-limited")
            .RespondWith(Response.Create().WithStatusCode(429).WithHeader("Retry-After", "0")
                .WithBody("""{"error":{"message":"Rate limit","type":"rate_limit_exceeded"}}"""));
        _fake.Server.Given(Request.Create().WithPath(ChatPath).UsingPost())
            .InScenario("retry").WhenStateIs("rate-limited")
            .RespondWith(Json(FakeOpenAiServer.ChatCompletion("ok", 1, 1)));
        using var host = _fake.CreateHost();
        var chat = host.Services.GetRequiredService<IChatClient>();

        var response = await chat.GetResponseAsync("ping");

        Assert.Equal("ok", response.Text);
        Assert.Equal(2, _fake.Server.LogEntries.Count());
    }

    // T-524: an unknown tool name (or any call while no tools are offered) used to loop up to 40 paid model calls.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Unknown_tool_call_costs_exactly_one_request(bool withTools)
    {
        _fake.Server.Given(Request.Create().WithPath(ChatPath).UsingPost())
            .RespondWith(Json(FakeOpenAiServer.ToolCallCompletion("call_1", "made_up", new { x = 1 }, 10, 5)));
        using var host = _fake.CreateHost();
        var chat = host.Services.GetRequiredService<IChatClient>();
        var options = withTools
            ? new ChatOptions { Tools = [AIFunctionFactory.Create(() => 1, "get_price", "Price")] }
            : new ChatOptions();

        var response = await chat.GetResponseAsync("ping", options);

        Assert.Single(_fake.Server.LogEntries);
        Assert.Equal("made_up", Assert.Single(response.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>()).Name);
    }

    [Fact]
    public async Task Chat_does_not_retry_429_insufficient_quota()
    {
        _fake.Server.Given(Request.Create().WithPath(ChatPath).UsingPost())
            .RespondWith(Response.Create().WithStatusCode(429).WithHeader("Content-Type", "application/json")
                .WithBody("""{"error":{"message":"You exceeded your current quota","type":"insufficient_quota","code":"insufficient_quota"}}"""));
        using var host = _fake.CreateHost();
        var chat = host.Services.GetRequiredService<IChatClient>();

        await Assert.ThrowsAnyAsync<Exception>(() => chat.GetResponseAsync("ping"));

        Assert.Single(_fake.Server.LogEntries);
    }

    [Fact]
    public async Task Only_llm_retries_apply_standard_resilience_handler_is_removed()
    {
        _fake.Server.Given(Request.Create().WithPath(ChatPath).UsingPost())
            .RespondWith(Response.Create().WithStatusCode(503));
        using var host = _fake.CreateHost(new Dictionary<string, string?> { ["Llm:MaxRetries"] = "1" });
        var chat = host.Services.GetRequiredService<IChatClient>();

        await Assert.ThrowsAnyAsync<Exception>(() => chat.GetResponseAsync("ping"));

        // 1 attempt + 1 retry; the ServiceDefaults standard handler would have added its own retries.
        Assert.Equal(2, _fake.Server.LogEntries.Count());
    }

    [Fact]
    public void Missing_configuration_fails_on_resolve_not_on_startup()
    {
        using var host = _fake.CreateHost(new Dictionary<string, string?> { ["Llm:BaseUrl"] = "" });

        var error = Assert.Throws<InvalidOperationException>(() => host.Services.GetRequiredService<IChatClient>());

        Assert.Contains("Llm:BaseUrl", error.Message);
    }

    public void Dispose() => _fake.Dispose();

    private static IResponseBuilder Json(string body) =>
        Response.Create().WithStatusCode(200).WithHeader("Content-Type", "application/json").WithBody(body);

    // Answers every input "text N" with vector [N, 0, 0, ...]; supports float and base64 encodings.
    private static ResponseMessage EmbeddingsResponse(IRequestMessage request, int dimensions = FakeOpenAiServer.Dimensions)
    {
        var body = JsonNode.Parse(request.Body!)!;
        var inputs = body["input"]!.AsArray().Select(i => (string)i!).ToList();
        var base64 = (string?)body["encoding_format"] == "base64";

        var data = new JsonArray();
        for (var i = 0; i < inputs.Count; i++)
        {
            var vector = new float[dimensions];
            vector[0] = int.Parse(inputs[i].Split(' ')[1]);
            data.Add(new JsonObject
            {
                ["object"] = "embedding",
                ["index"] = i,
                ["embedding"] = base64
                    ? Convert.ToBase64String(vector.SelectMany(BitConverter.GetBytes).ToArray())
                    : new JsonArray(vector.Select(v => (JsonNode)v).ToArray()),
            });
        }

        var json = new JsonObject
        {
            ["object"] = "list",
            ["data"] = data,
            ["model"] = FakeOpenAiServer.EmbeddingModel,
            ["usage"] = new JsonObject { ["prompt_tokens"] = inputs.Count, ["total_tokens"] = inputs.Count },
        }.ToJsonString();

        return new ResponseMessage
        {
            StatusCode = 200,
            Headers = new Dictionary<string, WireMockList<string>> { ["Content-Type"] = new("application/json") },
            BodyData = new BodyData
            {
                BodyAsString = json,
                DetectedBodyType = BodyType.String,
                Encoding = Encoding.UTF8,
            },
        };
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int current;
        while ((current = Volatile.Read(ref target)) < value
               && Interlocked.CompareExchange(ref target, value, current) != current)
        {
        }
    }
}
