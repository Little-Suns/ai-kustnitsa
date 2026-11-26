using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Catalog.Data;
using Catalog.Feed;

namespace Catalog.Tools;

// Pure: card + its variants -> compact get_product answer (<= MaxBytes of JSON even for groups of hundreds of variants).
// options: params that really differ with their values; matrix: which combinations exist (the size dim — users or
// nodes — collapsed into a list per row) and how many of them have a price.
public static class ProductSummary
{
    public const int MaxBytes = 3000;
    public const int MaxRows = 12;
    private const int DescriptionLength = 400;
    private const int ShortDescriptionLength = 160;
    private const int MaxOptionValues = 8;
    public const string AllSizes = "все";

    public static JsonObject Build(ProductGroup card, IReadOnlyList<GroupOffer> variants)
    {
        var dims = OfferPicker.Differing(OfferDims.For(variants), variants);
        var sizeDim = dims.FirstOrDefault(d => d.Key is OfferDims.Users or OfferDims.Nodes);
        var rowDims = dims.Where(d => d != sizeDim).ToList();

        // Drop the least important dims until the combinations fit.
        var omitted = new List<string>();
        var rows = Rows(rowDims, variants);
        while (rows.Count > MaxRows && rowDims.Count > 0)
        {
            omitted.Insert(0, rowDims[^1].Key);
            rowDims.RemoveAt(rowDims.Count - 1);
            rows = Rows(rowDims, variants);
        }

        var options = new JsonObject();
        foreach (var dim in dims)
        {
            options[dim.Key] = ToJson(dim.Values(variants));
        }

        var description = card.Description;
        var result = Compose(card, description, Truncate(description, DescriptionLength), options, rowDims, sizeDim, rows, omitted, rows.Count);

        // Still too big: shorter description, then fewer rows.
        if (Size(result) > MaxBytes)
        {
            result = Compose(card, description, Truncate(description, ShortDescriptionLength), options, rowDims, sizeDim, rows, omitted, rows.Count);
        }

        var keep = rows.Count;
        while (Size(result) > MaxBytes && keep > 1)
        {
            keep--;
            result = Compose(card, description, Truncate(description, ShortDescriptionLength), options, rowDims, sizeDim, rows, omitted, keep);
        }

        // Raw params with many values: keep the first few of each.
        if (Size(result) > MaxBytes)
        {
            var capped = new JsonObject();
            foreach (var (key, values) in options)
            {
                capped[key] = new JsonArray(((JsonArray)values!).Take(MaxOptionValues).Select(v => v?.DeepClone()).ToArray());
            }

            result = Compose(card, description, Truncate(description, ShortDescriptionLength), capped, rowDims, sizeDim, rows, omitted, keep);
        }

        return result;
    }

