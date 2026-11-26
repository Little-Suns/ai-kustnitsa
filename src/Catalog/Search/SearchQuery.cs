using System.Text.RegularExpressions;
using Npgsql;
using NpgsqlTypes;

namespace Catalog.Search;

public sealed class SearchValidationException(string message) : Exception(message);

// Validated search request: trimmed query, words for full-text, normalized filters.
public sealed partial record SearchQuery(string Text, IReadOnlyList<string> Words, NormalizedFilters Filters, int Limit)
{
    public const int MaxLimit = 5;
    public const int MaxQueryLength = 500;
    public const int MaxWords = 16;

    public static SearchQuery From(SearchProductsRequest request)
    {
        var text = (request.Query ?? "").Trim();
        if (text.Length == 0)
        {
            throw new SearchValidationException("query is required");
        }

        if (text.Length > MaxQueryLength)
        {
            text = text[..MaxQueryLength];
        }

        var limit = Math.Clamp(request.Limit ?? MaxLimit, 1, MaxLimit);
        var filters = NormalizedFilters.From(request.Filters);
        var words = QueryWords(text);
        if (filters.IsRussian == true)
        {
            words = WithoutOriginWords(words);
        }

        return new SearchQuery(text, words, filters, limit);
    }

    // With the is_russian filter "российский", "отечественный", "аналог" say nothing more: every candidate is Russian,
    // while the words would pull up the few cards that have them in the name ("в реестре российских программ").
    // The embedding still gets the whole query. A query of origin words only keeps them.
    public static IReadOnlyList<string> WithoutOriginWords(IReadOnlyList<string> words)
    {
        var content = words.Where(w => !OriginWordPrefixes.Any(p => w.StartsWith(p, StringComparison.Ordinal)) && w != "рф").ToList();
        return content.Count == 0 ? words : content;
    }

    private static readonly string[] OriginWordPrefixes = ["российск", "росси", "отечествен", "импортозамещ", "аналог"];

    // Lower-cased distinct words; dots/dashes inside a word are kept (versions "8.3", "1с-битрикс", article numbers).
    public static IReadOnlyList<string> QueryWords(string text) =>
        WordRegex().Matches(text.ToLowerInvariant())
            .Select(m => m.Value)
            .Distinct(StringComparer.Ordinal)
            .Take(MaxWords)
            .ToList();

    [GeneratedRegex(@"[\p{L}\p{N}]+(?:[.\-_:+][\p{L}\p{N}]+)*")]
    private static partial Regex WordRegex();
}

public sealed record NormalizedFilters(
    string? Vendor,
    long? CategoryId,
    bool? InRuRegistry,
    string? OrgType,
    string? ProductType,
    bool OnlyAvailable,
    bool? IsRussian = null)
{
    public const string Software = "софт";
    public const string Hardware = "электроника";

    // Default false: the agent also shows cards that cannot be bought online now (without a price, "уточнит менеджер"),
    // otherwise a client asking for a known product would hear "нет такого".
    public const bool OnlyAvailableDefault = false;

    public static NormalizedFilters From(SearchFilters? f) => new(
        Vendor: Blank(f?.Vendor),
        CategoryId: f?.CategoryId,
        InRuRegistry: f?.InRuRegistry,
        OrgType: Blank(f?.OrgType),
        ProductType: ProductTypeOf(f?.ProductType),
        OnlyAvailable: f?.OnlyAvailable ?? OnlyAvailableDefault,
        IsRussian: f?.IsRussian);

    // product_groups.product_type values are "софт" / "электроника"; the model may say it differently.
    public static string? ProductTypeOf(string? value)
    {
        var v = Blank(value)?.ToLowerInvariant();
        return v switch
        {
            null => null,
            "софт" or "software" or "soft" or "по" or "программы" or "программное обеспечение" => Software,
            "электроника" or "hardware" or "железо" or "оборудование" => Hardware,
            _ => throw new SearchValidationException($"product_type must be \"{Software}\" or \"{Hardware}\", got \"{value}\""),
        };
    }

    // SQL conditions over product_groups aliased "g" ("TRUE" when there are none) and their parameters.
    public (string Sql, IReadOnlyList<NpgsqlParameter> Parameters) ToSql()
    {
        var conditions = new List<string>();
        var parameters = new List<NpgsqlParameter>();

        if (Vendor is not null)
        {
            conditions.Add("g.vendor ILIKE @f_vendor ESCAPE '\\'");
            parameters.Add(new NpgsqlParameter("f_vendor", NpgsqlDbType.Text) { Value = $"%{EscapeLike(Vendor)}%" });
        }

        if (CategoryId is { } category)
        {
            // Card category or any of its ancestors (category_ids is root..leaf, GIN-indexed).
            conditions.Add("g.category_ids @> ARRAY[@f_category]::bigint[]");
            parameters.Add(new NpgsqlParameter("f_category", NpgsqlDbType.Bigint) { Value = category });
        }

        if (InRuRegistry is { } registry)
        {
            conditions.Add("g.in_ru_registry = @f_registry");
            parameters.Add(new NpgsqlParameter("f_registry", NpgsqlDbType.Boolean) { Value = registry });
        }

        if (IsRussian is { } russian)
        {
            conditions.Add("g.is_russian = @f_russian");
            parameters.Add(new NpgsqlParameter("f_russian", NpgsqlDbType.Boolean) { Value = russian });
        }

        if (OrgType is not null)
        {
            // A card without org types is not restricted to any type of organization.
            conditions.Add("(cardinality(g.org_types) = 0 OR EXISTS (SELECT 1 FROM unnest(g.org_types) o WHERE lower(o) = lower(@f_org)))");
            parameters.Add(new NpgsqlParameter("f_org", NpgsqlDbType.Text) { Value = OrgType });
        }

        if (ProductType is not null)
        {
            conditions.Add("g.product_type = @f_product_type");
            parameters.Add(new NpgsqlParameter("f_product_type", NpgsqlDbType.Text) { Value = ProductType });
        }

        if (OnlyAvailable)
        {
            conditions.Add("g.available");
        }

        return (conditions.Count == 0 ? "TRUE" : string.Join(" AND ", conditions), parameters);
    }

    private static string EscapeLike(string value) =>
        value.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
