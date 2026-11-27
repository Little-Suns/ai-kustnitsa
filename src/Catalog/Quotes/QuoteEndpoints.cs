using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using Catalog.Tools;

namespace Catalog.Quotes;

public sealed record CreateQuoteItem([property: JsonPropertyName("offer_id")] JsonElement? OfferId, JsonElement? Qty);

public sealed record CreateQuoteRequest(
    List<CreateQuoteItem>? Items,
    [property: JsonPropertyName("customer_name")] string? CustomerName,
    string? Payment,
    [property: JsonPropertyName("idempotency_key")] string? IdempotencyKey = null,
    [property: JsonPropertyName("inn")] string? Inn = null,
    [property: JsonPropertyName("kpp")] string? Kpp = null);

public static class QuoteEndpoints
{
    public const int MaxItems = 50;
    public const int MaxQty = 100_000;
    public const int MaxCustomerName = 300;
    public const int MaxIdempotencyKey = 200;

    // Relative on purpose: the gateway (the public entry point) proxies it, the agent prefixes its own base.
    public static string PublicUrl(Guid id) => $"/api/quotes/{id}.pdf";

    public static IEndpointRouteBuilder MapQuotes(this IEndpointRouteBuilder app)
    {
        app.MapPost("/tools/create_quote", CreateQuote);
        app.MapGet("/quotes/{id:guid}.pdf", GetPdf);
        return app;
    }

    private static async Task<IResult> CreateQuote(CreateQuoteRequest request, QuoteService quotes, CancellationToken ct)
    {
        var (input, problem) = Validate(request);
        if (problem is not null)
        {
            return Results.Json(problem, ToolJson.Options, statusCode: StatusCodes.Status400BadRequest);
        }

        var result = await quotes.CreateAsync(input!, ct);
        return result switch
        {
            QuoteRejected r => Results.Json(Rejected(r.Error, r.Items), ToolJson.Options, statusCode: StatusCodes.Status400BadRequest),
            QuoteCreated c => Results.Json(Created(c), ToolJson.Options),
            _ => throw new ArgumentOutOfRangeException(nameof(result)),
        };
    }

    private static async Task<IResult> GetPdf(Guid id, QuoteService quotes, HttpContext http, CancellationToken ct)
    {
        if (await quotes.GetPdfAsync(id, ct) is not { } quote)
        {
            return Results.NotFound();
        }

        // Inline: the widget link opens the PDF in a browser tab; the file name is used on "save as".
        var disposition = new ContentDispositionHeaderValue("inline") { FileNameStar = $"{quote.Number}.pdf" };
        http.Response.Headers.ContentDisposition = disposition.ToString();
        return Results.Bytes(quote.Pdf, "application/pdf");
    }

    public static (QuoteInput? Input, object? Problem) Validate(CreateQuoteRequest request)
    {
        var customer = request.CustomerName?.Trim();
        if (string.IsNullOrEmpty(customer))
        {
            return (null, Error("customer_name is required: наименование заказчика для поля «Куда»"));
        }

        if (customer.Length > MaxCustomerName)
        {
            return (null, Error($"customer_name is longer than {MaxCustomerName} characters"));
        }

        // ИНН/КПП are optional (a person may have none), but a given one must be real: it goes into «Заказчик».
        var inn = string.IsNullOrWhiteSpace(request.Inn) ? null : request.Inn.Replace(" ", "").Trim();
        if (inn is not null && !Requisites.IsValidInn(inn))
        {
            return (null, Error("inn: ИНН — 10 цифр у организации или 12 у ИП и физлица, контрольная сумма не сходится; переспросите клиента"));
        }

        var kpp = string.IsNullOrWhiteSpace(request.Kpp) ? null : request.Kpp.Replace(" ", "").Trim().ToUpperInvariant();
        if (kpp is not null && inn is not { Length: 10 })
        {
            return (null, Error("kpp: КПП бывает только у организации — с ИНН из 10 цифр"));
        }

        if (kpp is not null && !Requisites.IsValidKpp(kpp))
        {
            return (null, Error("kpp: КПП — 9 символов (цифры, 5–6-й могут быть латинскими буквами); переспросите клиента"));
        }

        var idempotencyKey = string.IsNullOrWhiteSpace(request.IdempotencyKey) ? null : request.IdempotencyKey.Trim();
        if (idempotencyKey is { Length: > MaxIdempotencyKey })
        {
            return (null, Error($"idempotency_key is longer than {MaxIdempotencyKey} characters"));
        }

        var payment = request.Payment?.Trim().ToLowerInvariant();
        if (payment is not (QuoteService.Prepay or QuoteService.Postpay))
        {
            return (null, Error("payment must be prepay or postpay"));
        }

        if (request.Items is not { Count: > 0 } items)
        {
            return (null, Error("items is required: [{offer_id, qty}]"));
        }

        if (items.Count > MaxItems)
        {
            return (null, Error($"at most {MaxItems} items per quote"));
        }

        var parsed = new List<QuoteItemInput>();
        var errors = new List<QuoteItemError>();
        for (var i = 0; i < items.Count; i++)
        {
            var offerId = Long(items[i]?.OfferId);
            var qty = items[i]?.Qty is null || items[i]!.Qty!.Value.ValueKind == JsonValueKind.Null ? 1 : Long(items[i]!.Qty);
            if (offerId is not > 0)
            {
                errors.Add(new QuoteItemError(i, null, "offer_id is required (id позиции из pick_offer)"));
            }
            else if (qty is not (>= 1 and <= MaxQty))
            {
                errors.Add(new QuoteItemError(i, offerId, $"qty must be an integer from 1 to {MaxQty}"));
            }
            else
            {
                parsed.Add(new QuoteItemInput(offerId.Value, (int)qty.Value));
            }
        }

        return errors.Count > 0
            ? (null, Rejected("Некорректные позиции", errors))
            : (new QuoteInput(parsed, customer, payment, idempotencyKey, inn, kpp), null);
    }

    private static object Created(QuoteCreated c) => new
    {
        status = "created",
        quote_id = c.Quote.Id,
        number = c.Quote.Number,
        url = PublicUrl(c.Quote.Id),
        total = c.Totals.Total,
        vat = c.Totals.Vat,
        vat_note = c.Totals.Lines.Any(l => l.Vat is null) ? "позиции из реестра российского ПО — без НДС" : null,
        valid_until = c.Quote.ValidUntil.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        items = c.Totals.Lines.Select(l => new
        {
            offer_id = l.OfferId,
            name = l.Name,
            qty = l.Qty,
            price = l.Price,
            sum = l.Sum,
            vat = l.Vat,
            vat_exempt = l.Vat is null ? true : (bool?)null,
        }),
    };

    private static object Error(string error) => new { status = "invalid", error };

    private static object Rejected(string error, IReadOnlyList<QuoteItemError> items) => new
    {
        status = "invalid",
        error,
        items = items.Select(e => new { index = e.Index, offer_id = e.OfferId, reason = e.Reason }),
    };

    private static long? Long(JsonElement? element) => element switch
    {
        { ValueKind: JsonValueKind.Number } e when e.TryGetInt64(out var n) => n,
        { ValueKind: JsonValueKind.String } e when long.TryParse(e.GetString()?.Trim(), NumberStyles.None,
            CultureInfo.InvariantCulture, out var n) => n,
        _ => null,
    };
}
