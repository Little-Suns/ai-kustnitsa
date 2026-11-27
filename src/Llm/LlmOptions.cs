namespace Llm;

/// <summary>
/// Settings of the OpenAI-compatible model provider, configuration section <c>Llm</c>.
/// Switching the provider is a configuration change only. The API key comes from env or user-secrets.
/// </summary>
public sealed class LlmOptions
{
    public const string SectionName = "Llm";

    /// <summary>Base URL of the OpenAI-compatible API, e.g. <c>https://api.openai.com/v1</c>.</summary>
    public string? BaseUrl { get; set; }

    /// <summary>API key. May be empty for local servers that do not check it.</summary>
    public string? ApiKey { get; set; }

    public string? ChatModel { get; set; }

    public string? EmbeddingModel { get; set; }

    /// <summary>Embedding vector size. Sent to the provider and checked on every response; must match pgvector columns.</summary>
    public int EmbeddingDimensions { get; set; } = 1536;

    /// <summary>Timeout of one HTTP attempt to the provider.</summary>
    public int TimeoutSeconds { get; set; } = 60;

    /// <summary>Retries on 408/429/5xx and network errors (exponential backoff with jitter, honours Retry-After).</summary>
    public int MaxRetries { get; set; } = 3;

    /// <summary>Base delay of the exponential backoff.</summary>
    public int RetryBaseDelayMilliseconds { get; set; } = 1000;

    /// <summary>Max number of embedding requests in flight per process.</summary>
    public int MaxParallelEmbeddings { get; set; } = 4;

    /// <summary>Max number of inputs in one embedding request.</summary>
    public int EmbeddingBatchSize { get; set; } = 64;

    /// <summary>Optional price of 1M input tokens, used to compute the cost in <see cref="LlmUsage"/>.</summary>
    public decimal? InputPricePerMillionTokens { get; set; }

    /// <summary>Optional price of 1M output tokens, used to compute the cost in <see cref="LlmUsage"/>.</summary>
    public decimal? OutputPricePerMillionTokens { get; set; }

    internal Uri GetEndpoint() =>
        Uri.TryCreate(BaseUrl, UriKind.Absolute, out var uri)
            ? uri
            : throw Missing(nameof(BaseUrl), "an absolute URL of an OpenAI-compatible API");

    internal string GetChatModel() =>
        string.IsNullOrWhiteSpace(ChatModel) ? throw Missing(nameof(ChatModel), "a chat model name") : ChatModel;

    internal string GetEmbeddingModel() =>
        string.IsNullOrWhiteSpace(EmbeddingModel)
            ? throw Missing(nameof(EmbeddingModel), "an embedding model name")
            : EmbeddingModel;

    private static InvalidOperationException Missing(string key, string what) =>
        new($"{SectionName}:{key} is not configured: set {what} (env {SectionName}__{key}). See docs/internals.md, «Настройка модели».");
}
