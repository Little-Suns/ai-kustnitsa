namespace ChatGateway.Conversations;

// Runs turns in the background: strictly one after another within a conversation (FIFO),
// in parallel across conversations. In-process only — a turn queued at the moment of a crash is lost
// (the user message stays in history without an answer); good enough for the stand.
public sealed class TurnDispatcher(IServiceScopeFactory scopes, ILogger<TurnDispatcher> logger) : IHostedService
{
    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, Task> _tails = new();
    private readonly CancellationTokenSource _stopping = new();

    public void Enqueue(Guid conversationId, Guid turnId)
    {
        lock (_gate)
        {
            var previous = _tails.GetValueOrDefault(conversationId) ?? Task.CompletedTask;
            var next = Task.Run(async () =>
            {
                await previous;
                await RunAsync(conversationId, turnId);
            });
            _tails[conversationId] = next;
            _ = next.ContinueWith(_ =>
            {
                lock (_gate)
                {
                    if (_tails.TryGetValue(conversationId, out var tail) && tail == next)
                    {
                        _tails.Remove(conversationId);
                    }
                }
            }, TaskScheduler.Default);
        }
    }

    private async Task RunAsync(Guid conversationId, Guid turnId)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var runner = scope.ServiceProvider.GetRequiredService<TurnRunner>();
            await runner.RunAsync(conversationId, turnId, _stopping.Token);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Turn {TurnId} of conversation {ConversationId} crashed", turnId, conversationId);
        }
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await _stopping.CancelAsync();
        Task[] running;
        lock (_gate)
        {
            running = _tails.Values.ToArray();
        }

        // Interrupted turns write their final "error" event; give them a moment to do so.
        await Task.WhenAll(running).WaitAsync(cancellationToken).ContinueWith(_ => { }, TaskScheduler.Default);
    }
}
