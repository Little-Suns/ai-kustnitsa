using System.Text.Json;
using ChatGateway.Data;
using Microsoft.EntityFrameworkCore;

namespace ChatGateway.Conversations;

// Appends events to the conversation log and wakes up SSE subscribers.
// Event ids are allocated by incrementing conversations.last_event_id inside the same transaction:
// the row lock serializes writers, so ids are gap-free and committed in id order.
public sealed class EventStore(GatewayDbContext db, ConversationNotifier notifier, TimeProvider time)
{
    public async Task<long> AppendAsync<T>(
        Guid conversationId, string type, T data, ChatMessage? message = null, CancellationToken ct = default)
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
                db.Messages.Add(message);
            }

            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return id;
        });

        db.ChangeTracker.Clear();
        notifier.Publish(conversationId);
        return eventId;
    }

    public Task<long> AppendMessageAsync(ChatMessage message, CancellationToken ct = default) =>
        AppendAsync(message.ConversationId, ChatEventTypes.Message, ToDto(message), message, ct);

    public static MessageDto ToDto(ChatMessage m) => new(
        m.Id,
        m.TurnId,
        m.Role,
        m.Text,
        Deserialize<ChatButton>(m.Buttons),
        Deserialize<ChatAttachment>(m.Attachments),
        m.CreatedAt);

    public static string? SerializeList<T>(IReadOnlyList<T>? items) =>
        items is { Count: > 0 } ? JsonSerializer.Serialize(items, ChatJson.Options) : null;

    private static IReadOnlyList<T> Deserialize<T>(string? json) =>
        json is null ? [] : JsonSerializer.Deserialize<List<T>>(json, ChatJson.Options) ?? [];
}
