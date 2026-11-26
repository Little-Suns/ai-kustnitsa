using Microsoft.Extensions.Options;

namespace ChatGateway.Api;

public sealed class SseOptions
{
    public const string Section = "Sse";

    public int HeartbeatSeconds { get; set; } = 15;

    // Open /events streams of one conversation (a few tabs of the same site).
    public int MaxConnectionsPerConversation { get; set; } = 3;

    // Open /events streams from one IP across conversations (an office behind one NAT).
    public int MaxConnectionsPerIp { get; set; } = 30;
}

// Counts open SSE streams: each one holds a connection and a DB poll every heartbeat for as long as the client wants.
public sealed class SseConnectionLimiter(IOptions<SseOptions> options)
{
    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, int> _byConversation = new();
    private readonly Dictionary<string, int> _byIp = new();

    // A lease to dispose when the stream ends, or null when a limit is reached.
    public IDisposable? TryAcquire(Guid conversationId, string ip)
    {
        var o = options.Value;
        lock (_gate)
        {
            if (_byConversation.GetValueOrDefault(conversationId) >= Math.Max(1, o.MaxConnectionsPerConversation)
                || _byIp.GetValueOrDefault(ip) >= Math.Max(1, o.MaxConnectionsPerIp))
            {
                return null;
            }

            _byConversation[conversationId] = _byConversation.GetValueOrDefault(conversationId) + 1;
            _byIp[ip] = _byIp.GetValueOrDefault(ip) + 1;
        }

        return new Lease(this, conversationId, ip);
    }

    private void Release(Guid conversationId, string ip)
    {
        lock (_gate)
        {
            Decrement(_byConversation, conversationId);
            Decrement(_byIp, ip);
        }
    }

    private static void Decrement<TKey>(Dictionary<TKey, int> counts, TKey key) where TKey : notnull
    {
        if (counts.TryGetValue(key, out var count) && count > 1)
        {
            counts[key] = count - 1;
        }
        else
        {
            counts.Remove(key);
        }
    }

    private sealed class Lease(SseConnectionLimiter owner, Guid conversationId, string ip) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                owner.Release(conversationId, ip);
            }
        }
    }
}
