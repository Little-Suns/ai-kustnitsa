using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace ChatGateway.Webim;

// Bot → Webim calls: POST {BaseUrl}/api/bot/v2/{send_message|redirect_chat|close_chat}, "Authorization: Token {token}".
// Retries network errors, 429 and 5xx (a send_message retried after a lost response may show twice — better than lost).
// Webim reports business errors as 200 {"error": "chat-not-found", "desc": …}: not retried, logged, returned to the caller.
public sealed class WebimClient(HttpClient http, IOptions<WebimOptions> options, ILogger<WebimClient> logger)
{
    public const string ApiPath = "api/bot/v2/";

    public Task<WebimResult> SendMessageAsync(long chatId, WebimOutgoingMessage message, CancellationToken ct) =>
        PostAsync("send_message", new { message, chat_id = chatId }, chatId, ct);

    public Task<WebimResult> SendTextAsync(long chatId, string text, CancellationToken ct) =>
        SendMessageAsync(chatId, new WebimOutgoingMessage(WebimMessageKinds.Operator, Text: text), ct);

    // Department when depKey is set, otherwise the general queue.
    public Task<WebimResult> RedirectAsync(long chatId, string? depKey, CancellationToken ct) =>
        string.IsNullOrWhiteSpace(depKey)
            ? PostAsync("redirect_chat", new { chat_id = chatId }, chatId, ct)
            : PostAsync("redirect_chat", new { dep_key = depKey, chat_id = chatId }, chatId, ct);

    public Task<WebimResult> CloseAsync(long chatId, CancellationToken ct) =>
        PostAsync("close_chat", new { chat_id = chatId }, chatId, ct);

    private async Task<WebimResult> PostAsync(string method, object body, long chatId, CancellationToken ct)
    {
        var settings = options.Value;
        var json = JsonSerializer.Serialize(body, WebimJson.Options);
        var attempts = Math.Max(1, settings.MaxAttempts);
        string error = "";

        for (var attempt = 1; attempt <= attempts; attempt++)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, ApiPath + method)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json"),
                };
                request.Headers.Authorization = new AuthenticationHeaderValue("Token", settings.Token);
                using var response = await http.SendAsync(request, ct);
                var text = await response.Content.ReadAsStringAsync(ct);

                if (response.IsSuccessStatusCode)
                {
                    var code = ErrorCode(text);
                    if (code is null)
                    {
                        return WebimResult.Success;
                    }

                    logger.LogWarning("Webim {Method} for chat {ChatId} failed: {Error} {Body}", method, chatId, code, text);
                    return new WebimResult(false, code);
                }

                error = ErrorCode(text) ?? $"http-{(int)response.StatusCode}";
                if (!IsTransient(response.StatusCode))
                {
                    logger.LogError("Webim {Method} for chat {ChatId} rejected: {Status} {Body}",
                        method, chatId, (int)response.StatusCode, text);
                    return new WebimResult(false, error);
                }
            }
            catch (Exception ex) when (ex is HttpRequestException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
            {
                error = ex.GetType().Name;
                logger.LogWarning(ex, "Webim {Method} for chat {ChatId}: attempt {Attempt}/{Attempts} failed",
                    method, chatId, attempt, attempts);
            }

            if (attempt < attempts)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(settings.RetryDelayMs * (1 << (attempt - 1))), ct);
            }
        }

        logger.LogError("Webim {Method} for chat {ChatId} failed after {Attempts} attempts: {Error}", method, chatId, attempts, error);
        return new WebimResult(false, error);
    }

    private static bool IsTransient(HttpStatusCode status) =>
        status is HttpStatusCode.TooManyRequests or HttpStatusCode.RequestTimeout || (int)status >= 500;

    private static string? ErrorCode(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("error", out var error)
                && error.ValueKind == JsonValueKind.String
                    ? error.GetString()
                    : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
