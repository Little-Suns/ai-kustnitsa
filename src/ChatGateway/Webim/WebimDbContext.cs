using ChatGateway.Data;
using Microsoft.EntityFrameworkCore;

namespace ChatGateway.Webim;

// Webim chats bound to gateway conversations. Own context and migrations history table, so the adapter
// stays independent of GatewayDbContext migrations; same schema and database.
public sealed class WebimDbContext(DbContextOptions<WebimDbContext> options) : DbContext(options)
{
    public const string MigrationsHistoryTable = "__WebimMigrationsHistory";

    public DbSet<WebimChat> Chats => Set<WebimChat>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(GatewayDbContext.Schema);

        modelBuilder.Entity<WebimChat>(e =>
        {
            e.ToTable("webim_chats");
            e.HasKey(x => x.ChatId);
            e.Property(x => x.ChatId).HasColumnName("chat_id").ValueGeneratedNever();
            e.Property(x => x.ConversationId).HasColumnName("conversation_id");
            e.Property(x => x.VisitorId).HasColumnName("visitor_id").HasMaxLength(128);
            e.Property(x => x.VisitorFields).HasColumnName("visitor_fields").HasColumnType("jsonb");
            e.Property(x => x.Channel).HasColumnName("channel").HasColumnType("jsonb");
            e.Property(x => x.Status).HasColumnName("status").HasMaxLength(16).IsRequired();
            e.Property(x => x.LastEventId).HasColumnName("last_event_id");
            e.Property(x => x.Greeted).HasColumnName("greeted");
            e.Property(x => x.TicketId).HasColumnName("ticket_id").HasMaxLength(32);
            e.Property(x => x.RedirectPending).HasColumnName("redirect_pending");
            e.Property(x => x.Buttons).HasColumnName("buttons").HasColumnType("jsonb");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.Property(x => x.UpdatedAt).HasColumnName("updated_at");
            e.HasIndex(x => x.ConversationId).IsUnique();
            e.HasIndex(x => new { x.Status, x.UpdatedAt });
        });
    }
}

public static class WebimChatStatuses
{
    // On the bot: visitor messages are turns of the agent, answers go to Webim.
    public const string Active = "active";

    // Handed over to Webim operators (redirect_chat); Webim stops sending messages to the bot.
    public const string Redirected = "redirected";

    public const string Closed = "closed";
}

public sealed class WebimChat
{
    public long ChatId { get; set; }

    public Guid ConversationId { get; set; }

    public string? VisitorId { get; set; }

    // visitor.fields and visitor.channel as Webim sent them (jsonb).
    public string? VisitorFields { get; set; }

    public string? Channel { get; set; }

    public required string Status { get; set; }

    // Relay cursor: the last conversation event already delivered to Webim.
    public long LastEventId { get; set; }

    public bool Greeted { get; set; }

    // Ticket of the last handoff; RedirectPending — redirect_chat after the final message of that turn.
    public string? TicketId { get; set; }

    public bool RedirectPending { get; set; }

    // Keyboard button id → text to send as the visitor message (jsonb object), the latest buttons only.
    public string? Buttons { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}
