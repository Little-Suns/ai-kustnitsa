using System.ClientModel;
using System.ClientModel.Primitives;
using Llm;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenAI;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using Polly;

namespace Microsoft.Extensions.Hosting;

public static class LlmExtensions
{
    /// <summary>Name of the HttpClient used for all requests to the model provider.</summary>
    public const string HttpClientName = "llm";

    /// <summary>ActivitySource and Meter name of gen_ai telemetry (traces, token usage, durations).</summary>
    public const string TelemetrySourceName = "AiKustnitsa.Llm";

    /// <summary>
    /// Registers <see cref="IChatClient"/> (with function invocation) and
    /// <see cref="IEmbeddingGenerator{String, Embedding}"/> over an OpenAI-compatible API configured in section <c>Llm</c>.
    /// Configuration is validated lazily on first resolve, so services start without a key.
    /// </summary>
    public static TBuilder AddLlm<TBuilder>(this TBuilder builder) where TBuilder : IHostApplicationBuilder
    {
        var services = builder.Services;

        services.AddOptions<LlmOptions>().BindConfiguration(LlmOptions.SectionName);
        services.AddSingleton<LlmUsageCalculator>();

        // RemoveAllResilienceHandlers is experimental, but it is the only way to drop handlers from ConfigureHttpClientDefaults.
#pragma warning disable EXTEXP0001
        services.AddHttpClient(HttpClientName, http => http.Timeout = Timeout.InfiniteTimeSpan)
            // The standard handler from ServiceDefaults has 10s/30s timeouts: too short for LLM calls.
            .RemoveAllResilienceHandlers()
            .AddResilienceHandler(HttpClientName, ConfigureResilience);
#pragma warning restore EXTEXP0001

        services.AddKeyedSingleton(HttpClientName, (sp, _) => CreateOpenAIClient(sp));

        services.AddChatClient(sp => sp.GetRequiredKeyedService<OpenAIClient>(HttpClientName)
                .GetChatClient(Options(sp).GetChatModel())
                .AsIChatClient())
            .UseFunctionInvocation()
            .UseOpenTelemetry(sourceName: TelemetrySourceName)
            .Use((inner, sp) => new UsageLoggingChatClient(
                inner, sp.GetRequiredService<LlmUsageCalculator>(), Logger(sp, "Llm.Chat")));

        services.AddEmbeddingGenerator(sp =>
            {
                var options = Options(sp);
                return sp.GetRequiredKeyedService<OpenAIClient>(HttpClientName)
                    .GetEmbeddingClient(options.GetEmbeddingModel())
                    .AsIEmbeddingGenerator(options.EmbeddingDimensions);
            })
            .Use((inner, sp) => new BatchingEmbeddingGenerator(
                inner, Options(sp), sp.GetRequiredService<LlmUsageCalculator>(), Logger(sp, "Llm.Embeddings")))
            .UseOpenTelemetry(sourceName: TelemetrySourceName);

        services.ConfigureOpenTelemetryMeterProvider(metrics => metrics.AddMeter(TelemetrySourceName));
        services.ConfigureOpenTelemetryTracerProvider(tracing => tracing.AddSource(TelemetrySourceName));

        return builder;
    }

    private static void ConfigureResilience(ResiliencePipelineBuilder<HttpResponseMessage> pipeline, ResilienceHandlerContext context)
    {
        var options = context.ServiceProvider.GetRequiredService<IOptions<LlmOptions>>().Value;
        var attemptTimeout = TimeSpan.FromSeconds(Math.Max(1, options.TimeoutSeconds));
        var retries = Math.Max(0, options.MaxRetries);

        // Total budget: every attempt may time out, plus room for backoff delays.
        pipeline.AddTimeout(attemptTimeout * (retries + 1) + TimeSpan.FromSeconds(30 * retries));

        if (retries > 0)
        {
            // Default ShouldHandle: 408, 429, 5xx, HttpRequestException and attempt timeouts.
            pipeline.AddRetry(new HttpRetryStrategyOptions
            {
                MaxRetryAttempts = retries,
                BackoffType = DelayBackoffType.Exponential,
                UseJitter = true,
                Delay = TimeSpan.FromMilliseconds(Math.Max(0, options.RetryBaseDelayMilliseconds)),
                ShouldRetryAfterHeader = true,
            });
        }

        pipeline.AddTimeout(attemptTimeout);
    }

    private static OpenAIClient CreateOpenAIClient(IServiceProvider sp)
    {
        var options = Options(sp);
        var httpClient = sp.GetRequiredService<IHttpClientFactory>().CreateClient(HttpClientName);

        // Local OpenAI-compatible servers may not need a key, but the SDK requires a non-empty one.
        var key = string.IsNullOrWhiteSpace(options.ApiKey) ? "unused" : options.ApiKey;

        return new OpenAIClient(new ApiKeyCredential(key), new OpenAIClientOptions
        {
            Endpoint = options.GetEndpoint(),
            Transport = new HttpClientPipelineTransport(httpClient),
            // Retries and timeouts are handled by the HttpClient resilience pipeline.
            RetryPolicy = new ClientRetryPolicy(maxRetries: 0),
            NetworkTimeout = Timeout.InfiniteTimeSpan,
        });
    }

    private static LlmOptions Options(IServiceProvider sp) => sp.GetRequiredService<IOptions<LlmOptions>>().Value;

    private static ILogger Logger(IServiceProvider sp, string category) =>
        sp.GetRequiredService<ILoggerFactory>().CreateLogger(category);
}
