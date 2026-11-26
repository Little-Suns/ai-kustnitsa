namespace Catalog.Quotes;

// Quote (КП) settings: VAT rule, terms and the seller's details printed on the PDF (see materials/kp-template.pdf).
public sealed class QuoteOptions
{
    public const string Section = "Quote";

    // VAT rate in percent. Feed prices already include VAT: "в т.ч. НДС" = sum × rate / (100 + rate).
    public decimal VatRate { get; set; } = 22m;

    // Software from the Russian software registry is VAT-exempt (подп. 26 п. 2 ст. 149 НК РФ): "без НДС".
    public bool RuRegistryVatExempt { get; set; } = true;

    // ";"-separated lower-case substrings of the offer name that keep a registry position under VAT (support, services,
    // "с НДС"); empty = QuoteCalculator.DefaultNotExemptMarkers. A string, not an array: see Address.
    public string? VatNotExemptMarkers { get; set; }

    public IReadOnlyList<string> NotExemptMarkers() =>
        string.IsNullOrWhiteSpace(VatNotExemptMarkers)
            ? QuoteCalculator.DefaultNotExemptMarkers
            : VatNotExemptMarkers.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(m => m.ToLowerInvariant().Replace('ё', 'е'))
                .ToList();

    public int ValidDays { get; set; } = 10;

    public string DeliveryTerm { get; set; } = "1–3 рабочих дня, электронная поставка";

    public string NumberPrefix { get; set; } = "КП";

    // Dates on the quote (number, issue date, valid-until) are in this time zone.
    public string TimeZone { get; set; } = "Europe/Moscow";

    public string CompanyName { get; set; } = "Softline";

    // Name of the seller in the intro sentence.
    public string LegalName { get; set; } = "ПАО «Софтлайн»";

    // Line breaks as "\n" (a string, not an array: the config binder appends array items to the defaults).
    public string Address { get; set; } = "119021, город Москва, ул Льва Толстого, д.\n5 стр. 1, этаж 3, помещ. 1, ком. №2, 2а (а-311)";

    public string Contacts { get; set; } = "Т +7 495 232 00 23 | info@softline.com";

    public string Sites { get; set; } = "www.softline.ru | www.softline.com";

    public string SignerName { get; set; } = "Бондаренко Александр";

    public string SignerTitle { get; set; } = "Директор департамента";

    public string DraftMark { get; set; } = "Черновик — проверяется менеджером";
}
