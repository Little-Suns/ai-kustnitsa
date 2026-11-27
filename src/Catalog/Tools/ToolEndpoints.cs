using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Catalog.Data;
using Catalog.Feed;
using Microsoft.EntityFrameworkCore;

namespace Catalog.Tools;

// Agent tool answers: snake_case, no nulls, Cyrillic unescaped (the answer goes into the model's context, bytes count).
public static class ToolJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
}

// "key" is the card key: a bare number is a group_id only, "o:<offerId>" names an offer (its card, that offer chosen);
// "group_id" is accepted as an alias.
public sealed record GetProductRequest(JsonElement? Key, [property: JsonPropertyName("group_id")] JsonElement? GroupId);

public sealed record PickOfferRequest(
    JsonElement? Key,
    [property: JsonPropertyName("group_id")] JsonElement? GroupId,
    Dictionary<string, JsonElement>? Slots,
    int? Qty);

public static class ToolEndpoints
{
    public static IEndpointRouteBuilder MapCatalogTools(this IEndpointRouteBuilder app)
    {
        var tools = app.MapGroup("/tools");
        tools.MapPost("/get_product", GetProduct);
        tools.MapPost("/pick_offer", PickOffer);
        return app;
    }

    private static async Task<IResult> GetProduct(GetProductRequest request, CatalogDbContext db, CancellationToken ct)
    {
        var key = KeyOf(request.Key ?? request.GroupId);
        if (key is null)
        {
            return Results.BadRequest(new { error = "key is required" });
        }

        var (card, variants, _, missing) = await LoadAsync(db, key, ct);
        return card is null
            ? Results.Json(new { status = "not_found", reason = missing }, ToolJson.Options, statusCode: 404)
            : Results.Json(ProductSummary.Build(card, variants), ToolJson.Options);
    }

    private static async Task<IResult> PickOffer(PickOfferRequest request, CatalogDbContext db, CancellationToken ct)
    {
        var key = KeyOf(request.Key ?? request.GroupId);
        if (key is null)
        {
            return Results.BadRequest(new { error = "key is required" });
        }

        if (request.Qty is < 1)
        {
            return Results.BadRequest(new { error = "qty must be >= 1" });
        }

        var (card, variants, offerId, missing) = await LoadAsync(db, key, ct);
        if (card is null)
        {
            return Results.Json(Answer(key, new PickNotFound(missing!)), ToolJson.Options);
        }

        var slots = (request.Slots ?? []).ToDictionary(kv => kv.Key, kv => SlotText(kv.Value));
        if (offerId is { } chosen && variants.Count > 1)
        {
            // "o:<offerId>": that very offer (unless the slots name another one).
            slots.TryAdd(OfferPicker.OfferIdSlot, chosen.ToString(CultureInfo.InvariantCulture));
        }

        return Results.Json(Answer(card.Key, OfferPicker.Pick(variants, slots, request.Qty)), ToolJson.Options);
    }

    // The tool answer: a flat object with "status" (match | need | unavailable | not_found).
    public static object Answer(string key, PickResult result) => result switch
    {
        PickMatch m => new
        {
            status = "match",
            key,
            offer_id = m.Offer.Id,
            name = m.Offer.Name,
            price = m.Offer.Price,
            price_per = m.PricePer,
            qty = m.Qty,
            total = m.Total,
            url = m.Offer.Url,
            // available=false in the feed: still sold at this price, a manager confirms stock and delivery dates.
            in_stock = m.Offer.Available ? (bool?)null : false,
            delivery = m.Offer.Available ? null : OutOfStockNote,
            adjusted = NullIfEmpty(m.Adjusted),
            ignored_slots = NullIfEmpty(m.Ignored),
        },
        PickNeed n => new
        {
            status = "need",
            key,
            need = n.Need.Select(p => new { param = p.Param, label = p.Label, values = p.Values, options = p.Options }).ToList(),
            more_params = NullIfEmpty(n.More),
            remaining = n.Remaining,
            price_min = n.PriceMin,
            price_max = n.PriceMax,
            adjusted = NullIfEmpty(n.Adjusted),
            ignored_slots = NullIfEmpty(n.Ignored),
        },
        PickUnavailable u => new
        {
            status = "unavailable",
            key,
            offer_id = u.Offer.Id,
            name = u.Offer.Name,
            reason = u.Reason,
            url = u.Offer.Url,
            adjusted = NullIfEmpty(u.Adjusted),
        },
        PickNotFound f => new
        {
            status = "not_found",
            key,
            reason = f.Reason,
            slot = f.Slot,
            allowed = f.Allowed,
        },
        _ => throw new ArgumentOutOfRangeException(nameof(result)),
    };

