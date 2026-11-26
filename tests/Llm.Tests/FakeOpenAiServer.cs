using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using WireMock.Server;

namespace Llm.Tests;

/// <summary>WireMock server posing as an OpenAI-compatible API, plus a host wired with AddServiceDefaults + AddLlm.</summary>
public sealed class FakeOpenAiServer : IDisposable
{
    public const string ApiKey = "test-key";
    public const string ChatModel = "test-chat";
    public const string EmbeddingModel = "test-embed";
    public const int Dimensions = 4;

    public WireMockServer Server { get; } = WireMockServer.Start();

    public string BaseUrl => Server.Url + "/v1";

    public ConcurrentQueue<string> Logs { get; } = new();

    public IHost CreateHost(IDictionary<string, string?>? overrides = null)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Llm:BaseUrl"] = BaseUrl,
            ["Llm:ApiKey"] = ApiKey,
            ["Llm:ChatModel"] = ChatModel,
            ["Llm:EmbeddingModel"] = EmbeddingModel,
            ["Llm:EmbeddingDimensions"] = Dimensions.ToString(),
            ["Llm:TimeoutSeconds"] = "10",
            ["Llm:RetryBaseDelayMilliseconds"] = "10",
            ["Llm:InputPricePerMillionTokens"] = "100",
            ["Llm:OutputPricePerMillionTokens"] = "400",
        };
        foreach (var (key, value) in overrides ?? new Dictionary<string, string?>())
        {
            settings[key] = value;
        }

        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(settings);
        builder.Logging.ClearProviders().AddProvider(new ListLoggerProvider(Logs));
        builder.AddServiceDefaults();
        builder.AddLlm();
        return builder.Build();
    }

    public static string ChatCompletion(string content, int promptTokens, int completionTokens) =>
        Completion(new JsonObject { ["role"] = "assistant", ["content"] = content }, "stop", promptTokens, completionTokens);

    public static string ToolCallCompletion(string callId, string function, object arguments, int promptTokens, int completionTokens) =>
        Completion(
            new JsonObject
            {
                ["role"] = "assistant",
                ["content"] = null,
                ["tool_calls"] = new JsonArray(new JsonObject
                {
                    ["id"] = callId,
                    ["type"] = "function",
                    ["function"] = new JsonObject
                    {
                        ["name"] = function,
                        ["arguments"] = JsonSerializer.Serialize(arguments),
                    },
                }),
            },
            "tool_calls", promptTokens, completionTokens);

    private static string Completion(JsonObject message, string finishReason, int promptTokens, int completionTokens) =>
        new JsonObject
        {
            ["id"] = "chatcmpl-" + Guid.NewGuid().ToString("N"),
            ["object"] = "chat.completion",
            ["created"] = 1_760_000_000,
            ["model"] = ChatModel,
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

    public void Dispose() => Server.Stop();

    private sealed class ListLoggerProvider(ConcurrentQueue<string> logs) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new ListLogger(categoryName, logs);

        public void Dispose()
        {
        }
    }

    private sealed class ListLogger(string category, ConcurrentQueue<string> logs) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            logs.Enqueue($"{category}: {formatter(state, exception)}");
    }
}
