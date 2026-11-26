using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using WebimMock;

// Webim stand-in for the demo (docs/webim.md): the Smart bot 2.0 API (/api/bot/v2/send_message|redirect_chat|close_chat)
// with chats in memory, and a visitor page (/) that sends new_chat / new_message to the bot like Webim does.
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton<MockState>();
builder.Services.AddHttpClient("bot", c => c.Timeout = TimeSpan.FromSeconds(10));
var app = builder.Build();

var config = app.Configuration;
var token = config["WebimMock:Token"] ?? "demo-token";
var botUrl = config["WebimMock:BotUrl"] ?? "http://localhost:5100/webim/bot/demo-secret";
var departments = (config["WebimMock:Departments"] ?? "sales").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
var buttonId = new Regex("^[A-Za-z0-9_-]{1,24}$");

app.UseDefaultFiles();
app.UseStaticFiles();

// ---- Bot → Webim: the Smart bot 2.0 API ----

app.MapPost("/api/bot/v2/{method}", async (string method, HttpRequest request, MockState state) =>
{
    var body = await new StreamReader(request.Body, Encoding.UTF8).ReadToEndAsync();
    var (status, answer) = Handle(method, request.Headers.Authorization.ToString(), body, state);
    state.Log("bot → webim", method, body, status, answer.ToJsonString(MockState.Json), (long?)Parse(body)?["chat_id"]);
    return Results.Content(answer.ToJsonString(MockState.Json), "application/json", Encoding.UTF8, status);
});

(int Status, JsonObject Answer) Handle(string method, string authorization, string body, MockState state)
{
    if (string.IsNullOrEmpty(authorization))
    {
        return (403, Error("unauthorized"));
    }

    if (authorization != $"Token {token}")
    {
        return (403, Error("access-denied"));
    }

    if (method is not ("send_message" or "redirect_chat" or "close_chat"))
    {
        return (400, Error("method-not-found"));
    }

    var json = Parse(body);
    if (json?["chat_id"] is not JsonValue chatIdValue || !chatIdValue.TryGetValue<long>(out var chatId))
    {
        return (200, Error("incorrect-request", "chat_id is required"));
    }

    lock (state)
    {
        var chat = state.Chats.GetValueOrDefault(chatId);
        if (chat is null || chat.Status != ChatStatus.Bot)
        {
            return (200, Error("chat-not-found", "Chat is not found, not assigned to the robot or inactive"));
        }

        switch (method)
        {
            case "send_message":
                var message = json["message"] as JsonObject;
                var kind = (string?)message?["kind"];
                if (kind == "operator" && !string.IsNullOrEmpty((string?)message!["text"]))
                {
                    chat.Add(kind, text: (string?)message["text"]);
                }
                else if (kind == "file_operator" && message!["data"] is JsonObject file
                    && file["url"] is not null && file["name"] is not null && file["media_type"] is not null)
                {
                    chat.Add(kind, data: file.DeepClone());
                }
                else if (kind == "keyboard" && message!["buttons"] is JsonArray rows)
                {
                    var valid = rows.Count > 0 && rows.All(r => r is JsonArray row && row.Count > 0 && row.All(b =>
                        b is JsonObject o && !string.IsNullOrEmpty((string?)o["text"])
                        && (o["id"] is null || buttonId.IsMatch((string?)o["id"] ?? ""))));
                    if (!valid)
                    {
                        return (200, Error("incorrect-buttons"));
                    }

                    chat.Add(kind, buttons: rows.DeepClone());
                }
                else
                {
                    return (200, Error("message-not-created", "Unsupported or incomplete message"));
                }

                break;

            case "redirect_chat":
                var depKey = (string?)json["dep_key"];
                var operatorId = json["operator_id"];
                if (depKey is not null && operatorId is not null)
                {
                    return (200, Error("incorrect-request", "Both operator_id and dep_key"));
                }

                if (depKey is not null && !departments.Contains(depKey))
                {
                    return (200, Error("department-not-found"));
                }

                chat.Status = ChatStatus.Redirected;
                chat.Target = depKey is not null ? $"отдел «{depKey}»" : operatorId is not null ? $"оператор {operatorId}" : "общая очередь";
                chat.Add("info", text: $"Чат переведён: {chat.Target}. Дальше отвечают операторы Webim.");
                break;

            case "close_chat":
                chat.Status = ChatStatus.Closed;
                chat.Add("info", text: "Бот закрыл чат.");
                break;
        }
    }

    return (200, new JsonObject { ["result"] = "ok" });
}

// ---- The visitor side (the page): Webim → bot webhooks ----