    // Card by key. A bare number is a group_id only: 1 245 of 4 413 group ids are also ids of offers of other groups,
    // so guessing would open the wrong card. "o:<offerId>" opens the card of that offer (OfferId is set).
    // Missing: why nothing was found, with the right key when the number is an offer id.
    private static async Task<(ProductGroup? Card, IReadOnlyList<GroupOffer> Variants, long? OfferId, string? Missing)> LoadAsync(
        CatalogDbContext db, string key, CancellationToken ct)
    {
        var card = await db.ProductGroups.AsNoTracking().FirstOrDefaultAsync(g => g.Key == key, ct);
        long? chosen = null;
        string? missing = null;
        var isOfferKey = key.StartsWith("o:", StringComparison.Ordinal);
        if (card is null && long.TryParse(isOfferKey ? key[2..] : key, NumberStyles.None, CultureInfo.InvariantCulture, out var offerId))
        {
            var offer = await db.Offers.AsNoTracking().Where(o => o.Id == offerId).Select(o => new { o.Id, o.GroupId }).FirstOrDefaultAsync(ct);
            var offerKey = offer is null ? null : ProductGroupBuilder.KeyFor(offer.GroupId, offer.Id);
            if (offerKey is not null && isOfferKey)
            {
                card = await db.ProductGroups.AsNoTracking().FirstOrDefaultAsync(g => g.Key == offerKey, ct);
                chosen = offerId;
            }
            else if (offerKey is not null)
            {
                missing = $"Товара с key={key} нет: {key} — это id позиции (offer_id), а не товара. " +
                          $"Позиция: key=\"o:{offerId}\"; весь товар: key=\"{offerKey}\"";
            }
        }

        if (card is null)
        {
            return (null, [], null, missing ?? $"Товар {key} не найден");
        }

        var ids = card.OfferIds;
        var offers = await db.Offers.AsNoTracking().Where(o => ids.Contains(o.Id)).OrderBy(o => o.Id).ToListAsync(ct);
        return (card, offers.Select(ToGroupOffer).ToList(), chosen, null);
    }

    public static GroupOffer ToGroupOffer(Offer o) => new(
        Id: o.Id,
        Name: o.Name,
        Vendor: o.Vendor,
        CategoryId: o.CategoryId,
        Url: o.Url,
        Picture: o.Picture,
        Price: o.Price,
        Available: o.Available,
        Description: o.Description,
        Params: ProductGroupsRebuilder.ParseParams(o.Params),
        UsersMax: o.UsersMax,
        NodesMax: o.NodesMax,
        TermMonths: o.TermMonths,
        LicenseType: o.LicenseType,
        OrgType: o.OrgType,
        InRuRegistry: o.InRuRegistry,
        Platform: o.Platform,
        ProductType: o.ProductType);

    private static string? KeyOf(JsonElement? element) => element switch
    {
        { ValueKind: JsonValueKind.String } e when !string.IsNullOrWhiteSpace(e.GetString()) => e.GetString()!.Trim(),
        { ValueKind: JsonValueKind.Number } e => e.GetRawText(),
        _ => null,
    };

    private static string? SlotText(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Number => value.GetRawText(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        JsonValueKind.Array => value.EnumerateArray().Select(SlotText).FirstOrDefault(t => !string.IsNullOrWhiteSpace(t)),
        _ => null,
    };

    private static IReadOnlyList<string>? NullIfEmpty(IReadOnlyList<string> list) => list.Count == 0 ? null : list;

    public const string OutOfStockNote = "Нет на складе: цена действует, КП можно оформить, наличие и срок поставки подтвердит менеджер";
}
