using Llm;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;

namespace Knowledge.Indexing;

/// <summary>
/// Gives the embedding generator only when the model provider is configured (<c>Llm:BaseUrl</c> and
/// <c>Llm:EmbeddingModel</c>). Without it Knowledge works on full-text search alone.
/// </summary>
public sealed class EmbeddingSource(IServiceProvider services, IOptions<LlmOptions> options)
{
    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(options.Value.BaseUrl) && !string.IsNullOrWhiteSpace(options.Value.EmbeddingModel);

    public int Dimensions => options.Value.EmbeddingDimensions;

    public IEmbeddingGenerator<string, Embedding<float>>? Generator =>
        IsConfigured ? services.GetRequiredService<IEmbeddingGenerator<string, Embedding<float>>>() : null;

    /// <summary>Text that is embedded for a chunk (and hashed to detect changes).</summary>
    public static string EmbeddingInput(string title, string headingPath, string text) =>
        headingPath.Length == 0 || headingPath == title
            ? $"{title}\n\n{text}"
            : $"{title}\n{headingPath}\n\n{text}";
}