app.MapPost("/mock/chats", async (StartChat start, MockState state, IHttpClientFactory http) =>
{
    var fields = new JsonObject();
    foreach (var (key, value) in new[] { ("name", start.Name), ("phone", start.Phone), ("email", start.Email) })
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            fields[key] = value;
        }
    }

    fields["site"] = "https://store.softline.ru";
    MockChat chat;
    JsonObject hook;
    lock (state)
    {
        chat = state.NewChat(fields);
        var messages = new JsonArray();
        if (!string.IsNullOrWhiteSpace(start.Text))
        {
            messages.Add(ToWire(chat.Add("visitor", text: start.Text.Trim())));
        }

        hook = NewChatHook(chat, messages);
    }

    _ = DeliverAsync(hook, chat, state, http);
    return Results.Ok(state.Snapshot(chat.Id));
});

app.MapPost("/mock/chats/{id:long}/messages", async (long id, VisitorMessage input, MockState state, IHttpClientFactory http) =>
{
    JsonObject? hook = null;
    lock (state)
    {
        if (!state.Chats.TryGetValue(id, out var chat))
        {
            return Results.NotFound();
        }

        MockMessage message;
        if (!string.IsNullOrEmpty(input.ButtonId) || !string.IsNullOrEmpty(input.ButtonText))
        {
            var keyboard = chat.Messages.LastOrDefault(m => m.Id == input.RequestMessageId);
            if (keyboard is not null)
            {
                keyboard.Responded = input.ButtonId;
            }

            message = chat.Add("keyboard_response", data: new JsonObject
            {
                ["button"] = new JsonObject { ["id"] = input.ButtonId, ["text"] = input.ButtonText },
                ["request"] = new JsonObject { ["messageId"] = input.RequestMessageId },
            });
        }
        else if (!string.IsNullOrWhiteSpace(input.Text))
        {
            message = chat.Add("visitor", text: input.Text.Trim());
        }
        else
        {
            return Results.BadRequest();
        }

        // Only chats on the robot reach the bot; after a redirect the operators of the account answer (not in the mock).
        if (chat.Status == ChatStatus.Bot)
        {
            hook = new JsonObject { ["event"] = "new_message", ["message"] = ToWire(message), ["chat_id"] = chat.Id };
        }
    }

    if (hook is not null)
    {
        _ = DeliverAsync(hook, state.Chats[id], state, http);
    }

    return Results.Ok(state.Snapshot(id));
});

// An operator gives the chat back to the robot: Webim sends new_chat again.
app.MapPost("/mock/chats/{id:long}/to-bot", async (long id, MockState state, IHttpClientFactory http) =>
{
    JsonObject hook;
    MockChat? chat;
    lock (state)
    {
        if (!state.Chats.TryGetValue(id, out chat))
        {
            return Results.NotFound();
        }

        chat.Status = ChatStatus.Bot;
        chat.Add("info", text: "Оператор вернул чат боту.");
        hook = NewChatHook(chat, []);
    }

    _ = DeliverAsync(hook, chat, state, http);
    return Results.Ok(state.Snapshot(id));
});

app.MapGet("/mock/chats/{id:long}", (long id, MockState state) =>
    state.Chats.ContainsKey(id) ? Results.Ok(state.Snapshot(id)) : Results.NotFound());

app.MapGet("/mock/log", (MockState state, int? after) => Results.Ok(state.LogAfter(after ?? 0)));

app.MapGet("/mock/config", () => new { botUrl, departments });

app.Run();

JsonObject NewChatHook(MockChat chat, JsonArray messages) => new()
{
    ["event"] = "new_chat",
    ["chat"] = new JsonObject { ["id"] = chat.Id },
    ["visitor"] = new JsonObject { ["id"] = chat.VisitorId, ["channel"] = null, ["fields"] = chat.Fields.DeepClone() },
    ["messages"] = messages,
};

// Like Webim: up to 5 attempts on connection errors (pauses 2, 4, 8, 16 s); an answer other than 200 {"result":"ok"}
// moves the chat to the general queue.
async Task DeliverAsync(JsonObject hook, MockChat chat, MockState state, IHttpClientFactory http)
{
    var body = hook.ToJsonString(MockState.Json);
    var eventName = (string)hook["event"]!;
    for (var attempt = 1; attempt <= 5; attempt++)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, botUrl) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            request.Headers.Add("X-Bot-API-Dialect", "Webim Standard");
            request.Headers.Add("X-Bot-API-Version", "2.0");
            request.Headers.Add("X-Webim-Version", "10.3.11-mock");
            using var response = await http.CreateClient("bot").SendAsync(request);
            var answer = await response.Content.ReadAsStringAsync();
            state.Log("webim → bot", eventName, body, (int)response.StatusCode, answer, chat.Id);
            if (!response.IsSuccessStatusCode || (string?)Parse(answer)?["result"] != "ok")
            {
                lock (state)
                {
                    chat.Status = ChatStatus.Redirected;
                    chat.Target = "общая очередь";
                    chat.Add("info", text: $"Бот ответил {(int)response.StatusCode} — чат переведён в общую очередь.");
                }
            }

            return;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            state.Log("webim → bot", eventName, body, 0, $"{ex.GetType().Name}: {ex.Message}", chat.Id);
            if (attempt < 5)
            {
                await Task.Delay(TimeSpan.FromSeconds(1 << attempt));
            }
        }
    }

    lock (state)
    {
        chat.Status = ChatStatus.Redirected;
        chat.Target = "общая очередь";
        chat.Add("info", text: "Бот недоступен — чат переведён в общую очередь.");
    }
}

