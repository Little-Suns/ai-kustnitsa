using System.Globalization;
using System.Text.Json;
using Catalog.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using QuestPDF.Fluent;

namespace Catalog.Quotes;

public sealed record QuoteItemInput(long OfferId, int Qty);

public sealed record QuoteInput(IReadOnlyList<QuoteItemInput> Items, string CustomerName, string Payment);

// Why one requested position cannot go into the quote; Index is the position in the request.
public sealed record QuoteItemError(int Index, long? OfferId, string Reason);

public abstract record QuoteResult;

public sealed record QuoteCreated(Quote Quote, QuoteTotals Totals) : QuoteResult;

public sealed record QuoteRejected(string Error, IReadOnlyList<QuoteItemError> Items) : QuoteResult;

// create_quote: positions from catalog.offers only (available, price > 0), prices as in the feed,
// PDF rendered once and stored with the quote.
public sealed class QuoteService(CatalogDbContext db, IOptions<QuoteOptions> options, TimeProvider time)
{
    public const string Prepay = "prepay";
    public const string Postpay = "postpay";

    private static readonly JsonSerializerOptions ItemsJson = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string PaymentText(string payment) => payment == Postpay ? "Постоплата" : "Предоплата";

    public async Task<QuoteResult> CreateAsync(QuoteInput input, CancellationToken ct)
    {
        var o = options.Value;

        // The same offer twice is one line with the quantities added up.
        var merged = input.Items
            .GroupBy(i => i.OfferId)
            .Select(g => (OfferId: g.Key, Qty: g.Sum(i => i.Qty)))
            .ToList();
        var ids = merged.Select(m => m.OfferId).ToList();
        var offers = await db.Offers.AsNoTracking()
            .Where(x => ids.Contains(x.Id))
            .Select(x => new { x.Id, x.Name, x.Price, x.Available, x.InRuRegistry })
            .ToDictionaryAsync(x => x.Id, ct);

        var errors = new List<QuoteItemError>();
        for (var i = 0; i < input.Items.Count; i++)
        {
            var item = input.Items[i];
            var reason = offers.GetValueOrDefault(item.OfferId) switch
            {
                null => $"Позиция {item.OfferId} не найдена в каталоге",
                { Available: false } x => $"Позиция {x.Id} «{x.Name}» сейчас недоступна для заказа — уточнит менеджер",
                { Price: <= 0 } x => $"У позиции {x.Id} «{x.Name}» нет цены — уточнит менеджер",
                _ => null,
            };
            if (reason is not null)
            {
                errors.Add(new QuoteItemError(i, item.OfferId, reason));
            }
        }

        if (errors.Count > 0)
        {
            return new QuoteRejected("В КП можно включить только доступные позиции с ценой", errors);
        }

        var totals = QuoteCalculator.Calculate(
            merged.Select(m =>
            {
                var x = offers[m.OfferId];
                return (new QuoteOffer(x.Id, x.Name, x.Price, x.InRuRegistry), m.Qty);
            }).ToList(),
            o.VatRate,
            o.RuRegistryVatExempt);

        var now = time.GetUtcNow();
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, ZoneOf(o.TimeZone)).DateTime);
        var seq = await NextNumberAsync(ct);
        var number = $"{o.NumberPrefix}-{today:yyyyMMdd}-{seq.ToString("D4", CultureInfo.InvariantCulture)}";
        var validUntil = today.AddDays(o.ValidDays);

        var pdf = Render(new QuoteDocumentModel(number, today, validUntil, input.CustomerName, PaymentText(input.Payment), totals), o);

        var quote = new Quote
        {
            Id = Guid.NewGuid(),
            Number = number,
            CreatedAt = now,
            ValidUntil = validUntil,
            CustomerName = input.CustomerName,
            Payment = input.Payment,
            Items = JsonSerializer.Serialize(totals.Lines, ItemsJson),
            Total = totals.Total,
            Vat = totals.Vat,
            Pdf = pdf,
        };
        db.Quotes.Add(quote);
        await db.SaveChangesAsync(ct);
        return new QuoteCreated(quote, totals);
    }

    public async Task<(string Number, byte[] Pdf)?> GetPdfAsync(Guid id, CancellationToken ct)
    {
        var row = await db.Quotes.AsNoTracking().Where(q => q.Id == id).Select(q => new { q.Number, q.Pdf }).FirstOrDefaultAsync(ct);
        return row is null ? null : (row.Number, row.Pdf);
    }

    public static byte[] Render(QuoteDocumentModel model, QuoteOptions options)
    {
        QuoteFonts.EnsureInitialized();
        return new QuoteDocument(model, options).GeneratePdf();
    }

    private async Task<long> NextNumberAsync(CancellationToken ct) =>
        await db.Database
            .SqlQueryRaw<long>($"SELECT nextval('{CatalogDbContext.Schema}.{QuoteConfiguration.NumberSequence}') AS \"Value\"")
            .SingleAsync(ct);

    // Moscow has no DST; the fixed offset covers images without tzdata.
    private static TimeZoneInfo ZoneOf(string id) =>
        TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone)
            ? zone
            : TimeZoneInfo.CreateCustomTimeZone(id, TimeSpan.FromHours(3), id, id);
}