    private static JsonObject Compose(ProductGroup card, string? fullDescription, string? description, JsonObject options,
        IReadOnlyList<OfferDim> rowDims, OfferDim? sizeDim, IReadOnlyList<List<GroupOffer>> rows, IReadOnlyList<string> omitted, int keep)
    {
        var sellable = AllOf(rows).Where(ProductGroupBuilder.IsSellable).ToList();
        var matrix = new JsonObject
        {
            ["by"] = new JsonArray(rowDims.Select(d => (JsonNode?)JsonValue.Create(d.Key)).ToArray()),
        };
        if (sizeDim is not null)
        {
            matrix["size"] = sizeDim.Key;
        }

        var allSizes = sizeDim?.Values(AllOf(rows)).Count ?? 0;
        var jsonRows = new JsonArray();
        foreach (var row in rows.Take(keep))
        {
            var r = new JsonObject();
            foreach (var dim in rowDims)
            {
                var values = dim.Values(row);
                if (values.Count > 0)
                {
                    r[dim.Key] = values.Count == 1 ? ToJsonValue(values[0]) : ToJson(values);
                }
            }

            if (sizeDim is not null)
            {
                // The full list of sizes repeated in every row is noise: "все" = every value from options.
                var sizes = sizeDim.Values(row);
                r[sizeDim.Key] = sizes.Count == 0 ? null
                    : sizes.Count > 1 && sizes.Count == allSizes ? AllSizes
                    : ToJson(sizes);
            }

            r["n"] = row.Count;
            r["priced"] = row.Count(ProductGroupBuilder.IsSellable);
            jsonRows.Add(r);
        }

        matrix["rows"] = jsonRows;
        if (keep < rows.Count)
        {
            matrix["rows_total"] = rows.Count;
        }

        if (omitted.Count > 0)
        {
            matrix["not_in_rows"] = new JsonArray(omitted.Select(k => (JsonNode?)JsonValue.Create(k)).ToArray());
        }

        var result = new JsonObject
        {
            ["key"] = card.Key,
            ["name"] = card.Name,
            ["vendor"] = card.Vendor,
            ["category"] = card.CategoryPath,
            ["description"] = description,
            ["in_ru_registry"] = card.InRuRegistry,
            ["is_russian"] = card.IsRussian,
            ["russian_sources"] = new JsonArray(card.RussianSources.Select(s => (JsonNode?)JsonValue.Create(s)).ToArray()),
            ["available"] = sellable.Count > 0,
            ["variants"] = AllOf(rows).Count(),
            ["priced"] = sellable.Count,
            ["price_min"] = sellable.Count > 0 ? sellable.Min(o => o.Price) : null,
            ["price_max"] = sellable.Count > 0 ? sellable.Max(o => o.Price) : null,
            ["common_params"] = Common(card.CommonParams),
            ["options"] = options.DeepClone(),
            ["matrix"] = matrix,
            ["url"] = card.Url,
        };
        if (description != fullDescription)
        {
            result["description_truncated"] = true;
        }

        return result;

        static IEnumerable<GroupOffer> AllOf(IReadOnlyList<List<GroupOffer>> all) => all.SelectMany(r => r);
    }

    // Variants grouped by their values of rowDims, ordered as the dims' values are.
    private static List<List<GroupOffer>> Rows(IReadOnlyList<OfferDim> rowDims, IReadOnlyList<GroupOffer> variants) =>
        variants
            .GroupBy(v => string.Join("\u0002", rowDims.Select(d => d.Signature(v))), StringComparer.Ordinal)
            .Select(g => g.ToList())
            .OrderBy(g => string.Join("\u0002", rowDims.Select(d => SortKey(d, g[0]))), StringComparer.Ordinal)
            .ToList();

    private static string SortKey(OfferDim dim, GroupOffer o) =>
        dim.Kind == DimKind.Size ? (dim.SizeOf(o)?.Min ?? int.MaxValue).ToString("D10") : dim.Signature(o);

    // {"Тип поставки": ["электронная"]} -> {"Тип поставки": "электронная"}; long lists cut to 5 values.
    private static JsonObject Common(string commonParamsJson)
    {
        var result = new JsonObject();
        if (JsonNode.Parse(commonParamsJson) is not JsonObject common)
        {
            return result;
        }

        foreach (var (key, value) in common)
        {
            if (value is JsonArray array)
            {
                result[key] = array.Count == 1 ? array[0]?.DeepClone() : new JsonArray(array.Take(5).Select(v => v?.DeepClone()).ToArray());
            }
        }

        return result;
    }

    private static JsonArray ToJson(IEnumerable<object> values) => new(values.Select(ToJsonValue).ToArray());

    private static JsonNode? ToJsonValue(object value) => value switch
    {
        int i => JsonValue.Create(i),
        _ => JsonValue.Create(value.ToString()),
    };

    private static string? Truncate(string? text, int max) =>
        text is null || text.Length <= max ? text : ProductGroupBuilder.Truncate(text, max) + "…";

    public static int Size(JsonNode node) => Encoding.UTF8.GetByteCount(node.ToJsonString(ToolJson.Options));
}
