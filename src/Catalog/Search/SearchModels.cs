using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Catalog.Search;

public sealed class ProductSearchOptions
{
    public const string Section = "Search";

    // Candidates taken from each ranker (full-text, vector) before fusion.
    public int CandidateLimit { get; set; } = 50;

    // RRF constant: score = sum 1 / (k + rank).
    public int RrfK { get; set; } = 60;

    // Fused score multiplier of cards without sellable variants: still found, but a sellable equal match wins.
    public double UnavailablePenalty { get; set; } = 0.8;

    // Budget for embedding the query; on timeout or error the search falls back to full-text only.
    public int QueryEmbeddingTimeoutSeconds { get; set; } = 5;

    // How often the background indexer looks for cards with a changed search_text.
    public int IndexIntervalSeconds { get; set; } = 60;

    // Cards embedded per round (the generator splits them into Llm:EmbeddingBatchSize requests).
    public int IndexBatchSize { get; set; } = 256;
}

// POST /tools/search_products body. Property names are snake_case: this is a tool for the model.
public sealed record SearchProductsRequest(
    [property: JsonPropertyName("query")] string? Query,
    [property: JsonPropertyName("filters")] SearchFilters? Filters,
    [property: JsonPropertyName("limit")] int? Limit);

public sealed record SearchFilters(
    [property: JsonPropertyName("vendor")] string? Vendor = null,
    [property: JsonPropertyName("category_id")] long? CategoryId = null,
    [property: JsonPropertyName("in_ru_registry")] bool? InRuRegistry = null,
    // "российский аналог": registry flag, registry mention in names or a vendor from the curated list.
    [property: JsonPropertyName("is_russian")] bool? IsRussian = null,
    [property: JsonPropertyName("org_type")] string? OrgType = null,
    [property: JsonPropertyName("product_type")] string? ProductType = null,
    [property: JsonPropertyName("only_available")] bool? OnlyAvailable = null);

public sealed record SearchProductsResponse(
    // "hybrid" (full-text + vectors) or "fulltext" (no embeddings model / index / query embedding failed).
    [property: JsonPropertyName("mode")] string Mode,
    [property: JsonPropertyName("results")] IReadOnlyList<SearchProductHit> Results);

public sealed record SearchProductHit(
    // Card key: group_id as text, or "o:<offerId>" for a single offer without group_id. Input of get_product / pick_offer.
    [property: JsonPropertyName("group_id")] string GroupId,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("vendor")] string? Vendor,
    [property: JsonPropertyName("short")] string? Short,
    // null when the card has no available variant with price > 0: the agent must not name a price then.
    [property: JsonPropertyName("price_min")] decimal? PriceMin,
    [property: JsonPropertyName("price_max")] decimal? PriceMax,
    [property: JsonPropertyName("available")] bool Available,
    [property: JsonPropertyName("in_ru_registry")] bool InRuRegistry,
    [property: JsonPropertyName("is_russian")] bool IsRussian,
    // Why the card is Russian: "registry" | "name" | "vendor_list"; omitted for non-Russian cards.
    [property: JsonPropertyName("russian_sources"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? RussianSources,
    // Omitted when variants do not differ (single offer).
    [property: JsonPropertyName("varying_params"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, string>? VaryingParams,
    [property: JsonPropertyName("url")] string? Url);

public static class SearchJson
{
    // Cyrillic as-is: escaped \uXXXX would triple the size in the model's context.
    public static readonly JsonSerializerOptions Options = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
}