static JsonObject ToWire(MockMessage m)
{
    var o = new JsonObject { ["id"] = m.Id, ["kind"] = m.Kind };
    if (m.Text is not null)
    {
        o["text"] = m.Text;
    }

    if (m.Data is not null)
    {
        o["data"] = m.Data.DeepClone();
    }

    return o;
}

static JsonObject Error(string code, string? desc = null)
{
    var o = new JsonObject { ["error"] = code };
    if (desc is not null)
    {
        o["desc"] = desc;
    }

    return o;
}

static JsonNode? Parse(string body)
{
    try
    {
        return string.IsNullOrWhiteSpace(body) ? null : JsonNode.Parse(body);
    }
    catch (JsonException)
    {
        return null;
    }
}

public partial class Program;

namespace WebimMock
{
    public sealed record StartChat(string? Name, string? Phone, string? Email, string? Text);

    public sealed record VisitorMessage(string? Text, string? ButtonId, string? ButtonText, string? RequestMessageId);

    public static class ChatStatus
    {
        public const string Bot = "bot";
        public const string Redirected = "redirected";
        public const string Closed = "closed";
    }

    public sealed class MockMessage
    {
        public required string Id { get; init; }

        public required string Kind { get; init; }

        public string? Text { get; init; }

        public JsonNode? Data { get; init; }

        public JsonNode? Buttons { get; init; }

        // keyboard: id of the pressed button.
        public string? Responded { get; set; }

        public DateTimeOffset At { get; init; }
    }

    public sealed class MockChat
    {
        public long Id { get; init; }

        public required string VisitorId { get; init; }

        public required JsonObject Fields { get; init; }

        public string Status { get; set; } = ChatStatus.Bot;

        public string? Target { get; set; }

        public List<MockMessage> Messages { get; } = [];

        public MockMessage Add(string kind, string? text = null, JsonNode? data = null, JsonNode? buttons = null)
        {
            var message = new MockMessage
            {
                Id = Guid.NewGuid().ToString("N"), Kind = kind, Text = text, Data = data, Buttons = buttons, At = DateTimeOffset.UtcNow,
            };
            Messages.Add(message);
            return message;
        }
    }

    public sealed record ApiCall(int N, DateTimeOffset At, string Direction, string Method, string Request, int Status, string Response, long? ChatId);

    public sealed class MockState
    {
        public static readonly JsonSerializerOptions Json = new()
        {
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Create(System.Text.Unicode.UnicodeRanges.All),
        };

        private readonly List<ApiCall> _log = [];
        private int _logCounter;
        // Ids keep growing across restarts of the mock: the bot remembers chats by id.
        private long _nextChatId = DateTimeOffset.UtcNow.ToUnixTimeSeconds() % 1_000_000_000;

        public Dictionary<long, MockChat> Chats { get; } = new();

        public MockChat NewChat(JsonObject fields)
        {
            var chat = new MockChat { Id = _nextChatId++, VisitorId = Guid.NewGuid().ToString("N"), Fields = fields };
            Chats[chat.Id] = chat;
            return chat;
        }

        public object Snapshot(long id)
        {
            lock (this)
            {
                var c = Chats[id];
                return new
                {
                    c.Id, c.VisitorId, c.Status, c.Target,
                    Fields = c.Fields.DeepClone(),
                    Messages = c.Messages.Select(m => new
                    {
                        m.Id, m.Kind, m.Text, Data = m.Data?.DeepClone(), Buttons = m.Buttons?.DeepClone(), m.Responded, m.At,
                    }).ToList(),
                };
            }
        }

        public void Log(string direction, string method, string request, int status, string response, long? chatId)
        {
            lock (_log)
            {
                _log.Add(new ApiCall(++_logCounter, DateTimeOffset.UtcNow, direction, method, request, status, response, chatId));
                if (_log.Count > 500)
                {
                    _log.RemoveRange(0, 100);
                }
            }
        }

        public List<ApiCall> LogAfter(int n)
        {
            lock (_log)
            {
                return _log.Where(c => c.N > n).ToList();
            }
        }
    }
}
