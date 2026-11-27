using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Catalog.Feed;

// One offer as the card builder sees it (a row of catalog.offers).
public sealed record GroupOffer(
    long Id,
    string Name,
    string? Vendor,
    long? CategoryId,
    string? Url,
    string? Picture,
    decimal Price,
    bool Available,
    string? Description,
    IReadOnlyDictionary<string, IReadOnlyList<string>> Params,
    int? UsersMax,
    int? NodesMax,
    int? TermMonths,
    string[] LicenseType,
    string[] OrgType,
    bool InRuRegistry,
    string? Platform,
    string? ProductType);

public sealed record CategoryNode(long? ParentId, string Name);

// Product card: a family of variants of one product (offers sharing group_id, or a single offer without group_id).
public sealed record ProductGroupCard(
    string Key,
    long? GroupId,
    string Name,
    string? Vendor,
    long? CategoryId,
    long[] CategoryIds,
    string? CategoryPath,
    string? Description,
    long[] OfferIds,
    int AvailableCount,
    bool Available,
    decimal? PriceMin,
    decimal? PriceMax,
    bool InRuRegistry,
    string? ProductType,
    string[] OrgTypes,
    JsonObject VaryingParams,
    JsonObject CommonParams,
    string? Url,
    string? Picture,
    string SearchText,
    string NameTerms = "",
    // Vendor article codes of the variants, space-separated (see ProductGroupBuilder.Codes).
    string Codes = "",
    // RussianSource values in priority order; empty = not known to be Russian (see Feed/RussianOrigin).
    string[]? RussianSources = null)
{
    public bool IsRussian => RussianSources is { Length: > 0 };
}

// Pure: offers of one group -> card.
public static partial class ProductGroupBuilder
{
    public const string CategoryPathSeparator = " / ";
    public const int MaxSearchTextLength = 1500;
    public const int MaxNameTermsLength = 600;
    public const int MaxCodesLength = 20000;

    // Raw params that vary across more values than this are noise for the agent (serial numbers, prices, ...).
    public const int MaxParamValues = 30;

    // Normalized columns, in the order they are shown, with labels for search_text.
    private static readonly (string Key, string Label)[] NormalizedKeys =
    [
        ("users_max", "Число пользователей"),
        ("term_months", "Срок, мес."),
        ("license_type", "Тип лицензии"),
        ("org_type", "Тип организации"),
        ("platform", "Платформа"),
        ("nodes_max", "Число узлов"),
    ];

    // Raw params already represented by normalized columns or flags.
    public static readonly IReadOnlySet<string> NormalizedSourceParams = new HashSet<string>(StringComparer.Ordinal)
    {
        OfferNormalizer.UsersParam,
        OfferNormalizer.NodesParam,
        OfferNormalizer.TermParam,
        OfferNormalizer.LicenseTypeParam,
        OfferNormalizer.OrgTypeParam,
        OfferNormalizer.RegistryParam,
        OfferNormalizer.PlatformParam,
        OfferNormalizer.ProductTypeParam,
    };

    public static string KeyFor(long? groupId, long offerId) => groupId?.ToString(CultureInfo.InvariantCulture) ?? $"o:{offerId}";

