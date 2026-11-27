using System.Text.Json;
using ChatGateway.Conversations;
using ChatGateway.Data;
using ChatGateway.Manager;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ChatGateway.Webim;

// Gateway → Webim. One loop per active chat reads the conversation event log like an SSE subscriber (cursor in
// webim_chats.last_event_id) and delivers what a Webim chat can show: final assistant and manager messages and errors.
// status and text-delta are skipped — Webim has no streaming. Handoff → redirect_chat after the final message of the turn.
// A loop stops after RelayIdleMinutes of silence; the next webhook of the chat starts it again.
public sealed class WebimRelay(
    IServiceScopeFactory scopes,
    ConversationNotifier notifier,
    IOptions<WebimOptions> options,
    TimeProvider time,
    ILogger<WebimRelay> logger) : IHostedService
{
    private const int BatchSize = 100;
    private const int MaxStoredButtons = 50;
    private const int MaxFormButtons = 8;

    private readonly Lock _gate = new();
    private readonly Dictionary<long, Task> _loops = new();
    private readonly CancellationTokenSource _stopping = new();

    public void Ensure(long chatId, Guid conversationId)
    {
        if (!options.Value.Enabled || _stopping.IsCancellationRequested)
        {
            return;
        }

        lock (_gate)
        {
            if (_loops.ContainsKey(chatId))
            {
                return;
            }

            _loops[chatId] = Task.Run(() => RunAsync(chatId, conversationId));
        }
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (!options.Value.Enabled)
        {
            return;
        }

        // Resume chats that were in the middle of something when the gateway restarted.
        var since = time.GetUtcNow().AddMinutes(-options.Value.RelayIdleMinutes);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<WebimDbContext>();
            var active = await db.Chats.AsNoTracking()
                .Where(c => c.Status == WebimChatStatuses.Active && c.UpdatedAt > since)
                .Select(c => new { c.ChatId, c.ConversationId })
                .ToListAsync(cancellationToken);
            foreach (var chat in active)
            {
                Ensure(chat.ChatId, chat.ConversationId);
            }
        }
        catch (Exception ex)
        {
            // Database not reachable yet: webhooks will start the loops.
            logger.LogWarning(ex, "Webim relay: could not resume active chats");
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await _stopping.CancelAsync();
        Task[] running;
        lock (_gate)
        {
            running = _loops.Values.ToArray();
        }

        await Task.WhenAll(running).WaitAsync(cancellationToken).ContinueWith(_ => { }, TaskScheduler.Default);
    }

    private async Task RunAsync(long chatId, Guid conversationId)
    {
        var stopping = _stopping.Token;
        var crashed = false;
        try
        {
            await LoopAsync(chatId, conversationId, stopping);
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            crashed = true;
            logger.LogError(ex, "Webim relay for chat {ChatId} crashed", chatId);
        }
        finally
        {
            lock (_gate)
            {
                _loops.Remove(chatId);
            }
        }

        // An event committed while the loop was quitting (its Ensure saw the old loop) must not wait for the next webhook.
        if (!crashed && !stopping.IsCancellationRequested && await HasUndeliveredAsync(chatId, conversationId))
        {
            Ensure(chatId, conversationId);
        }
    }

    private async Task LoopAsync(long chatId, Guid conversationId, CancellationToken stopping)
    {
        var settings = options.Value;
        var idleSince = time.GetUtcNow();
        using var subscription = notifier.Subscribe(conversationId);
        while (!stopping.IsCancellationRequested)
        {
            // Take the signal before reading so an event committed in between wakes us up.
            var signal = subscription.NextAsync();
            int delivered;
            await using (var scope = scopes.CreateAsyncScope())
            {
                var webim = scope.ServiceProvider.GetRequiredService<WebimDbContext>();
                var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
                var client = scope.ServiceProvider.GetRequiredService<WebimClient>();

                var chat = await webim.Chats.SingleAsync(c => c.ChatId == chatId, stopping);
                if (chat.Status != WebimChatStatuses.Active)
                {
                    return;
                }

                if (!chat.Greeted)
                {
                    if (!string.IsNullOrWhiteSpace(settings.Greeting))
                    {
                        await client.SendTextAsync(chatId, settings.Greeting, stopping);
                    }

                    chat.Greeted = true;
                    await webim.SaveChangesAsync(stopping);
                }

                var batch = await db.Events.AsNoTracking()
                    .Where(e => e.ConversationId == conversationId && e.Id > chat.LastEventId)
                    .OrderBy(e => e.Id)
                    .Take(BatchSize)
                    .ToListAsync(stopping);
                delivered = batch.Count;

                foreach (var ev in batch)
                {
                    await DeliverAsync(chat, ev, client, stopping);
                    chat.LastEventId = ev.Id;
                    chat.UpdatedAt = time.GetUtcNow();
                    await webim.SaveChangesAsync(stopping);
                    if (chat.Status != WebimChatStatuses.Active)
                    {
                        return;
                    }
                }

                if (await TicketClosedAsync(chat, db, stopping))
                {
                    await client.CloseAsync(chatId, stopping);
                    chat.Status = WebimChatStatuses.Closed;
                    chat.UpdatedAt = time.GetUtcNow();
                    await webim.SaveChangesAsync(stopping);
                    logger.LogInformation("Webim chat {ChatId} closed: ticket {TicketId} is closed", chatId, chat.TicketId);
                    return;
                }
            }

            if (delivered > 0)
            {
                idleSince = time.GetUtcNow();
                if (delivered == BatchSize)
                {
                    continue;
                }
            }
            else if (time.GetUtcNow() - idleSince > TimeSpan.FromMinutes(settings.RelayIdleMinutes))
            {
                return;
            }

            await Task.WhenAny(signal, Task.Delay(TimeSpan.FromSeconds(settings.RelayHeartbeatSeconds), stopping));
        }
    }

    // Without redirect the chat stays on the bot while our manager has it; the manager closing the ticket closes the chat.
    // A close without text writes no event — the heartbeat re-check catches it.
    private async Task<bool> TicketClosedAsync(WebimChat chat, GatewayDbContext db, CancellationToken ct)
    {
        if (options.Value.RedirectOnHandoff || chat.TicketId is null)
        {
            return false;
        }

        var status = await db.Tickets.AsNoTracking()
            .Where(t => t.Id == chat.TicketId).Select(t => t.Status).SingleOrDefaultAsync(ct);
        return status == TicketStatuses.Closed;
    }

    private async Task DeliverAsync(WebimChat chat, ConversationEvent ev, WebimClient client, CancellationToken ct)
    {
        switch (ev.Type)
        {
            case ChatEventTypes.Message:
                var message = JsonSerializer.Deserialize<MessageDto>(ev.Data, ChatJson.Options)!;
                if (message.Role == ChatRoles.Assistant)
                {
                    await SendAssistantAsync(chat, message, client, ct);
                    await RedirectIfPendingAsync(chat, client, ct);
                }
                else if (message.Role == ChatRoles.Manager)
                {
                    await client.SendTextAsync(chat.ChatId, message.Text, ct);
                }

                break;

            case ChatEventTypes.Error:
                var error = JsonSerializer.Deserialize<ErrorEventData>(ev.Data, ChatJson.Options)!;
                await client.SendTextAsync(chat.ChatId, error.Message, ct);
                await RedirectIfPendingAsync(chat, client, ct);
                break;

            case ChatEventTypes.Handoff:
                var handoff = JsonSerializer.Deserialize<HandoffEventData>(ev.Data, ChatJson.Options)!;
                chat.TicketId = handoff.TicketId;
                // The agent's "passed to a manager, ticket …" message comes next in the turn: redirect after it,
                // a redirected chat no longer accepts bot messages.
                chat.RedirectPending = options.Value.RedirectOnHandoff;
                break;

            default:
                // status, text-delta: Webim shows only whole messages.
                break;
        }
    }

    private async Task SendAssistantAsync(WebimChat chat, MessageDto message, WebimClient client, CancellationToken ct)
    {
        // Webim keyboards have no link buttons: links go into the text.
        var text = message.Text;
        foreach (var link in message.Buttons.Where(b => b.Type == "link" && !string.IsNullOrWhiteSpace(b.Url)))
        {
            text += $"\n{link.Label}: {link.Url}";
        }

        // Webim has no forms (T-544): the fields go into the text, the first choice into the keyboard.
        if (message.Form is { } form)
        {
            text += "\n\n" + FormText(form);
        }

        if (!string.IsNullOrWhiteSpace(text))
        {
            await client.SendTextAsync(chat.ChatId, text.Trim(), ct);
        }

        foreach (var attachment in message.Attachments)
        {
            var url = AbsoluteUrl(attachment.Url);
            if (url is null)
            {
                logger.LogWarning("Webim chat {ChatId}: attachment {Url} is relative and Webim:PublicBaseUrl is not set",
                    chat.ChatId, attachment.Url);
                continue;
            }

            var file = new WebimFile(url, attachment.Name, attachment.ContentType ?? MediaType(attachment.Name));
            var sent = await client.SendMessageAsync(chat.ChatId, new WebimOutgoingMessage(WebimMessageKinds.FileOperator, Data: file), ct);
            if (!sent.Ok && sent.Error != "chat-not-found")
            {
                // Webim refused the file (type, size, unreachable url): the visitor still gets the link.
                await client.SendTextAsync(chat.ChatId, $"{attachment.Name}: {url}", ct);
            }
        }

        var replies = message.Buttons.Where(b => b.Type == "reply").ToList();
        if (replies.Count == 0 && message.Form is { } choices)
        {
            replies = FormReplies(choices);
        }
        if (replies.Count > 0)
        {
            // Button ids: up to 24 of [A-Za-z0-9_-]; the pressed id comes back in keyboard_response.
            var buttons = replies.Select(b => (Id: Guid.NewGuid().ToString("N")[..24], Button: b)).ToList();
            await client.SendMessageAsync(chat.ChatId, new WebimOutgoingMessage(WebimMessageKinds.Keyboard,
                Buttons: buttons.Select(b => (IReadOnlyList<WebimButton>)[new WebimButton(b.Id, b.Button.Label)]).ToList()), ct);

            var map = chat.Buttons is null ? new Dictionary<string, string>() : JsonSerializer.Deserialize<Dictionary<string, string>>(chat.Buttons)!;
            foreach (var (id, button) in buttons)
            {
                map[id] = string.IsNullOrWhiteSpace(button.Value) ? button.Label : button.Value;
            }

            chat.Buttons = JsonSerializer.Serialize(map.TakeLast(MaxStoredButtons).ToDictionary());
        }
    }

    private static string FormText(ChatForm form) => string.Join("\n", form.Fields.Select(f =>
        f.Options is { Count: > 0 } options
            ? $"— {f.Label}: {string.Join(" / ", options.Select(o => o.Label))}"
            : $"— {f.Label}" + (string.IsNullOrWhiteSpace(f.Placeholder) ? "" : $" ({f.Placeholder})")));

    private static List<ChatButton> FormReplies(ChatForm form) =>
        form.Fields.FirstOrDefault(f => f.Options is { Count: > 0 }) is { Options.Count: <= MaxFormButtons } field
            ? field.Options!.Select(o => new ChatButton("reply", o.Label, $"{field.Label}: {o.Label}")).ToList()
            : [];

    private async Task RedirectIfPendingAsync(WebimChat chat, WebimClient client, CancellationToken ct)
    {
        if (!chat.RedirectPending)
        {
            return;
        }

        chat.RedirectPending = false;
        var department = options.Value.DepartmentKey;
        var result = await client.RedirectAsync(chat.ChatId, department, ct);
        if (!result.Ok && !string.IsNullOrWhiteSpace(department) && result.Error != "chat-not-found")
        {
            // Unknown or offline department: the general queue is better than staying with the bot.
            logger.LogWarning("Webim chat {ChatId}: redirect to {Department} failed ({Error}), using the general queue",
                chat.ChatId, department, result.Error);
            result = await client.RedirectAsync(chat.ChatId, null, ct);
        }

        if (result.Ok)
        {
            chat.Status = WebimChatStatuses.Redirected;
            logger.LogInformation("Webim chat {ChatId} redirected to {Target} (ticket {TicketId})",
                chat.ChatId, string.IsNullOrWhiteSpace(department) ? "the general queue" : department, chat.TicketId);
        }
    }

    private string? AbsoluteUrl(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var absolute) && absolute.Scheme is "http" or "https")
        {
            return url;
        }

        var baseUrl = options.Value.PublicBaseUrl;
        return string.IsNullOrWhiteSpace(baseUrl) ? null : baseUrl.TrimEnd('/') + "/" + url.TrimStart('/');
    }

    private static string MediaType(string name) =>
        name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) ? "application/pdf" : "application/octet-stream";

    private async Task<bool> HasUndeliveredAsync(long chatId, Guid conversationId)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var webim = scope.ServiceProvider.GetRequiredService<WebimDbContext>();
            var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
            var chat = await webim.Chats.AsNoTracking().SingleAsync(c => c.ChatId == chatId);
            if (chat.Status != WebimChatStatuses.Active)
            {
                return false;
            }

            return await db.Conversations.AsNoTracking().AnyAsync(c => c.Id == conversationId && c.LastEventId > chat.LastEventId);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Webim relay for chat {ChatId}: could not check for undelivered events", chatId);
            return false;
        }
    }
}
