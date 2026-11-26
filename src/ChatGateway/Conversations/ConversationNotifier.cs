using System.Collections.Concurrent;

namespace ChatGateway.Conversations;

// In-process "new events in conversation X" signal for SSE subscribers.
// Subscribers take the signal BEFORE reading the log, so an event committed in between is never missed.
// The SSE loop also re-reads the log on every heartbeat, so a missed signal (e.g. several gateway
// instances) only delays delivery, never loses events. Postgres LISTEN/NOTIFY is the upgrade path.
public sealed class ConversationNotifier
{
    private readonly ConcurrentDictionary<Guid, TaskCompletionSource> _signals = new();

    public Task WaitAsync(Guid conversationId) =>
        _signals.GetOrAdd(conversationId, _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).Task;

    public void Publish(Guid conversationId)
    {
        if (_signals.TryRemove(conversationId, out var signal))
        {
            signal.TrySetResult();
        }
    }
}