    public static ProductGroupCard Build(
        long? groupId, IReadOnlyList<GroupOffer> offers, IReadOnlyDictionary<long, CategoryNode> categories,
        RussianVendors? russianVendors = null)
    {
        if (offers.Count == 0)
        {
            throw new ArgumentException("A card needs at least one offer", nameof(offers));
        }

        var ordered = offers.OrderBy(o => o.Id).ToList();
        var first = ordered[0];
        var vendor = Clean(ordered.Select(o => o.Vendor).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)));
        var categoryId = ordered.Select(o => o.CategoryId).FirstOrDefault(c => c is not null);
        var categoryIds = CategoryChain(categoryId, categories);
        var categoryPath = categoryIds.Length == 0
            ? null
            : string.Join(CategoryPathSeparator, categoryIds.Select(id => GroupNamer.NormalizeText(categories[id].Name)));

        var sellable = ordered.Where(IsSellable).OrderBy(o => o.Price).ThenBy(o => o.Id).ToList();
        var cheapest = sellable.FirstOrDefault();

        var (varying, common) = Params(ordered);
        var name = GroupNamer.Name(ordered.Select(o => o.Name).ToList(), vendor);
        var description = Description(ordered.Select(o => o.Description).ToList());
        var inRegistry = ordered.Any(o => o.InRuRegistry);
        var productType = ordered.Select(o => o.ProductType).OfType<string>()
            .GroupBy(t => t).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => g.Key).FirstOrDefault();

        var card = new ProductGroupCard(
            Key: KeyFor(groupId, first.Id),
            GroupId: groupId,
            Name: name,
            Vendor: vendor,
            CategoryId: categoryId,
            CategoryIds: categoryIds,
            CategoryPath: categoryPath,
            Description: description,
            OfferIds: ordered.Select(o => o.Id).ToArray(),
            AvailableCount: sellable.Count,
            Available: sellable.Count > 0,
            PriceMin: cheapest?.Price,
            PriceMax: sellable.Count > 0 ? sellable[^1].Price : null,
            InRuRegistry: inRegistry,
            ProductType: productType,
            OrgTypes: ordered.SelectMany(o => o.OrgType).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray(),
            VaryingParams: varying,
            CommonParams: common,
            Url: cheapest?.Url ?? ordered.Select(o => o.Url).FirstOrDefault(u => !string.IsNullOrWhiteSpace(u)),
            Picture: cheapest?.Picture ?? ordered.Select(o => o.Picture).FirstOrDefault(p => !string.IsNullOrWhiteSpace(p)),
            SearchText: "",
            RussianSources: RussianOrigin.Sources(ordered, vendor, russianVendors ?? RussianVendors.Empty));

        return card with
        {
            SearchText = SearchText(card),
            NameTerms = NameTerms(ordered.Select(o => o.Name), name, vendor),
            Codes = Codes(ordered),
        };
    }

    // Price is shown and offered only for these: price = 0 -> "уточнит менеджер". available=false with a price is sold
    // too (organizers 27.11): the agent offers it and makes a quote, a manager confirms delivery.
    public static bool IsSellable(GroupOffer o) => o.Price > 0;

    // Root..leaf category ids; stops on unknown ids and cycles.
    public static long[] CategoryChain(long? categoryId, IReadOnlyDictionary<long, CategoryNode> categories)
    {
        var chain = new List<long>();
        var seen = new HashSet<long>();
        var current = categoryId;
        while (current is { } id && categories.TryGetValue(id, out var node) && seen.Add(id))
        {
            chain.Add(id);
            current = node.ParentId;
        }

        chain.Reverse();
        return chain.ToArray();
    }

    // varying: params whose value differs between variants -> sorted values (null = some variants have no value).
    // common: params with the same non-empty value in every variant.
    public static (JsonObject Varying, JsonObject Common) Params(IReadOnlyList<GroupOffer> offers)
    {
        var varying = new JsonObject();
        var common = new JsonObject();

        foreach (var (key, _) in NormalizedKeys)
        {
            Classify(key, offers.Select(o => NormalizedValues(o, key)).ToList(), varying, common, capValues: false);
        }

        var rawKeys = offers
            .SelectMany(o => o.Params.Keys)
            .Where(k => !NormalizedSourceParams.Contains(k))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal);
        foreach (var key in rawKeys)
        {
            var sets = offers.Select(o => o.Params.TryGetValue(key, out var values)
                    ? values.Select(OfferNormalizer.Clean).OfType<string>().Select(GroupNamer.NormalizeText).ToList()
                    : [])
                .Select(values => (IReadOnlyList<object>)values.Cast<object>().ToList())
                .ToList();
            Classify(key, sets, varying, common, capValues: true);
        }

        return (varying, common);
    }

    private static IReadOnlyList<object> NormalizedValues(GroupOffer o, string key) => key switch
    {
        "users_max" => o.UsersMax is { } u ? [u] : [],
        "term_months" => o.TermMonths is { } t ? [t] : [],
        "nodes_max" => o.NodesMax is { } n ? [n] : [],
        "platform" => o.Platform is { } p ? [p] : [],
        "license_type" => o.LicenseType,
        "org_type" => o.OrgType,
        _ => [],
    };

    private static void Classify(string key, IReadOnlyList<IReadOnlyList<object>> perOffer, JsonObject varying, JsonObject common, bool capValues)
    {
        var signatures = perOffer
            .Select(values => string.Join("\u0001", values.Select(Format).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var union = perOffer.SelectMany(v => v)
            .DistinctBy(Format, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (union.Count == 0)
        {
            return;
        }

        if (signatures.Count == 1)
        {
            common[key] = ToJson(SortValues(union));
            return;
        }

        if (capValues && union.Count > MaxParamValues)
        {
            return;
        }

        var array = ToJson(SortValues(union));
        if (perOffer.Any(v => v.Count == 0))
        {
            array.Add(null);
        }

        varying[key] = array;
    }

    // Numbers numerically (also "1 000"), otherwise case-insensitive ordinal.
    public static List<object> SortValues(IEnumerable<object> values)
    {
        var list = values.ToList();
        var numbers = list.Select(v => v switch
        {
            int i => (decimal?)i,
            string s when decimal.TryParse(s.Replace(" ", ""), NumberStyles.Number, CultureInfo.InvariantCulture, out var d) => d,
            _ => null,
        }).ToList();

        if (numbers.All(n => n is not null))
        {
            return list.Zip(numbers).OrderBy(x => x.Second).Select(x => x.First).ToList();
        }

        return list.OrderBy(Format, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static JsonArray ToJson(IEnumerable<object> values) =>
        new(values.Select(v => v is int i ? JsonValue.Create(i) : (JsonNode?)JsonValue.Create(Format(v))).ToArray());

    private static string Format(object value) => value switch
    {
        int i => i.ToString(CultureInfo.InvariantCulture),
        _ => value.ToString() ?? "",
    };

    // Feed descriptions are "Срок действия: 12 мес. • Платформа: Windows • К-во узлов 81 шт." built per variant:
    // keep the segments shared by every variant (variant-specific ones are in varying_params), drop duplicates and
    // the "Минимальная покупка" boilerplate. A single variant keeps its whole text.
    public static string? Description(IReadOnlyList<string?> descriptions)
    {
        var segmented = descriptions
            .Select(CleanDescription)
            .Where(d => d.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .Select(d => d.Split('•', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Where(s => !IsBoilerplate(s))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList())
            .Where(s => s.Count > 0)
            .ToList();

        if (segmented.Count == 0)
        {
            return null;
        }

        var shared = segmented[0]
            .Where(s => segmented.All(other => other.Contains(s, StringComparer.OrdinalIgnoreCase)))
            .ToList();
        return shared.Count == 0 ? null : string.Join(" • ", shared);
    }

    private static string CleanDescription(string? description) =>
        GroupNamer.NormalizeText(TagRegex().Replace(description ?? "", " "));

    private static bool IsBoilerplate(string segment) =>
        segment.StartsWith("Минимальная покупка", StringComparison.OrdinalIgnoreCase);

    // Compact text for embeddings and full-text search: name, vendor, category, key params, description, other params.
    public static string SearchText(ProductGroupCard card)
    {
        var parts = new List<string> { card.Name };
        if (card.Vendor is not null) parts.Add($"Производитель: {card.Vendor}");
        if (card.CategoryPath is not null) parts.Add($"Категория: {card.CategoryPath}");
        if (card.ProductType is not null) parts.Add($"Тип продукта: {card.ProductType}");
        if (card.InRuRegistry) parts.Add("В реестре отечественного ПО");
        if (card.IsRussian) parts.Add("Российский продукт");

        foreach (var (key, label) in NormalizedKeys)
        {
            var values = card.VaryingParams[key] ?? card.CommonParams[key];
            if (values is JsonArray array)
            {
                parts.Add($"{label}: {Summarize(array)}");
            }
        }

        if (card.Description is not null) parts.Add(card.Description);

        foreach (var (key, values) in card.VaryingParams.Concat(card.CommonParams))
        {
            if (!NormalizedKeys.Any(k => k.Key == key) && values is JsonArray array)
            {
                parts.Add($"{key}: {Summarize(array)}");
            }
        }

        return Truncate(string.Join(". ", parts.Select(p => p.TrimEnd('.', ' ')).Where(p => p.Length > 0)), MaxSearchTextLength);
    }

    // Words of variant names that are not in the card name or vendor (editions, article numbers, versions, "Standard"):
    // indexed for full-text search only. Short numbers (user counts, terms) are noise and dropped.
    public static string NameTerms(IEnumerable<string> offerNames, string name, string? vendor)
    {
        var known = new HashSet<string>(WordRegex().Matches($"{name} {vendor}").Select(m => m.Value), StringComparer.OrdinalIgnoreCase);
        var terms = new List<string>();
        foreach (var offerName in offerNames)
        {
            foreach (var word in WordRegex().Matches(GroupNamer.NormalizeText(offerName)).Select(m => m.Value))
            {
                if (!(word.Length <= 3 && word.All(char.IsDigit)) && known.Add(word))
                {
                    terms.Add(word);
                }
            }
        }

        return Truncate(string.Join(' ', terms), MaxNameTermsLength);
    }

    // Codes from offer URLs "/<vendor slug>/<article>-<offer id>/": the feed's vendorCode is empty, but clients write
    // articles in requests ("КП на артикул kl4863rapfs"), and the slug is the Latin brand of a Cyrillic vendor
    // ("/cronos/" for «Кронос-Информ», "/drweb/" for «Доктор Веб»). URLs without an article ("/aros/-538711/") give only
    // the slug; bare numbers are skipped.
    public static string Codes(IEnumerable<GroupOffer> offers)
    {
        var codes = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var offer in offers)
        {
            foreach (var code in new[] { VendorSlugOf(offer.Url), ArticleOf(offer.Url, offer.Id) })
            {
                if (code is not null && seen.Add(code))
                {
                    codes.Add(code);
                }
            }
        }

        return Truncate(string.Join(' ', codes), MaxCodesLength);
    }

    public static string? ArticleOf(string? url, long offerId)
    {
        var match = ArticleUrlRegex().Match(url ?? "");
        if (!match.Success || match.Groups[3].Value != offerId.ToString(CultureInfo.InvariantCulture))
        {
            return null;
        }

        var code = match.Groups[2].Value.ToLowerInvariant();
        return code.Length >= MinCodeLength && !code.All(c => char.IsDigit(c) || c == '-') ? code : null;
    }

    public static string? VendorSlugOf(string? url)
    {
        var match = ArticleUrlRegex().Match(url ?? "");
        var slug = match.Success ? match.Groups[1].Value.ToLowerInvariant() : "";
        return slug.Length >= MinCodeLength && slug.Any(char.IsLetter) ? slug : null;
    }

    private const int MinCodeLength = 4;

    // Long numeric lists as a range: "5–100"; others joined.
    private static string Summarize(JsonArray values)
    {
        var present = values.Where(v => v is not null).ToList();
        var ints = present.Select(v => v is JsonValue jv && jv.TryGetValue<int>(out var i) ? i : (int?)null).ToList();
        if (present.Count > 4 && ints.All(i => i is not null))
        {
            return $"{ints.Min()}–{ints.Max()}";
        }

        return string.Join(", ", present.Select(v => v!.ToString()));
    }

    public static string Truncate(string text, int max)
    {
        if (text.Length <= max)
        {
            return text;
        }

        var cut = text.LastIndexOf(' ', max - 1);
        return text[..(cut > max / 2 ? cut : max)].TrimEnd(',', '.', ' ', ';', ':');
    }

    private static string? Clean(string? value)
    {
        var text = GroupNamer.NormalizeText(value);
        return text.Length == 0 ? null : text;
    }

    [GeneratedRegex(@"[\p{L}\p{N}]+(?:[.\-_][\p{L}\p{N}]+)*")]
    private static partial Regex WordRegex();

    [GeneratedRegex(@"/([A-Za-z0-9._-]+)/([A-Za-z0-9][A-Za-z0-9._-]*)?-(\d+)/?$")]
    private static partial Regex ArticleUrlRegex();

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex TagRegex();
}
