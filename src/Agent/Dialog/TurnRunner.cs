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
    public const string ManagerRole = Agent.Turns.TurnEndpoint.ManagerRole;

    public const string ManagerPrefix = "[Ответ менеджера] ";

    public const string NoPricePhrase = "Цену и сроки по этой позиции уточнит менеджер.";

    public const string RegenerateInstruction =
        "Служебная проверка: в твоём ответе есть суммы, которых нет в ответах инструментов " +
        "этого диалога: {0}. Перепиши ответ клиенту целиком без этих сумм — называй только цены, которые вернули инструменты, " +
        "а если цены нет, напиши, что её уточнит менеджер. Выведи только новый текст ответа клиенту.";

    private const string FinalizeInstruction =
        "Служебное сообщение: лимит обращений к инструментам на этот ход исчерпан. Ответь клиенту по уже " +
        "полученным данным, без новых вызовов инструментов; если данных не хватает — задай уточняющий вопрос или предложи " +
        "передать вопрос менеджеру.";

    private const string EmptyAnswerInstruction =
        "Служебное сообщение: инструменты сейчас недоступны. Напиши ответ клиенту обычным текстом по уже полученным " +
        "данным: варианты с ценами из ответов инструментов или уточняющий вопрос.";

    public async Task<TurnOutcome> RunAsync(TurnInput input, Func<TurnEvent, Task> emit, CancellationToken requestAborted)
    {
        var o = options.Value;
        var outcome = new TurnOutcome();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Max(5, o.TurnTimeoutSeconds)));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(requestAborted, timeout.Token);
        var ct = linked.Token;

        try
        {
            if (IsHumanRequest(input))
            {
                await HandOffToHumanAsync(input, outcome, emit, ct, requestAborted);
                return outcome;
            }

            var chat = services.GetRequiredService<IChatClient>();
            await emit(new StatusEvent("thinking", "Думаю…"));
            await RunLoopAsync(chat, input, outcome, emit, ct, requestAborted);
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
        CancellationToken ct, CancellationToken requestAborted)
    {
        var o = options.Value;
        var state = input.State;
        var afterHours = o.ManagerHours.AfterHoursNote(DateTimeOffset.UtcNow);
        var messages = new List<ChatMessage>
        {
            new(ChatRole.System, SystemPrompt.Build(state, input.History.Count == 0, afterHours is null ? null : o.ManagerHours.Label)),
        };
        messages.AddRange(input.History.Select(ToChatMessage));
        messages.Add(new ChatMessage(ChatRole.User, ClientText.Sanitize(input.Text)));

        // What happened in this turn: drives buttons, attachments and the no-price rule.
        JsonNode? lastPick = null;
        var anyMatched = false;
        string? unavailableName = null;
        JsonObject? quote = null;
        string? quoteOutput = null;
        Form? requestedForm = null;

        string text;
        while (true)
        {
            var toolsAllowed = outcome.Steps < o.MaxToolSteps && outcome.TotalTokens < o.MaxTurnTokens;
            if (!toolsAllowed)
            {
                logger.LogInformation("Turn {TurnId}: tools off (steps {Steps}, tokens {Tokens})", input.TurnId, outcome.Steps,
                    outcome.TotalTokens);
                messages.Add(new ChatMessage(ServiceRole, FinalizeInstruction));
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
                var result = call.Name switch
                {
                    // One handoff per turn: a repeated one gets the ticket already given.
                    ToolNames.Handoff when outcome.Handoffs.Count > 0 => new ToolResult(
                        new JsonObject { ["status"] = "ok", ["ticket_id"] = outcome.Handoffs[0].TicketId, ["note"] = "Вопрос уже передан менеджеру в этом ходе." }
                            .ToJsonString(DialogState.Json), "duplicate"),
                    // One quote per turn: a repeated create_quote gets the quote already made.
                    ToolNames.CreateQuote when quoteOutput is not null => new ToolResult(
                        AddNote(quoteOutput, "КП в этом ходе уже создано, новое не создаётся."), "duplicate"),
                    _ => await tools.ExecuteAsync(call.Name, args, state, input.TurnId, ct),
                };
                var elapsed = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;

                state.Observe(call.Name, args, result.Output);
                CollectSources(result.Output, outcome.Sources);

                var parsed = TryParse(result.Output);
                switch (call.Name)
                {
                    case ToolNames.PickOffer when parsed is JsonObject pick:
                        var pickStatus = DialogState.Str(pick["status"]);
                        var priced = pickStatus == "match" && DialogState.Dec(pick["price"]) > 0;
                        // A priced match keeps its buttons («Сделать КП», link) when a later pick of the turn has no price.
                        if (priced || !anyMatched)
                        {
                            lastPick = pick;
                        }

                        anyMatched |= priced;
                        if (pickStatus == "unavailable" || (pickStatus == "match" && DialogState.Dec(pick["price"]) is <= 0))
                        {
                            unavailableName = DialogState.Str(pick["name"]) ?? "позиция";
                        }

                        break;
                    case ToolNames.CreateQuote when parsed is JsonObject q && result.Status is "ok" or "reused" && q["url"] is not null:
                        quote = q;
                        quoteOutput = result.Output;
                        break;
                }

                if (result.Handoff is { } handoff)
                {
                    await RegisterHandoffAsync(handoff, state, outcome, emit);
                }

                requestedForm = result.Form ?? requestedForm;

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

        // An empty answer without a handoff (the model asked for a tool after tools went off, or returned nothing): one
        // text-only retry, otherwise the client would get only the no-price phrase or the generic fallback below. Not when
        // the no-price handoff below is certain: its phrase is the answer.
        var noPriceHandoff = unavailableName is not null && !anyMatched;
        if (text.Length == 0 && outcome.Handoffs.Count == 0 && !noPriceHandoff)
        {
            logger.LogWarning("Turn {TurnId}: empty answer, asking again for text", input.TurnId);
            messages.Add(new ChatMessage(ServiceRole, EmptyAnswerInstruction));
            var retry = await chat.GetResponseAsync(messages, ChatOptions(toolsAllowed: false), ct);
            outcome.Add(usageCalculator.From(retry));
            text = retry.Text.Trim();
        }

        text = await CheckPricesAsync(chat, messages, text, state, outcome, ct);

        // Hard rule: no price / not available -> the template phrase and a manager. Not when another offer of this turn
        // has a price: the client got priced options (stand 27.11: a handoff there silenced the agent mid-selection).
        if (noPriceHandoff)
        {
            if (!text.Contains("менеджер", StringComparison.OrdinalIgnoreCase))
            {
                text = (text + "\n\n" + NoPricePhrase).Trim();
            }

            if (outcome.Handoffs.Count == 0)
            {
                var handoff = new HandoffRequest(await tickets.NextAsync(ct), HandoffReasons.NoPrice,
                    $"Нет цены или наличия: {unavailableName}. Запрос клиента: {input.Text}");
                await RegisterHandoffAsync(handoff, state, outcome, emit);
                text += $"\n\nПередал запрос менеджеру, номер обращения {handoff.TicketId}.";
            }
        }
        else if (unavailableName is not null && !text.Contains("менеджер", StringComparison.OrdinalIgnoreCase))
        {
            // Priced options plus one without a price: the client learns about it and how to get a manager.
            text += $"\n\nПо позиции «{unavailableName}» цены сейчас нет. Если нужна именно она, напишите «Позовите менеджера» — передам вопрос.";
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            text = outcome.Handoffs.Count > 0
                ? $"Передал ваш вопрос менеджеру, номер обращения {outcome.Handoffs[^1].TicketId}."
                : "Уточните, пожалуйста, что именно вы ищете — подберу вариант по каталогу.";
        }

        // A handoff outside the managers' hours: the client learns when the answer comes and may leave an e-mail (T-545).
        if (outcome.Handoffs.Count > 0 && afterHours is not null && !text.Contains("нерабочее время", StringComparison.OrdinalIgnoreCase))
        {
            text += "\n\n" + afterHours;
        }

        // A form (T-544) replaces the quick replies: its first field has the same choices.
        var form = ReplyForm(lastPick, requestedForm, quote, outcome);
        var buttons = form is null ? Buttons(lastPick, quote, outcome) : [];
        var attachments = quote is null ? null : new[] { QuoteAttachment(quote) };

        // The answer is checked: the turn timeout no longer applies, only a client that went away stops the stream.
        await StreamTextAsync(text, emit, requestAborted);
        outcome.Outcome = outcome.Handoffs.Count > 0 ? "handoff" : "answered";
        outcome.Final = new MessageEvent(text, buttons.Count > 0 ? buttons : null, attachments, form);
        await emit(outcome.Final);
    }

    // A client answering a question whose option is the same word (e.g. a license type «Оператор») is not asking for a human.
    private static bool IsHumanRequest(TurnInput input) =>
        HumanRequest.IsMatch(input.Text) &&
        !(input.State.CurrentPick is { Status: "need", Need: { } need } &&
          need.ToJsonString().Contains(input.Text.Trim().TrimEnd('.', '!', '?'), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// «нужен оператор», «позовите менеджера»: the handoff tool with reason human_requested, without the model — no catalog
    /// search, no chance to take the word for a product. The summary is built from the dialog state and history.
    /// </summary>
    private async Task HandOffToHumanAsync(TurnInput input, TurnOutcome outcome, Func<TurnEvent, Task> emit, CancellationToken ct,
        CancellationToken requestAborted)
    {
        var state = input.State;
        logger.LogInformation("Turn {TurnId}: the client asks for a human, handing off without the model", input.TurnId);
        await emit(Status(ToolNames.Handoff)!);

        var args = new JsonObject
        {
            ["reason"] = HandoffReasons.HumanRequested,
            ["summary"] = HumanSummary(input),
        };
        var started = Stopwatch.GetTimestamp();
        var result = await tools.ExecuteAsync(ToolNames.Handoff, args, state, input.TurnId, ct);
        outcome.ToolCalls.Add(new ToolCallRow
        {
            ConversationId = input.ConversationId,
            TurnId = input.TurnId,
            Step = 0,
            CallId = "human_request",
            Tool = ToolNames.Handoff,
            Input = args.ToJsonString(DialogState.Json),
            Output = result.Output,
            Status = result.Status,
            DurationMs = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds,
            CreatedAt = DateTimeOffset.UtcNow,
        });

        var handoff = result.Handoff!;
        await RegisterHandoffAsync(handoff, state, outcome, emit);

        var text = $"Передал ваш вопрос менеджеру, номер обращения {handoff.TicketId}. Менеджер ответит здесь, в этом чате.";
        if (options.Value.ManagerHours.AfterHoursNote(DateTimeOffset.UtcNow) is { } afterHours)
        {
            text += "\n\n" + afterHours;
        }

        await StreamTextAsync(text, emit, requestAborted);
        outcome.Outcome = "handoff";
        outcome.Final = new MessageEvent(text, null, null);
        await emit(outcome.Final);
    }

    /// <summary>What the manager needs to pick the dialog up: the request, the last question, what was picked and quoted.</summary>
    internal static string HumanSummary(TurnInput input)
    {
        var state = input.State;
        var lines = new List<string> { $"Клиент просит живого человека: «{Cut(input.Text, 200)}»." };

        if (input.History.LastOrDefault(h => h.Role == "user") is { } question)
        {
            lines.Add($"Последний вопрос клиента до этого: «{Cut(question.Text, 300)}».");
        }

        if (state.Offers.Count > 0)
        {
            lines.Add("Подобрано: " + string.Join("; ", state.Offers.TakeLast(3).Select(o =>
                $"{o.Name ?? o.Key ?? o.OfferId.ToString()} — {o.Qty} шт., {o.Total:0.##} ₽")) + ".");
        }
        else if (state.Products.Count > 0)
        {
            lines.Add("Смотрел: " + string.Join("; ", state.Products.Take(3).Select(p => p.Name)) + ".");
        }

        if (state.Quotes.LastOrDefault() is { } quote)
        {
            lines.Add($"КП № {quote.Number ?? quote.QuoteId}" + (quote.Total is { } t ? $" на {t:0.##} ₽." : "."));
        }

        return string.Join(" ", lines);

        static string Cut(string text, int max)
        {
            var t = text.Trim();
            return t.Length <= max ? t : t[..max] + "…";
        }
    }

    /// <summary>
    /// Hard rule «нет цен вне фида»: amounts in the answer must be among the numbers of tool answers / client messages.
    /// Otherwise one regeneration without them; if it still has unknown amounts, they are cut out of the text.
    /// </summary>
    private async Task<string> CheckPricesAsync(IChatClient chat, List<ChatMessage> messages, string text, DialogState state,
        TurnOutcome outcome, CancellationToken ct)
    {
        var allowed = state.AllowedAmounts();
        var unknown = PriceGuard.Unknown(text, allowed);
        if (unknown.Count == 0)
        {
            return text;
        }

        logger.LogWarning("Price check failed: {Amounts} not in tool answers, regenerating",
            string.Join("; ", unknown.Select(u => u.Text)));
        outcome.PriceCheck = "regenerated";

        messages.Add(new ChatMessage(ChatRole.Assistant, text));
        messages.Add(new ChatMessage(ServiceRole,
            string.Format(RegenerateInstruction, string.Join(", ", unknown.Select(u => u.Text)))));
        var response = await chat.GetResponseAsync(messages, ChatOptions(toolsAllowed: false), ct);
        outcome.Add(usageCalculator.From(response));

        var retry = response.Text.Trim();
        if (retry.Length == 0)
        {
            outcome.PriceCheck = "stripped";
            return PriceGuard.Strip(text, unknown);
        }

        var stillUnknown = PriceGuard.Unknown(retry, allowed);
        if (stillUnknown.Count == 0)
        {
            return retry;
        }

        logger.LogWarning("Price check failed again: {Amounts}, stripping", string.Join("; ", stillUnknown.Select(u => u.Text)));
        outcome.PriceCheck = "stripped";
        return PriceGuard.Strip(retry, stillUnknown);
    }

    private ChatRole ServiceRole => options.Value.ServiceMessagesAsSystem ? ChatRole.System : ChatRole.User;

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

    // Client messages lose the trusted markers; manager answers (gateway role manager) are marked by the agent.
    private static ChatMessage ToChatMessage(HistoryItem item) => item.Role switch
    {
        "assistant" => new ChatMessage(ChatRole.Assistant, item.Text),
        ManagerRole => new ChatMessage(ChatRole.Assistant, ManagerPrefix + item.Text),
        _ => new ChatMessage(ChatRole.User, ClientText.Sanitize(item.Text)),
    };

    private static string AddNote(string output, string note)
    {
        if (TryParse(output) is JsonObject obj)
        {
            obj["note"] = note;
            return obj.ToJsonString(DialogState.Json);
        }

        return output;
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

    // Requisites asked in this turn (request_details / create_quote without a customer), else the params of a need.
    private static Form? ReplyForm(JsonNode? lastPick, Form? requested, JsonObject? quote, TurnOutcome outcome)
    {
        if (outcome.Handoffs.Count > 0 || quote is not null)
        {
            return null;
        }

        return requested ?? (lastPick is JsonObject pick && DialogState.Str(pick["status"]) == "need" ? ReplyForms.FromNeed(pick["need"]) : null);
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
