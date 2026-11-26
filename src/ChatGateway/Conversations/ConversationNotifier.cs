namespace ChatGateway.Conversations;

// In-process "new events in conversation X" signal for SSE subscribers and the Webim relay.
// Subscribers take the signal BEFORE reading the log, so an event committed in between is never missed.
// The SSE loop also re-reads the log on every heartbeat, so a missed signal (e.g. several gateway
// instances) only delays delivery, never loses events. Postgres LISTEN/NOTIFY is the upgrade path.
// A conversation is tracked only while it has subscribers: the last one leaving removes it.
public sealed class ConversationNotifier
{
    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, Entry> _entries = new();

    public int ConversationCount
    {
        get
        {
            lock (_gate)
            {
                return _entries.Count;
            }
        }
    }

    public Subscription Subscribe(Guid conversationId)
    {
        lock (_gate)
        {
            if (!_entries.TryGetValue(conversationId, out var entry))
            {
                _entries[conversationId] = entry = new Entry();
            }

            entry.Subscribers++;
        }

        return new Subscription(this, conversationId);
    }

    public void Publish(Guid conversationId)
    {
        TaskCompletionSource signal;
        lock (_gate)
        {
            if (!_entries.TryGetValue(conversationId, out var entry))
            {
                return;
            }

            signal = entry.Signal;
            entry.Signal = Entry.NewSignal();
        }

        signal.TrySetResult();
    }

    private Task Next(Guid conversationId)
    {
        lock (_gate)
        {
            return _entries.TryGetValue(conversationId, out var entry) ? entry.Signal.Task : Task.CompletedTask;
        }
    }

    private void Unsubscribe(Guid conversationId)
    {
        lock (_gate)
        {
            if (_entries.TryGetValue(conversationId, out var entry) && --entry.Subscribers == 0)
            {
                _entries.Remove(conversationId);
            }
        }
    }

    private sealed class Entry
    {
        public int Subscribers;

        public TaskCompletionSource Signal = NewSignal();

        public static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public sealed class Subscription : IDisposable
    {
        private readonly ConversationNotifier _owner;
        private readonly Guid _conversationId;
        private int _disposed;

        internal Subscription(ConversationNotifier owner, Guid conversationId)
        {
            _owner = owner;
            _conversationId = conversationId;
        }

        // Completes on the first Publish after this call: take it before reading the log.
        public Task NextAsync() => _owner.Next(_conversationId);

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                _owner.Unsubscribe(_conversationId);
            }
        }
    }
}
