using System.Text.Json;
using ChatGateway.Data;
using Microsoft.EntityFrameworkCore;

namespace ChatGateway.Conversations;

// Appends events to the conversation log and wakes up SSE subscribers.
// Event ids are allocated by incrementing conversations.last_event_id inside the same transaction:
// the row lock serializes writers, so ids are gap-free and committed in id order.
public sealed class EventStore(GatewayDbContext db, ConversationNotifier notifier, TimeProvider time)
{
    // inTransaction runs in the same transaction before the commit (ticket updates); throwing from it rolls the event back.
    public async Task<long> AppendAsync<T>(
        Guid conversationId,
        string type,
        T data,
        ChatMessage? message = null,
        CancellationToken ct = default,
        Func<GatewayDbContext, CancellationToken, Task>? inTransaction = null)
    {
        var json = JsonSerializer.Serialize(data, ChatJson.Options);
        var now = time.GetUtcNow();

        var strategy = db.Database.CreateExecutionStrategy();
        var eventId = await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ct);

            var ids = await db.Database.SqlQuery<long>($"""
                UPDATE gateway.conversations SET last_event_id = last_event_id + 1
                WHERE id = {conversationId}
                RETURNING last_event_id AS "Value"
                """).ToListAsync(ct);
            if (ids.Count == 0)
            {
                throw new InvalidOperationException($"Conversation {conversationId} not found");
            }

            var id = ids[0];
            db.Events.Add(new ConversationEvent
            {
                ConversationId = conversationId,
                Id = id,
                Type = type,
                Data = json,
                CreatedAt = now,
            });
            if (message is not null)
            {
                message.EventId = id;
                if (message.TurnEventId == 0)
                {
                    message.TurnEventId = id;
                }

                db.Messages.Add(message);
            }

            await db.SaveChangesAsync(ct);
            if (inTransaction is not null)
            {
                await inTransaction(db, ct);
            }

            await tx.CommitAsync(ct);
            return id;
        });

        db.ChangeTracker.Clear();
        notifier.Publish(conversationId);
        return eventId;
    }

    public Task<long> AppendMessageAsync(
        ChatMessage message, CancellationToken ct = default, Func<GatewayDbContext, CancellationToken, Task>? inTransaction = null) =>
        AppendAsync(message.ConversationId, ChatEventTypes.Message, ToDto(message), message, ct, inTransaction);

    public static MessageDto ToDto(ChatMessage m) => new(
        m.Id,
        m.TurnId,
        m.Role,
        m.Text,
        Deserialize<ChatButton>(m.Buttons),
        Deserialize<ChatAttachment>(m.Attachments),
        m.CreatedAt,
        m.Role == ChatRoles.Manager ? new MessageAuthor(ChatRoles.Manager, m.AuthorName) : null,
        m.Form is null ? null : JsonSerializer.Deserialize<ChatForm>(m.Form, ChatJson.Options));

    public static string? SerializeForm(ChatForm? form) =>
        form is { Fields.Count: > 0 } ? JsonSerializer.Serialize(form, ChatJson.Options) : null;

    public static string? SerializeList<T>(IReadOnlyList<T>? items) =>
        items is { Count: > 0 } ? JsonSerializer.Serialize(items, ChatJson.Options) : null;

    public static IReadOnlyList<T> Deserialize<T>(string? json) =>
        json is null ? [] : JsonSerializer.Deserialize<List<T>>(json, ChatJson.Options) ?? [];
}
