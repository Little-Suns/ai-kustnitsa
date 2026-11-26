using Microsoft.EntityFrameworkCore;

namespace Agent.Data;

public sealed class AgentDbContext(DbContextOptions<AgentDbContext> options) : DbContext(options)
{
    public const string Schema = "agent";

    public const string TicketNumberSequence = "ticket_number_seq";

    public DbSet<DialogRow> Dialogs => Set<DialogRow>();

    public DbSet<DialogMessageRow> Messages => Set<DialogMessageRow>();

    public DbSet<TurnRow> Turns => Set<TurnRow>();

    public DbSet<ToolCallRow> ToolCalls => Set<ToolCallRow>();

    public DbSet<HandoffRow> Handoffs => Set<HandoffRow>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);

        // Ticket numbers H-0001, H-0002, …: shared by all agent instances.
        modelBuilder.HasSequence<long>(TicketNumberSequence).StartsAt(1).IncrementsBy(1);

        modelBuilder.Entity<DialogRow>(e =>
        {
            e.ToTable("dialogs");
            e.HasKey(x => x.ConversationId);
            e.Property(x => x.ConversationId).HasColumnName("conversation_id");
            e.Property(x => x.State).HasColumnName("state").HasColumnType("jsonb");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.Property(x => x.UpdatedAt).HasColumnName("updated_at");
        });

        modelBuilder.Entity<DialogMessageRow>(e =>
        {
            e.ToTable("messages");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id").UseIdentityAlwaysColumn();
            e.Property(x => x.ConversationId).HasColumnName("conversation_id");
            e.Property(x => x.TurnId).HasColumnName("turn_id");
            e.Property(x => x.Role).HasColumnName("role").HasMaxLength(16);
            e.Property(x => x.Text).HasColumnName("text");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.HasIndex(x => new { x.ConversationId, x.Id });
        });

        modelBuilder.Entity<TurnRow>(e =>
        {
            e.ToTable("turns");
            e.HasKey(x => x.TurnId);
            e.Property(x => x.TurnId).HasColumnName("turn_id");
            e.Property(x => x.ConversationId).HasColumnName("conversation_id");
            e.Property(x => x.UserText).HasColumnName("user_text");
            e.Property(x => x.Outcome).HasColumnName("outcome").HasMaxLength(32);
            e.Property(x => x.FinalEvent).HasColumnName("final_event").HasColumnType("jsonb");
            e.Property(x => x.Steps).HasColumnName("steps");
            e.Property(x => x.ModelCalls).HasColumnName("model_calls");
            e.Property(x => x.InputTokens).HasColumnName("input_tokens");
            e.Property(x => x.OutputTokens).HasColumnName("output_tokens");
            e.Property(x => x.TotalTokens).HasColumnName("total_tokens");
            e.Property(x => x.Cost).HasColumnName("cost").HasPrecision(14, 6);
            e.Property(x => x.Model).HasColumnName("model");
            e.Property(x => x.PriceCheck).HasColumnName("price_check").HasMaxLength(32);
            e.Property(x => x.Sources).HasColumnName("sources").HasColumnType("jsonb");
            e.Property(x => x.Error).HasColumnName("error");
            e.Property(x => x.DurationMs).HasColumnName("duration_ms");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.HasIndex(x => x.ConversationId);
        });

        modelBuilder.Entity<ToolCallRow>(e =>
        {
            e.ToTable("tool_calls");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id").UseIdentityAlwaysColumn();
            e.Property(x => x.ConversationId).HasColumnName("conversation_id");
            e.Property(x => x.TurnId).HasColumnName("turn_id");
            e.Property(x => x.Step).HasColumnName("step");
            e.Property(x => x.CallId).HasColumnName("call_id");
            e.Property(x => x.Tool).HasColumnName("tool").HasMaxLength(64);
            e.Property(x => x.Input).HasColumnName("input").HasColumnType("jsonb");
            e.Property(x => x.Output).HasColumnName("output");
            e.Property(x => x.Status).HasColumnName("status").HasMaxLength(32);
            e.Property(x => x.DurationMs).HasColumnName("duration_ms");
            e.Property(x => x.InputTokens).HasColumnName("input_tokens");
            e.Property(x => x.OutputTokens).HasColumnName("output_tokens");
            e.Property(x => x.Cost).HasColumnName("cost").HasPrecision(14, 6);
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.HasIndex(x => x.TurnId);
            e.HasIndex(x => x.ConversationId);
        });

        modelBuilder.Entity<HandoffRow>(e =>
        {
            e.ToTable("handoffs");
            e.HasKey(x => x.TicketId);
            e.Property(x => x.TicketId).HasColumnName("ticket_id").HasMaxLength(32);
            e.Property(x => x.ConversationId).HasColumnName("conversation_id");
            e.Property(x => x.TurnId).HasColumnName("turn_id");
            e.Property(x => x.Reason).HasColumnName("reason").HasMaxLength(64);
            e.Property(x => x.Summary).HasColumnName("summary");
            e.Property(x => x.Slots).HasColumnName("slots").HasColumnType("jsonb");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.HasIndex(x => x.ConversationId);
        });
    }
}

