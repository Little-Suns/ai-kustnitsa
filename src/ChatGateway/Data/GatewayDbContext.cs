using Microsoft.EntityFrameworkCore;

namespace ChatGateway.Data;

public sealed class GatewayDbContext(DbContextOptions<GatewayDbContext> options) : DbContext(options)
{
    public const string Schema = "gateway";

    public DbSet<Conversation> Conversations => Set<Conversation>();
    public DbSet<ConversationEvent> Events => Set<ConversationEvent>();
    public DbSet<ChatMessage> Messages => Set<ChatMessage>();
    public DbSet<Ticket> Tickets => Set<Ticket>();
    public DbSet<RevokedManagerSession> RevokedManagerSessions => Set<RevokedManagerSession>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);

        modelBuilder.Entity<Conversation>(e =>
        {
            e.ToTable("conversations");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TokenHash).HasColumnName("token_hash").IsRequired();
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.Property(x => x.LastEventId).HasColumnName("last_event_id");
            e.Property(x => x.EndedAt).HasColumnName("ended_at");
            e.Property(x => x.EndReason).HasColumnName("end_reason").HasMaxLength(16);
            e.HasIndex(x => x.EndedAt);
        });

        modelBuilder.Entity<ConversationEvent>(e =>
        {
            e.ToTable("events");
            e.HasKey(x => new { x.ConversationId, x.Id });
            e.Property(x => x.ConversationId).HasColumnName("conversation_id");
            e.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(x => x.Type).HasColumnName("type").HasMaxLength(32).IsRequired();
            // json, not jsonb: the payload is sent to SSE clients byte-for-byte as it was serialized.
            e.Property(x => x.Data).HasColumnName("data").HasColumnType("json").IsRequired();
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.HasOne<Conversation>().WithMany().HasForeignKey(x => x.ConversationId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ChatMessage>(e =>
        {
            e.ToTable("messages");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.ConversationId).HasColumnName("conversation_id");
            e.Property(x => x.EventId).HasColumnName("event_id");
            e.Property(x => x.TurnEventId).HasColumnName("turn_event_id");
            e.Property(x => x.TurnId).HasColumnName("turn_id");
            e.Property(x => x.Role).HasColumnName("role").HasMaxLength(16).IsRequired();
            e.Property(x => x.Text).HasColumnName("text").IsRequired();
            e.Property(x => x.Buttons).HasColumnName("buttons").HasColumnType("jsonb");
            e.Property(x => x.Attachments).HasColumnName("attachments").HasColumnType("jsonb");
            e.Property(x => x.Form).HasColumnName("form").HasColumnType("jsonb");
            e.Property(x => x.AuthorName).HasColumnName("author_name").HasMaxLength(128);
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.HasIndex(x => new { x.ConversationId, x.EventId }).IsUnique();
            e.HasIndex(x => new { x.ConversationId, x.TurnEventId, x.EventId });
            e.HasIndex(x => x.CreatedAt);
            e.HasOne<Conversation>().WithMany().HasForeignKey(x => x.ConversationId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Ticket>(e =>
        {
            e.ToTable("tickets");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id").HasMaxLength(32);
            e.Property(x => x.ConversationId).HasColumnName("conversation_id");
            e.Property(x => x.TurnId).HasColumnName("turn_id");
            e.Property(x => x.Reason).HasColumnName("reason").HasMaxLength(64).IsRequired();
            e.Property(x => x.Summary).HasColumnName("summary").IsRequired();
            e.Property(x => x.Slots).HasColumnName("slots").HasColumnType("jsonb");
            e.Property(x => x.Status).HasColumnName("status").HasMaxLength(32).IsRequired();
            e.Property(x => x.ManagerName).HasColumnName("manager_name").HasMaxLength(128);
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.Property(x => x.UpdatedAt).HasColumnName("updated_at");
            e.Property(x => x.TakenAt).HasColumnName("taken_at");
            e.Property(x => x.AnsweredAt).HasColumnName("answered_at");
            e.Property(x => x.ClosedAt).HasColumnName("closed_at");
            e.Property(x => x.LastClientMessageAt).HasColumnName("last_client_message_at");
            e.Property(x => x.LastManagerMessageAt).HasColumnName("last_manager_message_at");
            e.HasIndex(x => new { x.Status, x.CreatedAt });
            e.HasIndex(x => x.ConversationId);
            e.HasIndex(x => x.CreatedAt);
            e.HasOne<Conversation>().WithMany().HasForeignKey(x => x.ConversationId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<RevokedManagerSession>(e =>
        {
            e.ToTable("revoked_manager_sessions");
            e.HasKey(x => x.SessionId);
            e.Property(x => x.SessionId).HasColumnName("session_id").HasMaxLength(64);
            e.Property(x => x.ExpiresAt).HasColumnName("expires_at");
            e.HasIndex(x => x.ExpiresAt);
        });
    }
}

// A manager session ended by logout before its token expired (ManagerAuth). Kept until the token would expire anyway.
public sealed class RevokedManagerSession
{
    public required string SessionId { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }
}

public sealed class Conversation
{
    public Guid Id { get; set; }

    // SHA-256 of the conversation token; the token itself is never stored.
    public required byte[] TokenHash { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    // Per-conversation event counter: the id of the last appended event (SSE "id:").
    public long LastEventId { get; set; }

    // Set when the conversation is over (IdleConversations): a client message to it gets 409 conversation_ended and the
    // widget starts a new conversation. Never set for Webim conversations — Webim has its own chat lifecycle.
    public DateTimeOffset? EndedAt { get; set; }

    // Why it ended: ConversationEndReasons (only "idle" for now).
    public string? EndReason { get; set; }
}

// Append-only log of everything sent to the client over SSE. Replayed on reconnect (Last-Event-ID).
public sealed class ConversationEvent
{
    public Guid ConversationId { get; set; }

    // Sequential within the conversation: 1, 2, 3, ...
    public long Id { get; set; }

    public required string Type { get; set; }

    public required string Data { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

// Final user, assistant and manager messages (history). Each one is also a "message" event with EventId.
// History order is (TurnEventId, EventId): the order of turns, not of the event log (see TurnEventId).
public sealed class ChatMessage
{
    public Guid Id { get; set; }

    public Guid ConversationId { get; set; }

    public long EventId { get; set; }

    // Sort key of the turn: EventId of the message that opened it. User and manager messages open their own turn
    // (TurnEventId == EventId); an assistant message gets the EventId of the user message it answers. So an answer
    // stays right after its question even if the client wrote again while the answer was streaming.
    public long TurnEventId { get; set; }

    // For user messages TurnId == Id; assistant messages carry the TurnId of the user message they answer.
    public Guid TurnId { get; set; }

    public required string Role { get; set; }

    public required string Text { get; set; }

    public string? Buttons { get; set; }

    public string? Attachments { get; set; }

    // Form under an assistant message (ChatForm as jsonb), shown again when the history is reloaded.
    public string? Form { get; set; }

    // Manager messages: who answered (shown to the client as the signature).
    public string? AuthorName { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

// Manager queue: a dialog handed off by the agent (docs/manager-api.md). Id is the agent's number, H-0001.
// While the ticket is active (open / in_progress / answered) the agent does not answer in the conversation.
public sealed class Ticket
{
    public required string Id { get; set; }

    public Guid ConversationId { get; set; }

    // The turn in which the agent handed the dialog off.
    public Guid TurnId { get; set; }

    public required string Reason { get; set; }

    public required string Summary { get; set; }

    // Slots of the dialog at the moment of the handoff (JSON object).
    public string? Slots { get; set; }

    public required string Status { get; set; }

    public string? ManagerName { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public DateTimeOffset? TakenAt { get; set; }

    public DateTimeOffset? AnsweredAt { get; set; }

    public DateTimeOffset? ClosedAt { get; set; }

    public DateTimeOffset? LastClientMessageAt { get; set; }

    public DateTimeOffset? LastManagerMessageAt { get; set; }
}
