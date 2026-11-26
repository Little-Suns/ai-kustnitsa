namespace Catalog.Quotes;

// A priced position of the quote. Vat is null for VAT-exempt positions ("без НДС").
public sealed record QuoteLine(long OfferId, string Name, int Qty, decimal Price, decimal Sum, decimal? Vat);

public sealed record QuoteTotals(IReadOnlyList<QuoteLine> Lines, decimal Total, decimal Vat, bool AllExempt);

// What the calculator needs from an offer row.
public sealed record QuoteOffer(long Id, string Name, decimal Price, bool InRuRegistry);

// Pure money math of the quote. Feed prices are final (VAT included) and are never recalculated:
// Sum = Price × Qty; "в т.ч. НДС" = Sum × rate / (100 + rate), rounded to kopecks per line; totals are sums of lines.
public static class QuoteCalculator
{
    // The exemption covers the software license only. Registry positions that are technical support, services or say
    // "с НДС" in the name are taxed (e.g. offer 503172 «… (обновления и техническая поддержка, с НДС) …»).
    // Lower-case substrings of the offer name; QuoteOptions.VatNotExemptMarkers overrides them.
    public static readonly IReadOnlyList<string> DefaultNotExemptMarkers = ["с ндс", "техподдерж", "поддержк", "услуг"];

    public static QuoteTotals Calculate(IReadOnlyList<(QuoteOffer Offer, int Qty)> items, decimal vatRate, bool ruRegistryExempt,
        IReadOnlyList<string>? notExemptMarkers = null)
    {
        var markers = notExemptMarkers ?? DefaultNotExemptMarkers;
        var lines = items.Select(i =>
        {
            var sum = i.Offer.Price * i.Qty;
            decimal? vat = ruRegistryExempt && IsVatExempt(i.Offer, markers)
                ? null
                : Math.Round(sum * vatRate / (100m + vatRate), 2, MidpointRounding.AwayFromZero);
            return new QuoteLine(i.Offer.Id, i.Offer.Name, i.Qty, i.Offer.Price, sum, vat);
        }).ToList();

        return new QuoteTotals(lines, lines.Sum(l => l.Sum), lines.Sum(l => l.Vat ?? 0m), lines.All(l => l.Vat is null));
    }

    public static bool IsVatExempt(QuoteOffer offer, IReadOnlyList<string> notExemptMarkers)
    {
        if (!offer.InRuRegistry)
        {
            return false;
        }

        var name = offer.Name.ToLowerInvariant().Replace('ё', 'е');
        return !notExemptMarkers.Any(m => m.Length > 0 && name.Contains(m, StringComparison.Ordinal));
    }
}
