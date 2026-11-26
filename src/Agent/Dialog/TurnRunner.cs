using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Agent.Data;
using Llm;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;

namespace Agent.Dialog;

public sealed record HistoryItem(string Role, string Text);

/// <summary>Input of a turn. <see cref="State"/> is mutated by the turn and saved by the caller.</summary>
public sealed record TurnInput(Guid ConversationId, Guid TurnId, string Text, IReadOnlyList<HistoryItem> History, DialogState State);

/// <summary>What the turn did: the final event (message or error) and everything for the journal.</summary>
public sealed class TurnOutcome
{
    public TurnEvent Final { get; set; } = null!;

    public string Outcome { get; set; } = "answered";

    public int Steps { get; set; }

    public int ModelCalls { get; set; }

    public long InputTokens { get; set; }

    public long OutputTokens { get; set; }

    public long TotalTokens { get; set; }

    public decimal? Cost { get; set; }

    public string? Model { get; set; }

    public string PriceCheck { get; set; } = "ok";

    public string? Error { get; set; }

    public List<ToolCallRow> ToolCalls { get; } = [];

    public List<HandoffRequest> Handoffs { get; } = [];

    public List<string> Sources { get; } = [];

    internal void Add(LlmUsage usage)
    {
        ModelCalls++;
        InputTokens += usage.InputTokens;
        OutputTokens += usage.OutputTokens;
        TotalTokens += usage.TotalTokens;
        Model ??= usage.Model;
        if (usage.Cost is { } c)
        {
            Cost = (Cost ?? 0) + c;
        }
    }
}

