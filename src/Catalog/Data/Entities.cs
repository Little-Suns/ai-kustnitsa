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
