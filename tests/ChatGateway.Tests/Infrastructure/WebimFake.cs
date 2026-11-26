using System.Net.Http.Json;
using System.Text.Json.Nodes;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;

namespace ChatGateway.Tests.Infrastructure;

public sealed record WebimCall(string Method, JsonObject Body, string? Authorization)
{
    public string? Kind => (string?)Body["message"]?["kind"];

    public string? Text => (string?)Body["message"]?["text"];
}

// Webim account API (/api/bot/v2/*) on WireMock: answers {"result":"ok"} unless a test stubs otherwise.
public sealed class WebimFake : IDisposable
{
    public const string Token = "test-webim-token";
    public const string Secret = "test-secret";

    public WebimFake()
    {
        Server.Given(Request.Create().WithPath("/api/bot/v2/*").UsingPost()).AtPriority(100)
            .RespondWith(Response.Create().WithStatusCode(200).WithHeader("Content-Type", "application/json").WithBody("""{"result":"ok"}"""));
    }

    public WireMockServer Server { get; } = WireMockServer.Start();

    public static long NewChatId() => Random.Shared.NextInt64(1, long.MaxValue / 2);

    public static string NewMessageId() => Guid.NewGuid().ToString("N");

    public Dictionary<string, string?> Settings(bool redirectOnHandoff = true) => new()
    {
        ["Webim:BaseUrl"] = Server.Url,
        ["Webim:Token"] = Token,
        ["Webim:WebhookSecret"] = Secret,
        ["Webim:DepartmentKey"] = "sales",
        ["Webim:RedirectOnHandoff"] = redirectOnHandoff.ToString(),
        ["Webim:PublicBaseUrl"] = "https://chat.example.test",
        ["Webim:Greeting"] = "Здравствуйте! Чем помочь?",
        ["Webim:RetryDelayMs"] = "10",
        ["Webim:RelayHeartbeatSeconds"] = "1",
    };

    public List<WebimCall> Calls(long chatId) =>
        Server.LogEntries
            .OrderBy(e => e.RequestMessage!.DateTime)
            .Select(e => new WebimCall(
                e.RequestMessage!.Path.Split('/').Last(),
                JsonNode.Parse(e.RequestMessage.Body!)!.AsObject(),
                e.RequestMessage.Headers?.TryGetValue("Authorization", out var auth) == true ? auth.FirstOrDefault() : null))
            .Where(c => (long?)c.Body["chat_id"] == chatId)
            .ToList();

    public async Task<List<WebimCall>> WaitAsync(long chatId, Func<List<WebimCall>, bool> done, int timeoutSeconds = 15)
    {
        var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
        while (true)
        {
            var calls = Calls(chatId);
            if (done(calls))
            {
                return calls;
            }

            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("Webim calls so far: " + string.Join("; ", calls.Select(c => c.Body.ToJsonString())));
            }

            await Task.Delay(50);
        }
    }

    // Webim → bot webhook.
    public static Task<HttpResponseMessage> PostHookAsync(HttpClient client, object body, string secret = Secret) =>
        client.PostAsJsonAsync($"/webim/bot/{secret}", body);

    public static object NewChat(long chatId, params object[] messages) => new
    {
        @event = "new_chat",
        chat = new { id = chatId },
        visitor = new
        {
            id = "03e1c040d8214bfa8ccfbb053186a24a",
            channel = (object?)null,
            fields = new { name = "Анна", phone = "+7 900 000-00-00" },
        },
        messages,
    };

    public static object VisitorText(string text, string? id = null) => new { id = id ?? NewMessageId(), kind = "visitor", text };

    public static object NewMessage(long chatId, object message) => new { @event = "new_message", message, chat_id = chatId };

    public static object ButtonPress(string buttonId, string text) => new
    {
        id = NewMessageId(),
        kind = "keyboard_response",
        data = new { button = new { id = buttonId, text }, request = new { messageId = NewMessageId() } },
    };

    public void Dispose() => Server.Stop();
}
