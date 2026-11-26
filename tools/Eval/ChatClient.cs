using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Eval;

/// <summary>One SSE event of the chat API (docs/chat-api.md).</summary>
public sealed record ChatEvent(long Id, string Type, JsonObject Data)
{
    public string? TurnId => Data["turnId"]?.GetValue<string>();

    public string? Text => Data["text"]?.GetValue<string>();
}

/// <summary>Everything one user message produced: the final event (message or error), handoff and status events.</summary>
public sealed record TurnTrace(string UserText, string TurnId, IReadOnlyList<ChatEvent> Events, TimeSpan Elapsed)
{
    public ChatEvent? Final => Events.LastOrDefault(e => e.Type == "error" ||
                                                        (e.Type == "message" && e.Data["role"]?.GetValue<string>() == "assistant"));

    public bool HandedOff => Events.Any(e => e.Type == "handoff");

    public string? ErrorCode => Final?.Type == "error" ? Final.Data["code"]?.GetValue<string>() : null;

    public string AssistantText => Final?.Type == "message" ? Final.Text ?? "" : "";
}

/// <summary>
/// A client of the public chat API: creates a conversation, keeps its SSE stream open and sends messages one by one,
/// waiting for the final event of each turn. 429 is retried after Retry-After.
/// </summary>
public sealed class ChatConversation : IAsyncDisposable
{
    private readonly HttpClient _http;
    private readonly string _token;
    private readonly List<ChatEvent> _events = [];
    private readonly SemaphoreSlim _signal = new(0);
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _reader;

    public string Id { get; }

    private ChatConversation(HttpClient http, string id, string token)
    {
        _http = http;
        Id = id;
        _token = token;
        _reader = Task.Run(() => ReadEventsAsync(_cts.Token));
    }

    public static async Task<ChatConversation> StartAsync(HttpClient http, CancellationToken ct)
    {
        using var response = await SendWithRetryAsync(http, () => new HttpRequestMessage(HttpMethod.Post, "/api/conversations"), ct);
        var body = await response.Content.ReadFromJsonAsync<JsonObject>(ct) ?? throw new InvalidDataException("empty conversation");
        return new ChatConversation(http, body["id"]!.GetValue<string>(), body["token"]!.GetValue<string>());
    }

    public async Task<TurnTrace> SendAsync(string text, TimeSpan timeout, CancellationToken ct)
    {
        var started = DateTimeOffset.UtcNow;
        using var response = await SendWithRetryAsync(_http, () =>
        {
            var request = new HttpRequestMessage(HttpMethod.Post, $"/api/conversations/{Id}/messages")
            {
                Content = JsonContent.Create(new { text = text.Length > 4000 ? text[..4000] : text }),
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
            return request;
        }, ct);
        var accepted = await response.Content.ReadFromJsonAsync<JsonObject>(ct) ?? throw new InvalidDataException("empty 202");
        var turnId = accepted["messageId"]!.GetValue<string>();

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(timeout);
        while (true)
        {
            List<ChatEvent> turn;
            lock (_events)
            {
                turn = _events.Where(e => e.TurnId == turnId).ToList();
            }

            var trace = new TurnTrace(text, turnId, turn, DateTimeOffset.UtcNow - started);
            if (trace.Final is not null)
            {
                return trace;
            }

            try
            {
                await _signal.WaitAsync(deadline.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                var timedOut = new JsonObject { ["turnId"] = turnId, ["code"] = "eval_timeout", ["message"] = "no final event" };
                return trace with { Events = [.. turn, new ChatEvent(-1, "error", timedOut)] };
            }
        }
    }

    private async Task ReadEventsAsync(CancellationToken ct)
    {
        long lastId = 0;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/conversations/{Id}/events?lastEventId={lastId}");
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
                using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
                response.EnsureSuccessStatusCode();
                await using var stream = await response.Content.ReadAsStreamAsync(ct);
                using var reader = new StreamReader(stream);
                long id = 0;
                string? type = null;
                var data = new List<string>();
                while (await reader.ReadLineAsync(ct) is { } line)
                {
                    if (line.Length == 0)
                    {
                        if (type is not null && data.Count > 0 && JsonNode.Parse(string.Join('\n', data)) is JsonObject obj)
                        {
                            lock (_events)
                            {
                                _events.Add(new ChatEvent(id, type, obj));
                            }

                            lastId = Math.Max(lastId, id);
                            _signal.Release();
                        }

                        type = null;
                        data.Clear();
                    }
                    else if (line.StartsWith("id:", StringComparison.Ordinal))
                    {
                        _ = long.TryParse(line[3..].Trim(), out id);
                    }
                    else if (line.StartsWith("event:", StringComparison.Ordinal))
                    {
                        type = line[6..].Trim();
                    }
                    else if (line.StartsWith("data:", StringComparison.Ordinal))
                    {
                        data.Add(line[5..].TrimStart());
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                // Reconnect from the last seen event, as EventSource does.
                await Task.Delay(1000, ct).ContinueWith(_ => { }, CancellationToken.None);
            }
        }
    }

    private static async Task<HttpResponseMessage> SendWithRetryAsync(HttpClient http, Func<HttpRequestMessage> build, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            using var request = build();
            var response = await http.SendAsync(request, ct);
            if (response.StatusCode == HttpStatusCode.TooManyRequests && attempt < 60)
            {
                var wait = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(5);
                response.Dispose();
                await Task.Delay(wait + TimeSpan.FromMilliseconds(Random.Shared.Next(200, 1500)), ct);
                continue;
            }

            response.EnsureSuccessStatusCode();
            return response;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync();
        try
        {
            await _reader;
        }
        catch (OperationCanceledException)
        {
        }

        _cts.Dispose();
        _signal.Dispose();
    }
}
