using Microsoft.Extensions.Options;

namespace Knowledge.Learning;

/// <summary>
/// Polls resolved dialogs every <see cref="LearningOptions.PollSeconds"/>. Without a chat model (or with
/// Learning:Enabled = false) the feature is off: one warning at startup, the service works as before.
/// </summary>
public sealed class LearningWorker(KbLearner learner, IOptions<LearningOptions> options, ILogger<LearningWorker> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (learner.DisabledReason is { } reason)
        {
            logger.LogWarning("Knowledge auto-learning from dialogs is off: {Reason}", reason);
            return;
        }

        var poll = options.Value.PollSeconds;
        if (poll <= 0)
        {
            logger.LogInformation("Knowledge auto-learning: background polling is off (Learning:PollSeconds = 0), POST /admin/learn runs it");
            return;
        }

        logger.LogInformation("Knowledge auto-learning is on: polling every {Seconds} s", poll);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(poll));
        do
        {
            try
            {
                await learner.RunOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (LearnInProgressException)
            {
            }
            catch (Exception ex)
            {
                // The schema may still be migrating at startup, the database may blink: the next tick retries.
                logger.LogWarning(ex, "Knowledge auto-learning run failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }
}
