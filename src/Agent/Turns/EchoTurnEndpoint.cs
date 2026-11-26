using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;

namespace Agent.Turns;

// Contract: docs/agent-contract.md. POST /api/turns streams the turn as NDJSON.
public sealed record TurnRequest(Guid ConversationId, Guid TurnId, string Text, IReadOnlyList<TurnHistoryItem>? History);

public sealed record TurnHistoryItem(string Role, string Text);

// STUB until T-501: echoes the user text word by word.
// "/handoff" — handoff to a manager, "/error" — agent error; everything else — echo.
public static class EchoTurnEndpoint
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
    };

    public static IEndpointRouteBuilder MapEchoTurns(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/turns", HandleAsync);
        return app;
    }

    private static async Task HandleAsync(TurnRequest request, HttpContext http, IConfiguration config)
    {
        var ct = http.RequestAborted;
        var delay = TimeSpan.FromMilliseconds(config.GetValue("EchoStub:DelayMs", 80));
        http.Response.ContentType = "application/x-ndjson; charset=utf-8";

        async Task Send(object ev)
        {
            await http.Response.WriteAsync(JsonSerializer.Serialize(ev, Json) + "\n", ct);
            await http.Response.Body.FlushAsync(ct);
        }

        var text = request.Text.Trim();
        await Send(new { type = "status", code = "thinking", text = "Думаю…" });
        await Task.Delay(delay, ct);

        if (text.StartsWith("/error", StringComparison.OrdinalIgnoreCase))
        {
            await Send(new { type = "error", code = "stub_error", message = "Заглушка агента: тестовая ошибка." });
            return;
        }

        if (text.StartsWith("/handoff", StringComparison.OrdinalIgnoreCase))
        {
            var ticketId = "H-" + request.TurnId.ToString("N")[^6..].ToUpperInvariant();
            await Send(new { type = "status", code = "handoff", text = "Передаю менеджеру" });
            await Send(new { type = "handoff", ticketId, reason = "user_request", text = "Вопрос передан менеджеру" });
            await Send(new
            {
                type = "message",
                text = $"Передал ваш вопрос менеджеру, номер обращения {ticketId}. Он ответит в рабочее время.",
            });
            return;
        }

        await Send(new { type = "status", code = "searching_catalog", text = "Ищу в каталоге" });
        var answer = $"Эхо ({(request.History?.Count ?? 0)} сообщений в истории): {text}";
        var words = answer.Split(' ');
        for (var i = 0; i < words.Length; i++)
        {
            await Task.Delay(delay, ct);
            await Send(new { type = "text-delta", text = i == 0 ? words[i] : " " + words[i] });
        }

        await Send(new
        {
            type = "message",
            text = answer,
            buttons = new object[]
            {
                new { type = "reply", label = "Повторить", value = text },
                new { type = "link", label = "Каталог Softline", url = "https://store.softline.ru/" },
            },
        });
    }
}
