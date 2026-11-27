using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Agent.Dialog;

/// <summary>A variant chosen by pick_offer (status match): the only source of offer_id for create_quote.</summary>
// InStock = false: sold at this price, not on stock — a manager confirms delivery (pick_offer in_stock=false).
public sealed record MatchedOffer(long OfferId, string? Key, string? Name, decimal Price, int Qty, decimal Total, string? Url,
    bool? InStock = null);

/// <summary>A card the client has seen in search results: lets the model resolve «первый вариант» on later turns.</summary>
public sealed record SeenProduct(string GroupId, string Name, string? Vendor);

/// <summary>The last pick_offer: product being refined, slots sent, and what it still needs (its options with ids).</summary>
public sealed record PickContext(string GroupId, Dictionary<string, string> Slots, string Status, JsonNode? Need);

/// <summary>A quote made in the dialog; <see cref="Signature"/> — of its items and customer (same signature = same quote).</summary>
public sealed record QuoteRef(string? QuoteId, string? Number, string? Url, decimal? Total, string? Signature = null);

/// <summary>
/// The agent's memory of one dialog, kept in agent.dialogs between turns: slots (filled by the model via update_slots),
/// matched offers and seen products (filled by code from tool answers), and the prices the tools returned
/// (the price post-check allows only these and the client's budget).
/// </summary>
public sealed class DialogState
{
    public const int MaxSeenProducts = 10;
    /// <summary>Allowed prices kept per dialog: the newest win (FIFO), a flood of old ones cannot push a new price out.</summary>
    public const int MaxPrices = 300;
    public const int MaxSlotLength = 300;

    /// <summary>Slot names the prompt describes; other names are accepted too (the model may need e.g. «platform»).</summary>
    public static readonly IReadOnlyList<string> KnownSlots =
        ["product", "task", "users", "term", "deployment", "org_type", "budget", "need_ru", "license_type", "customer_name", "inn", "kpp",
            "payment"];

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public Dictionary<string, string> Slots { get; set; } = new(StringComparer.Ordinal);

    public List<MatchedOffer> Offers { get; set; } = [];

    public List<SeenProduct> Products { get; set; } = [];

    public List<QuoteRef> Quotes { get; set; } = [];

    public List<string> Handoffs { get; set; } = [];

    /// <summary>Prices from the price fields of tool answers, oldest first.</summary>
    public List<decimal> Prices { get; set; } = [];

    public PickContext? CurrentPick { get; set; }

