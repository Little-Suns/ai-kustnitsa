using System.Text.Json;

namespace ChatGateway.Tests.Infrastructure;

public sealed record SseEvent(long Id, string Type, JsonElement Data)
{
    public string? Role => Data.TryGetProperty("role", out var role) ? role.GetString() : null;

    public bool IsTurnEnd => Type == "error" || (Type == "message" && Role == "assistant");
}

// Minimal text/event-stream reader for tests (id/event/data fields, comments skipped).
public sealed class SseStream : IAsyncDisposable
{
    private readonly HttpResponseMessage _response;
    private readonly StreamReader _reader;

    private SseStream(HttpResponseMessage response, StreamReader reader)
    {
        _response = response;
        _reader = reader;
    }

    public static async Task<SseStream> OpenAsync(HttpClient client, string url, long? lastEventId = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (lastEventId is not null)
        {
            request.Headers.Add("Last-Event-ID", lastEventId.Value.ToString());
        }

        var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();
        var stream = await response.Content.ReadAsStreamAsync();
        return new SseStream(response, new StreamReader(stream));
    }

    public string? ContentType => _response.Content.Headers.ContentType?.MediaType;

    public async Task<SseEvent> NextAsync(CancellationToken ct)
    {
        long id = 0;
        string? type = null;
        string? data = null;
        while (true)
        {
            var line = await _reader.ReadLineAsync(ct) ?? throw new EndOfStreamException("SSE stream closed");
            if (line.Length == 0)
            {
                if (data is not null)
                {
                    return new SseEvent(id, type ?? "message", JsonDocument.Parse(data).RootElement.Clone());
                }

                continue;
            }

            if (line.StartsWith(':'))
            {
                continue;
            }

            var colon = line.IndexOf(':');
            var field = colon < 0 ? line : line[..colon];
            var value = colon < 0 ? "" : line[(colon + 1)..].TrimStart(' ');
            switch (field)
            {
                case "id": id = long.Parse(value); break;
                case "event": type = value; break;
                case "data": data = data is null ? value : data + "\n" + value; break;
            }
        }
    }

    // Reads until `stop` matches (inclusive) or the timeout expires.
    public async Task<List<SseEvent>> ReadUntilAsync(Func<SseEvent, bool> stop, int timeoutSeconds = 15)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
        var events = new List<SseEvent>();
        while (true)
        {
            var ev = await NextAsync(cts.Token);
            events.Add(ev);
            if (stop(ev))
            {
                return events;
            }
        }
    }

    public Task<List<SseEvent>> ReadTurnsAsync(int turns, int timeoutSeconds = 15)
    {
        var seen = 0;
        return ReadUntilAsync(ev => ev.IsTurnEnd && ++seen == turns, timeoutSeconds);
    }

    public ValueTask DisposeAsync()
    {
        _reader.Dispose();
        _response.Dispose();
        return ValueTask.CompletedTask;
    }
}
