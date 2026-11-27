using System.Globalization;
using System.Text.Json;
using Catalog.Data;
using Catalog.Tools;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;
using QuestPDF.Fluent;

namespace Catalog.Quotes;

public sealed record QuoteItemInput(long OfferId, int Qty);

// IdempotencyKey: a repeated request with the same key returns the quote created by the first one.
public sealed record QuoteInput(IReadOnlyList<QuoteItemInput> Items, string CustomerName, string Payment, string? IdempotencyKey = null,
    string? Inn = null, string? Kpp = null);

// Why one requested position cannot go into the quote; Index is the position in the request.
public sealed record QuoteItemError(int Index, long? OfferId, string Reason);

public abstract record QuoteResult;

public sealed record QuoteCreated(Quote Quote, QuoteTotals Totals) : QuoteResult;

public sealed record QuoteRejected(string Error, IReadOnlyList<QuoteItemError> Items) : QuoteResult;

// create_quote: positions from catalog.offers only (price > 0, available=false too — a manager confirms delivery; qty within the node band of a per-node
// position), prices as in the feed, PDF rendered once and stored with the quote. Idempotent by IdempotencyKey.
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
        if (input.IdempotencyKey is { } key && await FindByKeyAsync(key, ct) is { } existing)
        {
            return existing;
        }

        var o = options.Value;

        // The same offer twice is one line with the quantities added up.
        var merged = input.Items
            .Select((item, index) => (item, index))
            .GroupBy(x => x.item.OfferId)
            .Select(g => (OfferId: g.Key, Qty: g.Sum(x => x.item.Qty), FirstIndex: g.Min(x => x.index)))
            .ToList();
        var ids = merged.Select(m => m.OfferId).ToList();
        var offers = await db.Offers.AsNoTracking()
            .Where(x => ids.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, ct);

        var errors = new List<QuoteItemError>();
        for (var i = 0; i < input.Items.Count; i++)
        {
            var item = input.Items[i];
            var reason = offers.GetValueOrDefault(item.OfferId) switch
            {
                null => $"Позиция {item.OfferId} не найдена в каталоге",
                { Price: <= 0 } x => $"У позиции {x.Id} «{x.Name}» нет цены — уточнит менеджер",
                _ => null,
            };
            if (reason is not null)
            {
                errors.Add(new QuoteItemError(i, item.OfferId, reason));
            }
        }

        // A node band ("К-во узлов" 10…14) is priced per node: qty is the node count and must be inside the band,
        // otherwise the quote would say 690,30 for a position sold from 10 nodes.
        foreach (var (offerId, qty, firstIndex) in merged)
        {
            if (offers.GetValueOrDefault(offerId) is { } x && errors.All(e => e.OfferId != offerId)
                && OfferDims.NodesBand(ToolEndpoints.ToGroupOffer(x)) is { IsBand: true } band && !band.Contains(qty))
            {
                errors.Add(new QuoteItemError(firstIndex, offerId,
                    $"Позиция {x.Id} «{x.Name}» продаётся за узел, от {band.Min} до {band.Max} узлов: qty — число узлов (сейчас {qty}); " +
                    "для другого числа узлов подберите позицию через pick_offer"));
            }
        }

        if (errors.Count > 0)
        {
            return new QuoteRejected("В КП можно включить только позиции с ценой", errors.OrderBy(e => e.Index).ToList());
        }

        var totals = QuoteCalculator.Calculate(
            merged.Select(m =>
            {
                var x = offers[m.OfferId];
                return (new QuoteOffer(x.Id, x.Name, x.Price, x.InRuRegistry), m.Qty);
            }).ToList(),
            o.VatRate,
            o.RuRegistryVatExempt,
            o.NotExemptMarkers());

        var now = time.GetUtcNow();
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, ZoneOf(o.TimeZone)).DateTime);
        var seq = await NextNumberAsync(ct);
        var number = $"{o.NumberPrefix}-{today:yyyyMMdd}-{seq.ToString("D4", CultureInfo.InvariantCulture)}";
        var validUntil = today.AddDays(o.ValidDays);

        var outOfStock = merged.Any(m => !offers[m.OfferId].Available);
        var pdf = Render(new QuoteDocumentModel(number, today, validUntil, input.CustomerName, PaymentText(input.Payment), totals,
            outOfStock, Requisites.Line(input.Inn, input.Kpp)), o);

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
            IdempotencyKey = input.IdempotencyKey,
        };
        db.Quotes.Add(quote);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (input.IdempotencyKey is { } raced
                                           && ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // A concurrent retry with the same key won: its quote is the answer (this one's number is skipped).
            db.Entry(quote).State = EntityState.Detached;
            return await FindByKeyAsync(raced, ct) ?? throw new InvalidOperationException("Quote vanished after a unique violation", ex);
        }

        return new QuoteCreated(quote, totals);
    }

    private async Task<QuoteCreated?> FindByKeyAsync(string key, CancellationToken ct)
    {
        var quote = await db.Quotes.AsNoTracking().FirstOrDefaultAsync(q => q.IdempotencyKey == key, ct);
        if (quote is null)
        {
            return null;
        }

        var lines = JsonSerializer.Deserialize<List<QuoteLine>>(quote.Items, ItemsJson) ?? [];
        return new QuoteCreated(quote, new QuoteTotals(lines, quote.Total, quote.Vat, lines.All(l => l.Vat is null)));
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