    public static DialogState Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new DialogState();
        }

        var state = JsonSerializer.Deserialize<DialogState>(json, Json) ?? new DialogState();
        state.Slots = new Dictionary<string, string>(state.Slots, StringComparer.Ordinal);
        return state;
    }

    public string Serialize() => JsonSerializer.Serialize(this, Json);

    /// <summary>Merges slots from update_slots: empty / null value removes the slot. Returns the names changed.</summary>
    public IReadOnlyList<string> MergeSlots(JsonObject? slots)
    {
        var changed = new List<string>();
        if (slots is null)
        {
            return changed;
        }

        foreach (var (rawKey, node) in slots)
        {
            var key = rawKey.Trim();
            if (key.Length == 0)
            {
                continue;
            }

            var value = SlotText(node);
            if (string.IsNullOrWhiteSpace(value))
            {
                if (Slots.Remove(key))
                {
                    changed.Add(key);
                }

                continue;
            }

            value = value.Trim();
            if (value.Length > MaxSlotLength)
            {
                value = value[..MaxSlotLength];
            }

            if (!Slots.TryGetValue(key, out var old) || old != value)
            {
                Slots[key] = value;
                changed.Add(key);
            }
        }

        return changed;
    }

    /// <summary>Remembers prices from a tool answer; a price seen again moves to the end, the oldest go first.</summary>
    public void AddPrices(IEnumerable<decimal> values)
    {
        foreach (var v in values)
        {
            Prices.Remove(v);
            Prices.Add(v);
        }

        if (Prices.Count > MaxPrices)
        {
            Prices.RemoveRange(0, Prices.Count - MaxPrices);
        }
    }

    /// <summary>
    /// Amounts the answer may name: prices of tool answers and the client's budget (slot <c>budget</c>).
    /// Other numbers of the client («на 50 пользователей») are never prices.
    /// </summary>
    public IReadOnlySet<decimal> AllowedAmounts()
    {
        var allowed = new HashSet<decimal>(Prices);
        if (Slots.TryGetValue("budget", out var budget))
        {
            allowed.UnionWith(PriceGuard.NumbersIn(budget));
        }

        return allowed;
    }

    /// <summary>Learns from a tool answer: matched offers, seen products, prices. Never throws on odd JSON.</summary>
    public void Observe(string tool, JsonObject? args, string output)
    {
        AddPrices(PriceGuard.PricesInToolOutput(output));

        JsonNode? root;
        try
        {
            root = JsonNode.Parse(output);
        }
        catch (JsonException)
        {
            return;
        }

        if (tool == ToolNames.PickOffer && root is JsonObject pick && Str(args?["group_id"]) is { } groupId)
        {
            var sent = new Dictionary<string, string>(StringComparer.Ordinal);
            if (args?["slots"] is JsonObject slots)
            {
                foreach (var (k, v) in slots)
                {
                    if (SlotText(v) is { Length: > 0 } text)
                    {
                        sent[k] = text;
                    }
                }
            }

            var status = Str(pick["status"]) ?? "";
            CurrentPick = new PickContext(Str(pick["key"]) ?? groupId, sent, status, status == "need" ? pick["need"]?.DeepClone() : null);
        }

        switch (tool)
        {
            case ToolNames.PickOffer when root is JsonObject o && Str(o["status"]) == "match":
                if (Long(o["offer_id"]) is { } offerId && Dec(o["price"]) is { } price && price > 0)
                {
                    var qty = (int)Math.Clamp(Long(o["qty"]) ?? 1, 1, QuoteGuard.MaxQty);
                    var match = new MatchedOffer(offerId, Str(o["key"]), Str(o["name"]), price, qty, Dec(o["total"]) ?? price * qty,
                        Str(o["url"]), o["in_stock"] is JsonValue v && v.TryGetValue<bool>(out var inStock) && !inStock ? false : null);
                    Offers.RemoveAll(x => x.OfferId == offerId);
                    Offers.Add(match);
                }

                break;
            case ToolNames.SearchProducts when root is JsonObject o && o["results"] is JsonArray results:
                foreach (var hit in results.OfType<JsonObject>().Reverse())
                {
                    if (Str(hit["group_id"]) is { } id && Str(hit["name"]) is { } name)
                    {
                        Products.RemoveAll(p => p.GroupId == id);
                        Products.Insert(0, new SeenProduct(id, name, Str(hit["vendor"])));
                    }
                }

                if (Products.Count > MaxSeenProducts)
                {
                    Products.RemoveRange(MaxSeenProducts, Products.Count - MaxSeenProducts);
                }

                break;
            case ToolNames.CreateQuote when root is JsonObject o && (Str(o["quote_id"]) ?? Str(o["number"])) is { } id:
                if (!Quotes.Any(q => (q.QuoteId ?? q.Number) == id))
                {
                    Quotes.Add(new QuoteRef(Str(o["quote_id"]), Str(o["number"]), Str(o["url"]), Dec(o["total"]),
                        QuoteGuard.Check(args, this).Signature));
                }

                break;
        }
    }

    /// <summary>The state as the model sees it in the system prompt.</summary>
    public string ForPrompt()
    {
        var view = new JsonObject
        {
            ["slots"] = JsonSerializer.SerializeToNode(Slots, Json),
            ["matched_offers"] = JsonSerializer.SerializeToNode(Offers, Json),
            ["seen_products"] = JsonSerializer.SerializeToNode(Products, Json),
        };
        if (CurrentPick is not null)
        {
            view["current_pick"] = JsonSerializer.SerializeToNode(CurrentPick, Json);
        }

        if (Quotes.Count > 0)
        {
            view["quotes"] = JsonSerializer.SerializeToNode(Quotes, Json);
        }

        if (Handoffs.Count > 0)
        {
            view["handoffs"] = JsonSerializer.SerializeToNode(Handoffs, Json);
        }

        return view.ToJsonString(Json);
    }

    private static string? SlotText(JsonNode? node) => node switch
    {
        null => null,
        JsonValue v when v.GetValueKind() == JsonValueKind.String => v.GetValue<string>(),
        JsonValue v when v.GetValueKind() is JsonValueKind.True or JsonValueKind.False => v.GetValue<bool>() ? "да" : "нет",
        JsonValue v => v.ToJsonString(),
        JsonArray a => string.Join(", ", a.Select(SlotText).Where(s => !string.IsNullOrWhiteSpace(s))),
        _ => node.ToJsonString(Json),
    };

    internal static string? Str(JsonNode? node) => node switch
    {
        JsonValue v when v.GetValueKind() == JsonValueKind.String => v.GetValue<string>(),
        JsonValue v when v.GetValueKind() == JsonValueKind.Number => v.ToJsonString(),
        _ => null,
    };

    internal static long? Long(JsonNode? node) => node switch
    {
        JsonValue v when v.TryGetValue<long>(out var l) => l,
        JsonValue v when v.GetValueKind() == JsonValueKind.Number && v.TryGetValue<decimal>(out var d) && d is >= long.MinValue and <= long.MaxValue
            => (long)d,
        JsonValue v when v.GetValueKind() == JsonValueKind.String && long.TryParse(v.GetValue<string>(), out var s) => s,
        _ => null,
    };

    internal static decimal? Dec(JsonNode? node) => node switch
    {
        JsonValue v when v.GetValueKind() == JsonValueKind.Number && v.TryGetValue<decimal>(out var d) => d,
        _ => null,
    };
}
