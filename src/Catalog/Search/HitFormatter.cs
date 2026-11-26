using System.Globalization;
using System.Text.Json.Nodes;
using Catalog.Feed;

namespace Catalog.Search;

// Compact card view for the model's context: ~400-550 bytes of UTF-8 JSON per hit.
public static class HitFormatter
{
    public const int MaxShortLength = 120;
    public const int MaxVaryingParams = 5;
    public const int MaxValuesShown = 4;
    public const int MaxValueLength = 80;

    // "Почтовые клиенты. Срок действия: 12 мес. • Платформа: Windows": category leaf + shared description.
    public static string? Short(string? categoryPath, string? description)
    {
        var leaf = categoryPath?.Split(ProductGroupBuilder.CategoryPathSeparator).LastOrDefault();
        var text = string.Join(". ", new[] { leaf, description }.Where(s => !string.IsNullOrWhiteSpace(s)));
        return text.Length == 0 ? null : ProductGroupBuilder.Truncate(text, MaxShortLength);
    }

    // {"users_max": [5, 10, ..., 100], "license_type": ["Полная версия", "Продление"]} ->
    // {"users_max": "5–100", "license_type": "Полная версия, Продление"}. Normalized keys first (builder order).
    public static IReadOnlyDictionary<string, string>? Varying(string? varyingParamsJson)
    {
        if (string.IsNullOrWhiteSpace(varyingParamsJson) || JsonNode.Parse(varyingParamsJson) is not JsonObject obj || obj.Count == 0)
        {
            return null;
        }

        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, node) in obj)
        {
            if (result.Count == MaxVaryingParams)
            {
                break;
            }

            if (node is JsonArray values && Summarize(values) is { Length: > 0 } summary)
            {
                result[key] = summary;
            }
        }

        return result.Count == 0 ? null : result;
    }

    // 47808.00 -> 47808 (numeric(14,2) keeps the scale, the JSON would carry ".00").
    public static decimal? Price(decimal? price) =>
        price is { } p ? decimal.Parse(p.ToString("0.##", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture) : null;

    // Numbers: "min–max" when more than MaxValuesShown; strings: first MaxValuesShown and "+N".
    public static string Summarize(JsonArray values)
    {
        var present = values.Where(v => v is not null).Select(v => v!).ToList();
        if (present.Count == 0)
        {
            return "";
        }

        var ints = present.Select(v => v is JsonValue jv && jv.TryGetValue<int>(out var i) ? i : (int?)null).ToList();
        string text;
        if (present.Count > MaxValuesShown && ints.All(i => i is not null))
        {
            text = $"{ints.Min()}–{ints.Max()}";
        }
        else
        {
            text = string.Join(", ", present.Take(MaxValuesShown).Select(v => v.ToString()));
            if (present.Count > MaxValuesShown)
            {
                text += $" +{present.Count - MaxValuesShown}";
            }
        }

        return ProductGroupBuilder.Truncate(text, MaxValueLength);
    }
}
