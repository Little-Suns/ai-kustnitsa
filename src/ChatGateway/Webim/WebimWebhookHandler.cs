using System.Text.Json;
using ChatGateway.Api;
using ChatGateway.Conversations;
using ChatGateway.Data;
using ChatGateway.Manager;
using Microsoft.EntityFrameworkCore;

namespace ChatGateway.Webim;

// Webim → gateway: new_chat binds a Webim chat to a new conversation, visitor messages become agent turns —
// the same path as POST /api/conversations/{id}/messages. Answers go back through WebimRelay.
public sealed class WebimWebhookHandler(
    GatewayDbContext db,
    WebimDbContext webim,
    EventStore events,
    TurnDispatcher turns,
    WebimRelay relay,
    TimeProvider time,
    ILogger<WebimWebhookHandler> logger)
{
    public const string TooManyMessagesText = "Пожалуйста, дождитесь ответа на предыдущие сообщения.";

    // false — the request is malformed (no chat id).
    public async Task<bool> HandleAsync(WebimWebhook hook, CancellationToken ct)
    {
        switch (hook.Event)
        {
            case WebimEvents.NewChat:
            {
                if ((hook.Chat?.Id ?? hook.ChatId) is not { } chatId)
                {
                    return false;
                }

                var chat = await OpenChatAsync(chatId, hook.Visitor, reassigned: true, ct);
                // Messages the visitor wrote before the chat reached the bot: one turn, like one long message.
                var pending = (hook.Messages ?? [])
                    .Select(m => (m.Id, Text: ToUserText(chat, m)))
                    .Where(m => m.Text is not null)
                    .ToList();
                if (pending.Count > 0)
                {
                    await AddTurnAsync(chat, pending[^1].Id, string.Join("\n", pending.Select(m => m.Text)), ct);
                }

                relay.Ensure(chat.ChatId, chat.ConversationId);
                return true;
            }

            case WebimEvents.NewMessage:
            {
                if ((hook.ChatId ?? hook.Chat?.Id) is not { } chatId || hook.Message is null)
                {
                    return false;
                }

                var chat = await OpenChatAsync(chatId, visitor: null, reassigned: false, ct);
                var text = ToUserText(chat, hook.Message);
                if (text is null)
                {
                    logger.LogDebug("Webim chat {ChatId}: skipping message of kind {Kind}", chatId, hook.Message.Kind);
                    return true;
                }

                await AddTurnAsync(chat, hook.Message.Id, text, ct);
                relay.Ensure(chat.ChatId, chat.ConversationId);
                return true;
            }

            default:
                // message_updated and future events: acknowledged, nothing to do.
                logger.LogDebug("Webim event {Event} ignored", hook.Event);
                return true;
        }
    }

    private async Task<WebimChat> OpenChatAsync(long chatId, WebimVisitor? visitor, bool reassigned, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var chat = await webim.Chats.SingleOrDefaultAsync(c => c.ChatId == chatId, ct);
        if (chat is null)
        {
            // A conversation like the widget's; its token is never handed out — the chat lives in Webim.
            var conversation = new Conversation
            {
                Id = Guid.CreateVersion7(),
                TokenHash = ConversationToken.Hash(ConversationToken.Generate()),
                CreatedAt = now,
            };
            db.Conversations.Add(conversation);
            await db.SaveChangesAsync(ct);

            chat = new WebimChat
            {
                ChatId = chatId,
                ConversationId = conversation.Id,
                Status = WebimChatStatuses.Active,
                CreatedAt = now,
                UpdatedAt = now,
            };
            ApplyVisitor(chat, visitor);
            webim.Chats.Add(chat);
            try
            {
                await webim.SaveChangesAsync(ct);
                logger.LogInformation("Webim chat {ChatId} bound to conversation {ConversationId} (visitor {VisitorId})",
                    chatId, conversation.Id, chat.VisitorId);
                return chat;
            }
            catch (DbUpdateException)
            {
                // The same new_chat delivered twice at once: the other request won, use its binding.
                webim.ChangeTracker.Clear();
                return await webim.Chats.SingleAsync(c => c.ChatId == chatId, ct);
            }
        }

        ApplyVisitor(chat, visitor);
        // new_message to a chat that is not on the bot (should not happen): the message is saved, the relay stays off.
        if (reassigned && chat.Status != WebimChatStatuses.Active)
        {
            // new_chat for a known chat: Webim gave it back to the bot (an operator returned it):
            // the dialog is the agent's again; what happened in between is not replayed.
            chat.Status = WebimChatStatuses.Active;
            chat.RedirectPending = false;
            chat.TicketId = null;
            chat.LastEventId = await db.Conversations.AsNoTracking()
                .Where(c => c.Id == chat.ConversationId).Select(c => c.LastEventId).SingleAsync(ct);
            await db.Tickets
                .Where(t => t.ConversationId == chat.ConversationId && TicketStatuses.Active.Contains(t.Status))
                .ExecuteUpdateAsync(u => u
                    .SetProperty(t => t.Status, TicketStatuses.ReturnedToAgent)
                    .SetProperty(t => t.UpdatedAt, now), ct);
            logger.LogInformation("Webim chat {ChatId} is back on the bot", chatId);
        }

        chat.UpdatedAt = now;
        await webim.SaveChangesAsync(ct);
        return chat;
    }

    private static void ApplyVisitor(WebimChat chat, WebimVisitor? visitor)
    {
        if (visitor is null)
        {
            return;
        }

        chat.VisitorId = visitor.Id ?? chat.VisitorId;
        chat.VisitorFields = Json(visitor.Fields) ?? chat.VisitorFields;
        chat.Channel = Json(visitor.Channel) ?? chat.Channel;
    }

    private static string? Json(JsonElement? element) =>
        element is { ValueKind: JsonValueKind.Object } e ? e.GetRawText() : null;

    // Text of the visitor message for the agent; null — not a visitor message (or a file still uploading).
    private static string? ToUserText(WebimChat chat, WebimIncomingMessage message)
    {
        var text = message.Kind switch
        {
            WebimMessageKinds.Visitor => message.Text,
            WebimMessageKinds.KeyboardResponse => ButtonText(chat, message.Data),
            WebimMessageKinds.FileVisitor => FileText(message.Data),
            _ => null,
        };
        text = text?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        return text.Length > ConversationEndpoints.MaxMessageLength ? text[..ConversationEndpoints.MaxMessageLength] : text;
    }

    // A pressed button sends the reply value of our button (as the widget does); unknown id — the button text.
    private static string? ButtonText(WebimChat chat, JsonElement? data)
    {
        if (data is not { ValueKind: JsonValueKind.Object } d || !d.TryGetProperty("button", out var button))
        {
            return null;
        }

        var id = button.TryGetProperty("id", out var idProp) ? idProp.GetString() : null;
        var map = chat.Buttons is null ? null : JsonSerializer.Deserialize<Dictionary<string, string>>(chat.Buttons);
        if (id is not null && map is not null && map.TryGetValue(id, out var value))
        {
            return value;
        }

        return button.TryGetProperty("text", out var text) ? text.GetString() : null;
    }

    private static string? FileText(JsonElement? data)
    {
        if (data is not { ValueKind: JsonValueKind.Object } d
            || !d.TryGetProperty("state", out var state) || state.GetString() != "ready")
        {
            return null;
        }

        var name = d.TryGetProperty("name", out var n) ? n.GetString() : null;
        var url = d.TryGetProperty("url", out var u) ? u.GetString() : null;
        return $"Отправил файл {name ?? "без имени"}: {url}";
    }

    private async Task AddTurnAsync(WebimChat chat, string? webimMessageId, string text, CancellationToken ct)
    {
        // Webim message ids are 32 hex digits: the same id is the same turn, a redelivered webhook adds nothing.
        var id = Guid.TryParseExact(webimMessageId, "N", out var parsed) ? parsed : Guid.CreateVersion7();
        if (await db.Messages.AsNoTracking().AnyAsync(m => m.Id == id, ct))
        {
            logger.LogInformation("Webim chat {ChatId}: message {MessageId} already received", chat.ChatId, webimMessageId);
            return;
        }

        // Webim needs 200 for every webhook, so a message over the turn limits is not refused: it is saved
        // and answered with an error the relay sends to the visitor instead of calling the agent.
        using var admission = turns.TryAdmit(chat.ConversationId, out var refusal);
        await events.AppendMessageAsync(new ChatMessage
        {
            Id = id,
            ConversationId = chat.ConversationId,
            TurnId = id,
            Role = ChatRoles.User,
            Text = text,
            CreatedAt = time.GetUtcNow(),
        }, ct);
        if (admission is not null)
        {
            admission.Start(id);
            return;
        }

        logger.LogWarning("Webim chat {ChatId}: message {MessageId} refused by the turn limits ({Refusal})",
            chat.ChatId, webimMessageId, refusal);
        await events.AppendAsync(chat.ConversationId, ChatEventTypes.Error, refusal == TurnRefusal.ConversationBusy
            ? new ErrorEventData(id, "too_many_messages", TooManyMessagesText)
            : new ErrorEventData(id, "overloaded", TurnRunner.AgentUnavailableMessage), ct: ct);
    }
}
