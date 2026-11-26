using Microsoft.Extensions.Options;

namespace ChatGateway.Conversations;

// Runs turns in the background: strictly one after another within a conversation (FIFO),
// in parallel across conversations (bounded by AgentTurnSlots). In-process only — a turn queued at the moment of a crash
// is lost (the user message stays in history without an answer); good enough for the stand.
// A turn is admitted before its message is saved (TryAdmit), so a refused message leaves no trace.
public sealed class TurnDispatcher(IServiceScopeFactory scopes, IOptions<TurnLimitOptions> options, ILogger<TurnDispatcher> logger)
    : IHostedService
{
    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, Task> _tails = new();
    private readonly Dictionary<Guid, int> _pending = new();
    private readonly CancellationTokenSource _stopping = new();
    private int _pendingTotal;

    // A place for one turn of the conversation, or null with the reason. Start(turnId) runs the turn;
    // disposing a place that was not started gives it back (the message could not be saved).
    public TurnAdmission? TryAdmit(Guid conversationId, out TurnRefusal refusal)
    {
        var o = options.Value;
        lock (_gate)
        {
            var pending = _pending.GetValueOrDefault(conversationId);
            if (pending >= 1 + Math.Max(0, o.MaxQueuedPerConversation))
            {
                refusal = TurnRefusal.ConversationBusy;
                return null;
            }

            if (_pendingTotal >= Math.Max(1, o.MaxPendingTotal))
            {
                refusal = TurnRefusal.Overloaded;
                return null;
            }

            _pending[conversationId] = pending + 1;
            _pendingTotal++;
        }

        refusal = TurnRefusal.None;
        return new TurnAdmission(this, conversationId);
    }

    internal void Enqueue(Guid conversationId, Guid turnId)
    {
        lock (_gate)
        {
            var previous = _tails.GetValueOrDefault(conversationId) ?? Task.CompletedTask;
            var next = Task.Run(async () =>
            {
                try
                {
                    await previous;
                    await RunAsync(conversationId, turnId);
                }
                finally
                {
                    Release(conversationId);
                }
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

    internal void Release(Guid conversationId)
    {
        lock (_gate)
        {
            _pendingTotal--;
            if (_pending.TryGetValue(conversationId, out var pending) && pending > 1)
            {
                _pending[conversationId] = pending - 1;
            }
            else
            {
                _pending.Remove(conversationId);
            }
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

// A reserved place in the turn queue (TurnDispatcher.TryAdmit).
public sealed class TurnAdmission : IDisposable
{
    private readonly TurnDispatcher _dispatcher;
    private readonly Guid _conversationId;
    private int _used;

    internal TurnAdmission(TurnDispatcher dispatcher, Guid conversationId)
    {
        _dispatcher = dispatcher;
        _conversationId = conversationId;
    }

    // Runs the turn; the place is given back when it finishes.
    public void Start(Guid turnId)
    {
        if (Interlocked.Exchange(ref _used, 1) == 0)
        {
            _dispatcher.Enqueue(_conversationId, turnId);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _used, 1) == 0)
        {
            _dispatcher.Release(_conversationId);
        }
    }
}
