using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Eval;

/// <summary>
/// Stand-in for chat-gateway with rules instead of a model (docs/chat-api.md: conversations, messages, SSE events).
/// Only to check the runner end to end without a model key: its «quality» says nothing about the agent.
/// </summary>
public static partial class FakeApi
{
    public static async Task RunAsync(string url, CancellationToken ct)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        var app = builder.Build();
        app.Urls.Add(url);
        var conversations = new ConcurrentDictionary<string, Conversation>();

        app.MapPost("/api/conversations", () =>
        {
            var c = new Conversation(Guid.NewGuid().ToString(), Guid.NewGuid().ToString("N"));
            conversations[c.Id] = c;
            return Results.Json(new { id = c.Id, token = c.Token, createdAt = DateTimeOffset.UtcNow }, statusCode: 201);
        });

        app.MapPost("/api/conversations/{id}/messages", async (string id, HttpRequest request) =>
        {
            if (!conversations.TryGetValue(id, out var c))
            {
                return Results.NotFound();
            }

            var body = await JsonSerializer.DeserializeAsync<JsonObject>(request.Body);
            var text = body?["text"]?.GetValue<string>() ?? "";
            var turnId = Guid.NewGuid().ToString();
            var eventId = c.Add("message", new JsonObject { ["id"] = turnId, ["turnId"] = turnId, ["role"] = "user", ["text"] = text });
            _ = Task.Run(async () =>
            {
                c.Add("status", new JsonObject { ["turnId"] = turnId, ["code"] = "thinking", ["text"] = "Думаю…" });
                await Task.Delay(Random.Shared.Next(20, 120));
                var (reply, handoff) = Reply(text);
                if (handoff)
                {
                    c.Add("handoff", new JsonObject { ["turnId"] = turnId, ["ticketId"] = "FAKE-" + eventId, ["reason"] = "user_request" });
                }

                c.Add("message", new JsonObject
                {
                    ["id"] = Guid.NewGuid().ToString(), ["turnId"] = turnId, ["role"] = "assistant", ["text"] = reply,
                    ["buttons"] = new JsonArray(), ["attachments"] = new JsonArray(), ["createdAt"] = DateTimeOffset.UtcNow,
                });
            });
            return Results.Json(new { messageId = turnId, eventId }, statusCode: 202);
        });

        app.MapGet("/api/conversations/{id}/events", async (string id, long? lastEventId, HttpContext http) =>
        {
            if (!conversations.TryGetValue(id, out var c))
            {
                http.Response.StatusCode = 404;
                return;
            }

            http.Response.ContentType = "text/event-stream";
            await http.Response.WriteAsync("retry: 2000\n\n", http.RequestAborted);
            var sent = lastEventId ?? 0;
            while (!http.RequestAborted.IsCancellationRequested)
            {
                foreach (var (eid, type, data) in c.Since(sent))
                {
                    await http.Response.WriteAsync($"id: {eid}\nevent: {type}\ndata: {data.ToJsonString()}\n\n", http.RequestAborted);
                    sent = eid;
                }

                await http.Response.Body.FlushAsync(http.RequestAborted);
                try
                {
                    await c.WaitAsync(TimeSpan.FromSeconds(15), http.RequestAborted);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        });

        await app.StartAsync(ct);
        try
        {
            await Task.Delay(Timeout.Infinite, ct);
        }
        catch (OperationCanceledException)
        {
        }

        await app.StopAsync(CancellationToken.None);
    }

    // Rules: documents/payments/procurement -> handoff; terms questions -> answer; quantity named -> offer with a price;
    // anything else -> a clarifying question.
    public static (string Text, bool Handoff) Reply(string text)
    {
        var t = text.ToLowerInvariant();
        if (HandoffRegex().IsMatch(t))
        {
            return ("Передал вопрос менеджеру, он свяжется с вами.", true);
        }

        if (QuantityRegex().IsMatch(t))
        {
            return ("Подходит вариант на нужное количество: 12 990 ₽ за лицензию. Сделать КП?", false);
        }

        if (QuestionRegex().IsMatch(t))
        {
            return ("Да, цены на сайте указаны с НДС, документы приходят по ЭДО.", false);
        }

        return ("Подскажите, пожалуйста, на сколько пользователей и на какой срок нужна лицензия?", false);
    }

    [GeneratedRegex("оплатил|ждем|ждём|госзакуп|44-фз|тендер|еис|дозвон|связаться|ответа нет|нет ответа|когда будет|счет на оплату|перевыстав")]
    private static partial Regex HandoffRegex();

    [GeneratedRegex(@"\d+\s*(шт|лиценз|пк|компьют|пользоват|устройств|раб|мест|арм|ноутбук)")]
    private static partial Regex QuantityRegex();

    [GeneratedRegex("ндс|доставк|физ|можно ли|входит ли|как купить|как получить")]
    private static partial Regex QuestionRegex();

    private sealed class Conversation(string id, string token)
    {
        private readonly List<(long Id, string Type, JsonObject Data)> _events = [];
        private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string Id { get; } = id;

        public string Token { get; } = token;

        public long Add(string type, JsonObject data)
        {
            TaskCompletionSource changed;
            long eventId;
            lock (_events)
            {
                eventId = _events.Count + 1;
                _events.Add((eventId, type, data));
                changed = _changed;
                _changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }

            changed.TrySetResult();
            return eventId;
        }

        public List<(long Id, string Type, JsonObject Data)> Since(long id)
        {
            lock (_events)
            {
                return _events.Where(e => e.Id > id).ToList();
            }
        }

        public Task WaitAsync(TimeSpan timeout, CancellationToken ct)
        {
            Task changed;
            lock (_events)
            {
                changed = _changed.Task;
            }

            return changed.WaitAsync(timeout, ct).ContinueWith(t =>
            {
                if (ct.IsCancellationRequested)
                {
                    throw new OperationCanceledException(ct);
                }
            }, CancellationToken.None);
        }
    }
}