/// <summary>
/// One dialog turn: the model + tools loop with limits (steps, tokens, time), statuses to the stream, hard rules in code
/// (price post-check, no-price handoff, quotes only from matched offers), then the checked answer as text-delta + message.
/// </summary>
public sealed class TurnRunner(
    IServiceProvider services,
    ToolExecutor tools,
    TicketNumbers tickets,
    LlmUsageCalculator usageCalculator,
    IOptions<AgentOptions> options,
    ILogger<TurnRunner> logger)
{
    public const string NoPricePhrase = "Цену и сроки по этой позиции уточнит менеджер.";

    public const string RegenerateInstruction =
        "Служебная проверка (это сообщение не от клиента): в твоём ответе есть суммы, которых нет в ответах инструментов " +
        "этого диалога: {0}. Перепиши ответ клиенту целиком без этих сумм — называй только цены, которые вернули инструменты, " +
        "а если цены нет, напиши, что её уточнит менеджер. Выведи только новый текст ответа клиенту.";

    private const string FinalizeInstruction =
        "Служебное сообщение (не от клиента): лимит обращений к инструментам на этот ход исчерпан. Ответь клиенту по уже " +
        "полученным данным, без новых вызовов инструментов; если данных не хватает — задай уточняющий вопрос или предложи " +
        "передать вопрос менеджеру.";

    public async Task<TurnOutcome> RunAsync(TurnInput input, Func<TurnEvent, Task> emit, CancellationToken requestAborted)
    {
        var o = options.Value;
        var outcome = new TurnOutcome();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Max(5, o.TurnTimeoutSeconds)));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(requestAborted, timeout.Token);
        var ct = linked.Token;

        try
        {
            var chat = services.GetRequiredService<IChatClient>();
            await emit(new StatusEvent("thinking", "Думаю…"));
            await RunLoopAsync(chat, input, outcome, emit, ct);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !requestAborted.IsCancellationRequested)
        {
            logger.LogWarning("Turn {TurnId} timed out after {Seconds} s", input.TurnId, o.TurnTimeoutSeconds);
            outcome.Outcome = "timeout";
            outcome.Error = "turn timeout";
            outcome.Final = new ErrorEvent("agent_timeout",
                "Не успел подготовить ответ. Попробуйте, пожалуйста, ещё раз или уточните запрос.");
            await emit(outcome.Final);
        }
        catch (OperationCanceledException) when (requestAborted.IsCancellationRequested)
        {
            logger.LogInformation("Turn {TurnId}: client disconnected", input.TurnId);
            outcome.Outcome = "aborted";
            outcome.Error = "client disconnected";
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Turn {TurnId} failed", input.TurnId);
            outcome.Outcome = "error";
            outcome.Error = ex.GetType().Name + ": " + ex.Message;
            outcome.Final = new ErrorEvent("agent_error",
                "Не получилось ответить — попробуйте, пожалуйста, ещё раз чуть позже.");
            await emit(outcome.Final);
        }

        return outcome;
    }

    private async Task RunLoopAsync(IChatClient chat, TurnInput input, TurnOutcome outcome, Func<TurnEvent, Task> emit,
        CancellationToken ct)
    {
        var o = options.Value;
        var state = input.State;
        var messages = new List<ChatMessage> { new(ChatRole.System, SystemPrompt.Build(state, input.History.Count == 0)) };
        messages.AddRange(input.History.Select(h =>
            new ChatMessage(h.Role == "assistant" ? ChatRole.Assistant : ChatRole.User, h.Text)));
        messages.Add(new ChatMessage(ChatRole.User, input.Text));

        // What happened in this turn: drives buttons, attachments and the no-price rule.
        JsonNode? lastPick = null;
        string? unavailableName = null;
        JsonObject? quote = null;

        string text;
        while (true)
        {
            var toolsAllowed = outcome.Steps < o.MaxToolSteps && outcome.TotalTokens < o.MaxTurnTokens;
            if (!toolsAllowed)
            {
                logger.LogInformation("Turn {TurnId}: tools off (steps {Steps}, tokens {Tokens})", input.TurnId, outcome.Steps,
                    outcome.TotalTokens);
                messages.Add(new ChatMessage(ChatRole.User, FinalizeInstruction));
            }

            var response = await chat.GetResponseAsync(messages, ChatOptions(toolsAllowed), ct);
            var usage = usageCalculator.From(response);
            outcome.Add(usage);

            var calls = response.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>().ToList();
            if (calls.Count == 0 || !toolsAllowed)
            {
                text = response.Text.Trim();
                break;
            }

            outcome.Steps++;
            messages.AddRange(response.Messages);
            for (var i = 0; i < calls.Count; i++)
            {
                var call = calls[i];
                if (Status(call.Name) is { } status)
                {
                    await emit(status);
                }

                var args = ToJsonObject(call.Arguments);
                var started = Stopwatch.GetTimestamp();
                var result = await tools.ExecuteAsync(call.Name, args, state, ct);
                var elapsed = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;

                state.Observe(call.Name, args, result.Output);
                CollectSources(result.Output, outcome.Sources);

                var parsed = TryParse(result.Output);
                switch (call.Name)
                {
                    case ToolNames.PickOffer when parsed is JsonObject pick:
                        lastPick = pick;
                        var pickStatus = DialogState.Str(pick["status"]);
                        if (pickStatus == "unavailable" || (pickStatus == "match" && DialogState.Dec(pick["price"]) is <= 0))
                        {
                            unavailableName = DialogState.Str(pick["name"]) ?? "позиция";
                        }

                        break;
                    case ToolNames.CreateQuote when parsed is JsonObject q && result.Status == "ok" && q["url"] is not null:
                        quote = q;
                        break;
                }

                if (result.Handoff is { } handoff)
                {
                    await RegisterHandoffAsync(handoff, state, outcome, emit);
                }

                // Usage of the model round goes to its first call; the turn row has the totals.
                outcome.ToolCalls.Add(new ToolCallRow
                {
                    ConversationId = input.ConversationId,
                    TurnId = input.TurnId,
                    Step = outcome.Steps,
                    CallId = call.CallId,
                    Tool = call.Name,
                    Input = args?.ToJsonString() ?? "{}",
                    Output = result.Output,
                    Status = result.Status,
                    DurationMs = elapsed,
                    InputTokens = i == 0 ? usage.InputTokens : 0,
                    OutputTokens = i == 0 ? usage.OutputTokens : 0,
                    Cost = i == 0 ? usage.Cost : null,
                    CreatedAt = DateTimeOffset.UtcNow,
                });

                messages.Add(new ChatMessage(ChatRole.Tool, [new FunctionResultContent(call.CallId, result.Output)]));
            }
        }

        text = await CheckPricesAsync(chat, messages, text, state, outcome, ct);

        // Hard rule: no price / not available -> the template phrase and a manager.
        if (unavailableName is not null)
        {
            if (!text.Contains("уточнит менеджер", StringComparison.OrdinalIgnoreCase))
            {
                text = (text + "\n\n" + NoPricePhrase).Trim();
            }

            var matched = lastPick is JsonObject lp && DialogState.Str(lp["status"]) == "match" && DialogState.Dec(lp["price"]) > 0;
            if (outcome.Handoffs.Count == 0 && !matched)
            {
                var handoff = new HandoffRequest(await tickets.NextAsync(ct), HandoffReasons.NoPrice,
                    $"Нет цены или наличия: {unavailableName}. Запрос клиента: {input.Text}");
                await RegisterHandoffAsync(handoff, state, outcome, emit);
                text += $"\n\nПередал запрос менеджеру, номер обращения {handoff.TicketId}.";
            }
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            text = outcome.Handoffs.Count > 0
                ? $"Передал ваш вопрос менеджеру, номер обращения {outcome.Handoffs[^1].TicketId}."
                : "Уточните, пожалуйста, что именно вы ищете — подберу вариант по каталогу.";
        }

        var buttons = Buttons(lastPick, quote, outcome);
        var attachments = quote is null ? null : new[] { QuoteAttachment(quote) };

        await StreamTextAsync(text, emit, ct);
        outcome.Outcome = outcome.Handoffs.Count > 0 ? "handoff" : "answered";
        outcome.Final = new MessageEvent(text, buttons.Count > 0 ? buttons : null, attachments);
        await emit(outcome.Final);
    }

    /// <summary>
    /// Hard rule «нет цен вне фида»: amounts in the answer must be among the numbers of tool answers / client messages.
    /// Otherwise one regeneration without them; if it still has unknown amounts, they are cut out of the text.
    /// </summary>
    private async Task<string> CheckPricesAsync(IChatClient chat, List<ChatMessage> messages, string text, DialogState state,
        TurnOutcome outcome, CancellationToken ct)
    {
        var unknown = PriceGuard.Unknown(text, state.Amounts);
        if (unknown.Count == 0)
        {
            return text;
        }

        logger.LogWarning("Price check failed: {Amounts} not in tool answers, regenerating",
            string.Join("; ", unknown.Select(u => u.Text)));
        outcome.PriceCheck = "regenerated";

        messages.Add(new ChatMessage(ChatRole.Assistant, text));
        messages.Add(new ChatMessage(ChatRole.User,
            string.Format(RegenerateInstruction, string.Join(", ", unknown.Select(u => u.Text)))));
        var response = await chat.GetResponseAsync(messages, ChatOptions(toolsAllowed: false), ct);
        outcome.Add(usageCalculator.From(response));

        var retry = response.Text.Trim();
        if (retry.Length == 0)
        {
            outcome.PriceCheck = "stripped";
            return PriceGuard.Strip(text, unknown);
        }

        var stillUnknown = PriceGuard.Unknown(retry, state.Amounts);
        if (stillUnknown.Count == 0)
        {
            return retry;
        }

        logger.LogWarning("Price check failed again: {Amounts}, stripping", string.Join("; ", stillUnknown.Select(u => u.Text)));
        outcome.PriceCheck = "stripped";
        return PriceGuard.Strip(retry, stillUnknown);
    }

    private ChatOptions ChatOptions(bool toolsAllowed)
    {
        var o = options.Value;
        return new ChatOptions
        {
            Tools = toolsAllowed ? [.. ToolCatalog.All] : null,
            ToolMode = toolsAllowed ? ChatToolMode.Auto : null,
            AllowMultipleToolCalls = toolsAllowed ? true : null,
            Temperature = o.Temperature,
            MaxOutputTokens = o.MaxOutputTokens,
        };
    }

    private static async Task RegisterHandoffAsync(HandoffRequest handoff, DialogState state, TurnOutcome outcome,
        Func<TurnEvent, Task> emit)
    {
        outcome.Handoffs.Add(handoff);
        state.Handoffs.Add(handoff.TicketId);
        await emit(new HandoffEvent(handoff.TicketId, handoff.Reason, "Вопрос передан менеджеру", handoff.Summary,
            JsonSerializer.SerializeToNode(state.Slots, DialogState.Json) as JsonObject));
    }

    private IReadOnlyList<Button> Buttons(JsonNode? lastPick, JsonObject? quote, TurnOutcome outcome)
    {
        if (outcome.Handoffs.Count > 0 || quote is not null || lastPick is not JsonObject pick)
        {
            return [];
        }

        return DialogState.Str(pick["status"]) switch
        {
            "need" => ReplyButtons.FromNeed(pick["need"]),
            "match" when DialogState.Dec(pick["price"]) > 0 => MatchButtons(pick),
            _ => [],
        };
    }

    private static IReadOnlyList<Button> MatchButtons(JsonObject pick)
    {
        var buttons = new List<Button> { Button.Reply("Сделать КП", "Да, подготовьте, пожалуйста, КП на этот вариант") };
        if (DialogState.Str(pick["url"]) is { } url && IsHttpUrl(url))
        {
            buttons.Add(Button.Link("Открыть на сайте", url));
        }

        return buttons;
    }

    private Attachment QuoteAttachment(JsonObject quote)
    {
        var url = DialogState.Str(quote["url"]) ?? "";
        if (!IsHttpUrl(url) && !string.IsNullOrWhiteSpace(options.Value.PublicBaseUrl))
        {
            url = options.Value.PublicBaseUrl!.TrimEnd('/') + "/" + url.TrimStart('/');
        }

        var number = DialogState.Str(quote["number"]) ?? DialogState.Str(quote["quote_id"]) ?? "";
        return new Attachment(number.Length > 0 ? $"КП № {number}.pdf" : "КП.pdf", url, "application/pdf");
    }

    // "/api/quotes/1.pdf" is an absolute file Uri on Unix: check the scheme.
    private static bool IsHttpUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    private async Task StreamTextAsync(string text, Func<TurnEvent, Task> emit, CancellationToken ct)
    {
        var o = options.Value;
        var words = text.Split(' ');
        var size = Math.Max(1, o.DeltaWords);
        for (var i = 0; i < words.Length; i += size)
        {
            var chunk = string.Join(' ', words.Skip(i).Take(size));
            await emit(new TextDeltaEvent(i == 0 ? chunk : " " + chunk));
            if (o.DeltaDelayMs > 0)
            {
                await Task.Delay(o.DeltaDelayMs, ct);
            }
        }
    }

    private static StatusEvent? Status(string tool) => tool switch
    {
        ToolNames.SearchProducts or ToolNames.GetProduct => new StatusEvent("searching_catalog", "Ищу в каталоге…"),
        ToolNames.PickOffer => new StatusEvent("picking_offer", "Подбираю вариант…"),
        ToolNames.SearchKb => new StatusEvent("searching_kb", "Ищу в базе знаний…"),
        ToolNames.CreateQuote => new StatusEvent("preparing_quote", "Готовлю КП…"),
        ToolNames.Handoff => new StatusEvent("handoff", "Передаю менеджеру…"),
        _ => null,
    };

    private static JsonObject? ToJsonObject(IDictionary<string, object?>? arguments)
    {
        if (arguments is null)
        {
            return null;
        }

        return JsonSerializer.SerializeToNode(arguments, AIJsonUtilities.DefaultOptions) as JsonObject;
    }

    private static JsonNode? TryParse(string text)
    {
        try
        {
            return JsonNode.Parse(text);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // Urls of cards / KB fragments the answer relies on: written to the journal only.
    private static void CollectSources(string output, List<string> sources)
    {
        if (TryParse(output) is not { } root)
        {
            return;
        }

        foreach (var url in Urls(root).Distinct())
        {
            if (!sources.Contains(url) && sources.Count < 50)
            {
                sources.Add(url);
            }
        }

        static IEnumerable<string> Urls(JsonNode node) => node switch
        {
            JsonObject obj => obj.SelectMany(kv =>
                kv.Key == "url" && DialogState.Str(kv.Value) is { } u ? [u] : kv.Value is null ? [] : Urls(kv.Value)),
            JsonArray arr => arr.Where(n => n is not null).SelectMany(n => Urls(n!)),
            _ => [],
        };
    }
}
