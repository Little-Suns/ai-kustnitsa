using System.Diagnostics;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace Llm;

/// <summary>
/// Splits inputs into batches of <see cref="LlmOptions.EmbeddingBatchSize"/>, sends them with at most
/// <see cref="LlmOptions.MaxParallelEmbeddings"/> requests in flight per process, keeps input order,
/// checks vector size and logs usage of every batch.
/// </summary>
internal sealed class BatchingEmbeddingGenerator : DelegatingEmbeddingGenerator<string, Embedding<float>>
{
    private readonly int _batchSize;
    private readonly int _dimensions;
    private readonly SemaphoreSlim _throttle;
    private readonly LlmUsageCalculator _calculator;
    private readonly ILogger _logger;

    public BatchingEmbeddingGenerator(
        IEmbeddingGenerator<string, Embedding<float>> inner, LlmOptions options, LlmUsageCalculator calculator, ILogger logger)
        : base(inner)
    {
        _batchSize = Math.Max(1, options.EmbeddingBatchSize);
        _dimensions = options.EmbeddingDimensions;
        _throttle = new SemaphoreSlim(Math.Max(1, options.MaxParallelEmbeddings));
        _calculator = calculator;
        _logger = logger;
    }

    public override async Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(
        IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default)
    {
        var batches = values.Chunk(_batchSize).ToArray();
        var results = await Task.WhenAll(batches.Select(batch => GenerateBatchAsync(batch, options, cancellationToken)));

        var merged = new GeneratedEmbeddings<Embedding<float>>(results.SelectMany(r => r));
        foreach (var result in results.Where(r => r.Usage is not null))
        {
            merged.Usage ??= new UsageDetails();
            merged.Usage.Add(result.Usage!);
        }

        return merged;
    }

    private async Task<GeneratedEmbeddings<Embedding<float>>> GenerateBatchAsync(
        string[] batch, EmbeddingGenerationOptions? options, CancellationToken cancellationToken)
    {
        await _throttle.WaitAsync(cancellationToken);
        try
        {
            var started = Stopwatch.GetTimestamp();
            var result = await base.GenerateAsync(batch, options, cancellationToken);

            if (result.Count != batch.Length)
            {
                throw new InvalidOperationException(
                    $"Embedding provider returned {result.Count} vectors for {batch.Length} inputs.");
            }

            var expected = options?.Dimensions ?? _dimensions;
            var wrong = result.FirstOrDefault(e => e.Vector.Length != expected);
            if (wrong is not null)
            {
                throw new InvalidOperationException(
                    $"Embedding provider returned a vector of size {wrong.Vector.Length}, expected {expected} ({LlmOptions.SectionName}:EmbeddingDimensions).");
            }

            var usage = _calculator.From(result);
            _logger.LogInformation(
                "LLM embeddings {Model}: {Count} inputs, {InputTokens} tokens, cost {Cost}, {ElapsedMs} ms",
                usage.Model, batch.Length, usage.InputTokens, usage.Cost, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);

            return result;
        }
        finally
        {
            _throttle.Release();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _throttle.Dispose();
        }

        base.Dispose(disposing);
    }
}
