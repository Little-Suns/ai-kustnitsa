using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Catalog.Quotes;

// A generated quote (КП): what was offered at which prices, plus the rendered PDF. Rows are never updated:
// the PDF is served as-is even after the feed prices change.
public sealed class Quote
{
    // Random id: it is the public link (/api/quotes/{id}.pdf), so it must not be guessable.
    public Guid Id { get; set; }

    // "КП-20261126-0001": date of issue + number from the catalog.quote_numbers sequence.
    public required string Number { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateOnly ValidUntil { get; set; }
    public required string CustomerName { get; set; }

    // prepay | postpay
    public required string Payment { get; set; }

    // QuoteLine[] as JSON: offer id, name, qty, price, sum, vat (null = без НДС).
    public required string Items { get; set; }
    public decimal Total { get; set; }
    public decimal Vat { get; set; }
    public required byte[] Pdf { get; set; }

    // Set by the caller (the agent: turn + positions): a retried create_quote returns this quote instead of a new one.
    public string? IdempotencyKey { get; set; }
}

public sealed class QuoteConfiguration : IEntityTypeConfiguration<Quote>
{
    public const string NumberSequence = "quote_numbers";

    public void Configure(EntityTypeBuilder<Quote> e)
    {
        e.ToTable("quotes");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        e.Property(x => x.Number).HasColumnName("number");
        e.Property(x => x.CreatedAt).HasColumnName("created_at");
        e.Property(x => x.ValidUntil).HasColumnName("valid_until");
        e.Property(x => x.CustomerName).HasColumnName("customer_name");
        e.Property(x => x.Payment).HasColumnName("payment");
        e.Property(x => x.Items).HasColumnName("items").HasColumnType("jsonb");
        e.Property(x => x.Total).HasColumnName("total").HasColumnType("numeric(16,2)");
        e.Property(x => x.Vat).HasColumnName("vat").HasColumnType("numeric(16,2)");
        e.Property(x => x.Pdf).HasColumnName("pdf");
        e.Property(x => x.IdempotencyKey).HasColumnName("idempotency_key");
        e.HasIndex(x => x.Number).IsUnique();
        e.HasIndex(x => x.IdempotencyKey).IsUnique().HasFilter("idempotency_key IS NOT NULL");
    }
}
