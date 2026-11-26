using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;

namespace Llm;

/// <summary>Token usage and cost of one model call, ready to be written to the dialog journal.</summary>
public sealed record LlmUsage(string? Model, long InputTokens, long OutputTokens, long TotalTokens, decimal? Cost);

/// <summary>
/// Turns <see cref="UsageDetails"/> of a response into <see cref="LlmUsage"/> with cost from configured prices.
/// For a chat call with tools, <see cref="ChatResponse.Usage"/> already sums all model round-trips.
/// </summary>
public sealed class LlmUsageCalculator(IOptions<LlmOptions> options)
{
    public LlmUsage From(ChatResponse response) => From(response.Usage, response.ModelId);

    public LlmUsage From<TEmbedding>(GeneratedEmbeddings<TEmbedding> embeddings, string? model = null)
        where TEmbedding : Embedding =>
        From(embeddings.Usage, model ?? embeddings.FirstOrDefault()?.ModelId);

    public LlmUsage From(UsageDetails? usage, string? model)
    {
        var input = usage?.InputTokenCount ?? 0;
        var output = usage?.OutputTokenCount ?? 0;
        var total = usage?.TotalTokenCount ?? input + output;
        return new LlmUsage(model, input, output, total, Cost(input, output));
    }

    private decimal? Cost(long input, long output)
    {
        var o = options.Value;
        if (o.InputPricePerMillionTokens is null && o.OutputPricePerMillionTokens is null)
        {
            return null;
        }

        return (input * (o.InputPricePerMillionTokens ?? 0) + output * (o.OutputPricePerMillionTokens ?? 0)) / 1_000_000m;
    }
}