/// <summary>Dialog state: slots, matched offers, known amounts (<see cref="Agent.Dialog.DialogState"/> as JSON).</summary>
public sealed class DialogRow
{
    public Guid ConversationId { get; set; }

    public string State { get; set; } = "{}";

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>Final messages of the dialog (user and assistant), the model's history on the next turns.</summary>
public sealed class DialogMessageRow
{
    public long Id { get; set; }

    public Guid ConversationId { get; set; }

    public Guid TurnId { get; set; }

    public string Role { get; set; } = "";

    public string Text { get; set; } = "";

    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>Journal: one row per turn with total usage and the final event (replayed on a repeated turnId).</summary>
public sealed class TurnRow
{
    public Guid TurnId { get; set; }

    public Guid ConversationId { get; set; }

    public string UserText { get; set; } = "";

    /// <summary>answered | handoff | error | timeout | in_progress.</summary>
    public string Outcome { get; set; } = "";

    public string? FinalEvent { get; set; }

    public int Steps { get; set; }

    public int ModelCalls { get; set; }

    public long InputTokens { get; set; }

    public long OutputTokens { get; set; }

    public long TotalTokens { get; set; }

    public decimal? Cost { get; set; }

    public string? Model { get; set; }

    /// <summary>ok | regenerated | stripped: result of the price post-check.</summary>
    public string? PriceCheck { get; set; }

    /// <summary>Urls of the cards and KB fragments the answer is based on: journal only, never shown to the client.</summary>
    public string? Sources { get; set; }

    public string? Error { get; set; }

    public long DurationMs { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>Journal: every tool call with input, output, duration and usage of the model round that requested it.</summary>
public sealed class ToolCallRow
{
    public long Id { get; set; }

    public Guid ConversationId { get; set; }

    public Guid TurnId { get; set; }

    public int Step { get; set; }

    public string CallId { get; set; } = "";

    public string Tool { get; set; } = "";

    public string Input { get; set; } = "{}";

    public string Output { get; set; } = "";

    /// <summary>ok | error | rejected | unavailable.</summary>
    public string Status { get; set; } = "";

    public long DurationMs { get; set; }

    public long InputTokens { get; set; }

    public long OutputTokens { get; set; }

    public decimal? Cost { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>Handoff to a manager as the agent saw it; the queue itself (status, manager replies) lives in the gateway.</summary>
public sealed class HandoffRow
{
    public string TicketId { get; set; } = "";

    public Guid ConversationId { get; set; }

    public Guid TurnId { get; set; }

    public string Reason { get; set; } = "";

    public string Summary { get; set; } = "";

    public string Slots { get; set; } = "{}";

    public DateTimeOffset CreatedAt { get; set; }
}
