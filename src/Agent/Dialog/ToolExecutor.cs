using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;

namespace Agent.Dialog;

/// <summary>A handoff requested in the turn (by the model or by the no-price rule).</summary>
public sealed record HandoffRequest(string TicketId, string Reason, string Summary);

/// <summary>What a tool call produced: the answer for the model as-is, a status for the journal, side effects
/// (a handoff, a form to show under the answer).</summary>
public sealed record ToolResult(string Output, string Status, HandoffRequest? Handoff = null, Form? Form = null);

/// <summary>
/// Runs one tool call: HTTP to Catalog / Knowledge (service discovery), or local tools (update_slots, handoff).
/// Answers of the services go to the model as they are (they are compact already). Never throws for a tool failure:
/// the model gets a clear error and may go on without the tool.
/// </summary>
public sealed class ToolExecutor(
    IHttpClientFactory httpClientFactory,
    TicketNumbers tickets,
    IOptions<AgentOptions> options,
    ILogger<ToolExecutor> logger)
{
    public const string CatalogClient = "catalog";
    public const string KnowledgeClient = "knowledge";

    /// <summary>Catalog client for create_quote: no retries (a retried POST may make a second quote).</summary>
    public const string CatalogQuoteClient = "catalog-quote";

    public async Task<ToolResult> ExecuteAsync(string tool, JsonObject? args, DialogState state, Guid turnId, CancellationToken ct)
    {
        switch (tool)
        {
            case ToolNames.SearchProducts:
            case ToolNames.GetProduct:
            case ToolNames.PickOffer:
                return await PostAsync(CatalogClient, tool, args ?? [], ct);
            case ToolNames.SearchKb:
                return await PostAsync(KnowledgeClient, tool, args ?? [], ct);
            case ToolNames.CreateQuote:
                var check = QuoteGuard.Check(args, state);
                if (check.Error is not null)
                {
                    // No customer: the client gets the requisites form with what is already known (T-544).
                    return new ToolResult(Error("rejected", check.Error), "rejected",
                        Form: check.NeedsRequisites ? ReplyForms.Requisites(null, state.Slots) : null);
                }

                // The same items and customer as a quote of this dialog: that quote, not a new one.
                if (state.Quotes.LastOrDefault(q => q.Signature == check.Signature && q.Url is not null) is { } existing)
                {
                    return new ToolResult(Reused(existing), "reused");
                }

                // Catalog may dedupe by it (T-526); until then it is ignored.
                check.Request!["idempotency_key"] = $"{turnId:N}-{check.Signature}";
                return await PostAsync(CatalogQuoteClient, tool, check.Request, ct);
            case ToolNames.UpdateSlots:
                var changed = state.MergeSlots(args?["slots"] as JsonObject);
                return new ToolResult(
                    new JsonObject
                    {
                        ["status"] = "ok",
                        ["changed"] = new JsonArray(changed.Select(c => (JsonNode?)c).ToArray()),
                        ["slots"] = JsonSerializer.SerializeToNode(state.Slots, DialogState.Json),
                    }.ToJsonString(DialogState.Json),
                    "ok");
            case ToolNames.RequestDetails:
                var fields = (args?["fields"] as JsonArray)?.Select(DialogState.Str).OfType<string>();
                var form = ReplyForms.Requisites(fields, state.Slots);
                return new ToolResult(
                    new JsonObject
                    {
                        ["status"] = "ok",
                        ["fields"] = new JsonArray(form.Fields.Select(f => (JsonNode?)f.Id).ToArray()),
                        ["note"] = "Форма показана клиенту под твоим сообщением. Напиши одну короткую фразу, например " +
                                   "«Заполните, пожалуйста, реквизиты ниже — или напишите их текстом»; поля не перечисляй.",
                    }.ToJsonString(DialogState.Json),
                    "ok", Form: form);
            case ToolNames.Handoff:
                state.MergeSlots(args?["slots"] as JsonObject);
                var handoff = new HandoffRequest(
                    await tickets.NextAsync(ct),
                    HandoffReasons.Normalize(DialogState.Str(args?["reason"])),
                    DialogState.Str(args?["summary"])?.Trim() is { Length: > 0 } s ? s : "Клиенту нужна помощь менеджера");
                return new ToolResult(
                    new JsonObject { ["status"] = "ok", ["ticket_id"] = handoff.TicketId }.ToJsonString(DialogState.Json),
                    "ok", handoff);
            default:
                return new ToolResult(Error("error", $"Инструмента {tool} нет."), "error");
        }
    }

    private async Task<ToolResult> PostAsync(string client, string tool, JsonObject body, CancellationToken ct)
    {
        try
        {
            using var content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
            using var response = await httpClientFactory.CreateClient(client).PostAsync($"/tools/{tool}", content, ct);
            var text = await response.Content.ReadAsStringAsync(ct);

            if (response.IsSuccessStatusCode)
            {
                return new ToolResult(Cut(text), "ok");
            }

            // get_product answers 404 with {"status":"not_found"}: that is an answer, not a failure.
            if (response.StatusCode == HttpStatusCode.NotFound && IsToolAnswer(text))
            {
                return new ToolResult(Cut(text), "ok");
            }

            // No such endpoint (the service is not deployed yet: search_kb / create_quote) or the service is down.
            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed || (int)response.StatusCode >= 500)
            {
                logger.LogWarning("Tool {Tool} unavailable: HTTP {Status}", tool, (int)response.StatusCode);
                return Unavailable(tool);
            }

            // 400: the model sent bad arguments or the service refused (create_quote: reasons per item); the answer
            // explains it, so the model gets it as-is when it is the tool's JSON.
            if (IsJsonObject(text))
            {
                return new ToolResult(Cut(text), "error");
            }

            return new ToolResult(Error("error", $"Неверный запрос к {tool} (HTTP {(int)response.StatusCode}): {Cut(text, 500)}"), "error");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException { CancellationToken.IsCancellationRequested: false }
                                       or Polly.Timeout.TimeoutRejectedException)
        {
            logger.LogWarning(ex, "Tool {Tool} unavailable", tool);
            return Unavailable(tool);
        }
    }

    private static string Reused(QuoteRef quote) => new JsonObject
    {
        ["status"] = "created",
        ["quote_id"] = quote.QuoteId,
        ["number"] = quote.Number,
        ["url"] = quote.Url,
        ["total"] = quote.Total,
        ["note"] = "КП с этими позициями и заказчиком уже создано в этом диалоге — это оно, новое не создавалось.",
    }.ToJsonString(DialogState.Json);

    private static ToolResult Unavailable(string tool) => new(
        Error("unavailable", $"Инструмент {tool} сейчас недоступен. Продолжайте без него: не придумывайте данные, " +
                             "при необходимости предложите клиенту передать вопрос менеджеру."),
        "unavailable");

    private static string Error(string status, string message) =>
        new JsonObject { ["status"] = status, ["error"] = message }.ToJsonString(DialogState.Json);

    private string Cut(string text, int? max = null)
    {
        var limit = max ?? options.Value.MaxToolOutputChars;
        return text.Length <= limit ? text : text[..limit] + "…";
    }

    private static bool IsJsonObject(string text)
    {
        try
        {
            return JsonNode.Parse(text) is JsonObject;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    // A tool answer has "status" (get_product's not_found); a bare 404 of a missing route has not.
    private static bool IsToolAnswer(string text)
    {
        try
        {
            return JsonNode.Parse(text) is JsonObject obj && obj.ContainsKey("status");
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
