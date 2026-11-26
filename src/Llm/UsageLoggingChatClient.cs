using System.Diagnostics;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace Llm;

/// <summary>Logs usage (tokens, cost, duration) of every request to the model.</summary>
internal sealed class UsageLoggingChatClient(IChatClient inner, LlmUsageCalculator calculator, ILogger logger)
    : DelegatingChatClient(inner)
{
    public override async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var started = Stopwatch.GetTimestamp();
        var response = await base.GetResponseAsync(messages, options, cancellationToken);
        Log(calculator.From(response), Stopwatch.GetElapsedTime(started), response.FinishReason);
        return response;
    }

    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var started = Stopwatch.GetTimestamp();
        UsageDetails? usage = null;
        string? model = null;
        ChatFinishReason? finishReason = null;

        await foreach (var update in base.GetStreamingResponseAsync(messages, options, cancellationToken))
        {
            model ??= update.ModelId;
            finishReason ??= update.FinishReason;
            foreach (var content in update.Contents.OfType<UsageContent>())
            {
                usage ??= new UsageDetails();
                usage.Add(content.Details);
            }

            yield return update;
        }

        Log(calculator.From(usage, model), Stopwatch.GetElapsedTime(started), finishReason);
    }

    private void Log(LlmUsage usage, TimeSpan elapsed, ChatFinishReason? finishReason) =>
        logger.LogInformation(
            "LLM chat {Model}: {InputTokens} in / {OutputTokens} out tokens, cost {Cost}, finish {FinishReason}, {ElapsedMs} ms",
            usage.Model, usage.InputTokens, usage.OutputTokens, usage.Cost, finishReason?.Value, (long)elapsed.TotalMilliseconds);
}
