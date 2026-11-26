using Microsoft.EntityFrameworkCore;

namespace ChatGateway.Data;

public sealed class GatewayDbContext(DbContextOptions<GatewayDbContext> options) : DbContext(options)
{
    public const string Schema = "gateway";

    public DbSet<Conversation> Conversations => Set<Conversation>();
    public DbSet<ConversationEvent> Events => Set<ConversationEvent>();
    public DbSet<ChatMessage> Messages => Set<ChatMessage>();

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
            e.Property(x => x.TurnId).HasColumnName("turn_id");
            e.Property(x => x.Role).HasColumnName("role").HasMaxLength(16).IsRequired();
            e.Property(x => x.Text).HasColumnName("text").IsRequired();
            e.Property(x => x.Buttons).HasColumnName("buttons").HasColumnType("jsonb");
            e.Property(x => x.Attachments).HasColumnName("attachments").HasColumnType("jsonb");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.HasIndex(x => new { x.ConversationId, x.EventId }).IsUnique();
            e.HasOne<Conversation>().WithMany().HasForeignKey(x => x.ConversationId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}

public sealed class Conversation
{
    public Guid Id { get; set; }

    // SHA-256 of the conversation token; the token itself is never stored.
    public required byte[] TokenHash { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    // Per-conversation event counter: the id of the last appended event (SSE "id:").
    public long LastEventId { get; set; }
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

// Final user and assistant messages (history). Each one is also a "message" event with EventId.
public sealed class ChatMessage
{
    public Guid Id { get; set; }

    public Guid ConversationId { get; set; }

    public long EventId { get; set; }

    // For user messages TurnId == Id; assistant messages carry the TurnId of the user message they answer.
    public Guid TurnId { get; set; }

    public required string Role { get; set; }

    public required string Text { get; set; }

    public string? Buttons { get; set; }

    public string? Attachments { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
