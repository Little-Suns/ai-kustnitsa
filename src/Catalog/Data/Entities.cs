namespace Catalog.Data;

// Category tree from the YML feed (<categories>).
public sealed class Category
{
    public long Id { get; set; }
    public long? ParentId { get; set; }
    public required string Name { get; set; }
}

// One sellable position from the YML feed (<offer>). Offers of one product share GroupId.
public sealed class Offer
{
    public long Id { get; set; }
    public long? GroupId { get; set; }
    public required string Name { get; set; }
    public string? Vendor { get; set; }
    public long? CategoryId { get; set; }
    public string? Url { get; set; }
    public string? Picture { get; set; }

    // 0 for unavailable offers.
    public decimal Price { get; set; }
    public decimal? OldPrice { get; set; }
    public bool Available { get; set; }
    public string? Description { get; set; }
    public string? SalesNotes { get; set; }

    // All <param> as-is: {"name": ["value", ...]} (a param may repeat).
    public required string Params { get; set; }

    // Normalized from params (see Feed/OfferNormalizer); NULL = unknown / "другое или отсутствует".
    public int? UsersMax { get; set; }
    public int? NodesMax { get; set; }
    public int? TermMonths { get; set; }
    public string[] LicenseType { get; set; } = [];
    public string[] OrgType { get; set; } = [];
    public bool InRuRegistry { get; set; }
    public string? Platform { get; set; }
    public string? ProductType { get; set; }
}

// Product card: a family of variants of one product, rebuilt from offers after every feed import
// (Feed/ProductGroupsRebuilder). Search and the agent work with cards, pick_offer picks an offer inside one.
public sealed class ProductGroup
{
    // group_id as text, or "o:<offerId>" for an offer without group_id (each such offer is its own card).
    public required string Key { get; set; }
    public long? GroupId { get; set; }
    public required string Name { get; set; }
    public string? Vendor { get; set; }
    public long? CategoryId { get; set; }

    // Root..leaf, for "category or any subcategory" filters.
    public long[] CategoryIds { get; set; } = [];
    public string? CategoryPath { get; set; }
    public string? Description { get; set; }
    public long[] OfferIds { get; set; } = [];
    public int OfferCount { get; set; }

    // Variants with available && price > 0; prices are over these only, NULL when there are none.
    public int AvailableCount { get; set; }
    public bool Available { get; set; }
    public decimal? PriceMin { get; set; }
    public decimal? PriceMax { get; set; }
    public bool InRuRegistry { get; set; }
    public string? ProductType { get; set; }
    public string[] OrgTypes { get; set; } = [];

    // {"users_max": [5, 10, ...], "license_type": [...], "<raw param>": [...]}; null in a list = some variants lack it.
    public required string VaryingParams { get; set; }

    // Params with the same value in every variant, same shape.
    public required string CommonParams { get; set; }
    public string? Url { get; set; }
    public string? Picture { get; set; }

    // Text for embeddings and full-text search (<= 1500 chars); SearchVector is generated from it.
    public required string SearchText { get; set; }
    public NpgsqlTypes.NpgsqlTsVector SearchVector { get; set; } = null!;
}
