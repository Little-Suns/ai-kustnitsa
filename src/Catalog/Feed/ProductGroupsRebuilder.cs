using System.Text.Json;
using Catalog.Data;
using Npgsql;
using NpgsqlTypes;

namespace Catalog.Feed;

// Rebuilds catalog.product_groups from catalog.offers inside the caller's transaction:
// offers streamed ordered by group -> ProductGroupBuilder -> binary COPY.
public static class ProductGroupsRebuilder
{
    private const string Groups = CatalogDbContext.Schema + ".product_groups";
    private const string Offers = CatalogDbContext.Schema + ".offers";
    private const string Categories = CatalogDbContext.Schema + ".categories";

    private const string GroupColumns =
        "key, group_id, name, vendor, category_id, category_ids, category_path, description, offer_ids, offer_count, " +
        "available_count, available, price_min, price_max, in_ru_registry, product_type, org_types, varying_params, " +
        "common_params, url, picture, search_text, name_terms, codes, is_russian, russian_sources";

    public static async Task<int> RebuildAsync(NpgsqlConnection conn, NpgsqlTransaction tx, RussianVendors russianVendors, CancellationToken ct)
    {
        var categories = await LoadCategoriesAsync(conn, tx, ct);
        var cards = await BuildCardsAsync(conn, tx, categories, russianVendors, ct);

        await using (var delete = new NpgsqlCommand($"DELETE FROM {Groups}", conn, tx) { CommandTimeout = 0 })
        {
            await delete.ExecuteNonQueryAsync(ct);
        }

        await using var w = await conn.BeginBinaryImportAsync($"COPY {Groups} ({GroupColumns}) FROM STDIN (FORMAT BINARY)", ct);
        foreach (var c in cards)
        {
            await w.StartRowAsync(ct);
            await w.WriteAsync(c.Key, NpgsqlDbType.Text, ct);
            await WriteAsync(w, c.GroupId, NpgsqlDbType.Bigint, ct);
            await w.WriteAsync(c.Name, NpgsqlDbType.Text, ct);
            await WriteAsync(w, c.Vendor, ct);
            await WriteAsync(w, c.CategoryId, NpgsqlDbType.Bigint, ct);
            await w.WriteAsync(c.CategoryIds, NpgsqlDbType.Array | NpgsqlDbType.Bigint, ct);
            await WriteAsync(w, c.CategoryPath, ct);
            await WriteAsync(w, c.Description, ct);
            await w.WriteAsync(c.OfferIds, NpgsqlDbType.Array | NpgsqlDbType.Bigint, ct);
            await w.WriteAsync(c.OfferIds.Length, NpgsqlDbType.Integer, ct);
            await w.WriteAsync(c.AvailableCount, NpgsqlDbType.Integer, ct);
            await w.WriteAsync(c.Available, NpgsqlDbType.Boolean, ct);
            await WriteAsync(w, c.PriceMin, NpgsqlDbType.Numeric, ct);
            await WriteAsync(w, c.PriceMax, NpgsqlDbType.Numeric, ct);
            await w.WriteAsync(c.InRuRegistry, NpgsqlDbType.Boolean, ct);
            await WriteAsync(w, c.ProductType, ct);
            await w.WriteAsync(c.OrgTypes, NpgsqlDbType.Array | NpgsqlDbType.Text, ct);
            await w.WriteAsync(c.VaryingParams.ToJsonString(FeedImporter.JsonOptions), NpgsqlDbType.Jsonb, ct);
            await w.WriteAsync(c.CommonParams.ToJsonString(FeedImporter.JsonOptions), NpgsqlDbType.Jsonb, ct);
            await WriteAsync(w, c.Url, ct);
            await WriteAsync(w, c.Picture, ct);
            await w.WriteAsync(c.SearchText, NpgsqlDbType.Text, ct);
            await w.WriteAsync(c.NameTerms, NpgsqlDbType.Text, ct);
            await w.WriteAsync(c.Codes, NpgsqlDbType.Text, ct);
            await w.WriteAsync(c.IsRussian, NpgsqlDbType.Boolean, ct);
            await w.WriteAsync(c.RussianSources ?? [], NpgsqlDbType.Array | NpgsqlDbType.Text, ct);
        }

        await w.CompleteAsync(ct);
        return cards.Count;
    }

    private static async Task<Dictionary<long, CategoryNode>> LoadCategoriesAsync(NpgsqlConnection conn, NpgsqlTransaction tx, CancellationToken ct)
    {
        var categories = new Dictionary<long, CategoryNode>();
        await using var cmd = new NpgsqlCommand($"SELECT id, parent_id, name FROM {Categories}", conn, tx);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            categories[r.GetInt64(0)] = new CategoryNode(r.IsDBNull(1) ? null : r.GetInt64(1), r.GetString(2));
        }

        return categories;
    }

    // Offers ordered by group_id (NULLs last, each NULL-group offer is its own card) -> one card per run.
    private static async Task<List<ProductGroupCard>> BuildCardsAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, IReadOnlyDictionary<long, CategoryNode> categories, RussianVendors russianVendors,
        CancellationToken ct)
    {
        var cards = new List<ProductGroupCard>();
        var batch = new List<GroupOffer>();
        long? batchGroup = null;

        await using var cmd = new NpgsqlCommand(
            $"""
             SELECT id, group_id, name, vendor, category_id, url, picture, price, available, description, params::text,
                    users_max, nodes_max, term_months, license_type, org_type, in_ru_registry, platform, product_type
             FROM {Offers}
             ORDER BY group_id NULLS LAST, id
             """, conn, tx) { CommandTimeout = 0 };
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            long? groupId = r.IsDBNull(1) ? null : r.GetInt64(1);
            if (batch.Count > 0 && (groupId is null || groupId != batchGroup))
            {
                cards.Add(ProductGroupBuilder.Build(batchGroup, batch, categories, russianVendors));
                batch = [];
            }

            batchGroup = groupId;
            batch.Add(new GroupOffer(
                Id: r.GetInt64(0),
                Name: r.GetString(2),
                Vendor: r.IsDBNull(3) ? null : r.GetString(3),
                CategoryId: r.IsDBNull(4) ? null : r.GetInt64(4),
                Url: r.IsDBNull(5) ? null : r.GetString(5),
                Picture: r.IsDBNull(6) ? null : r.GetString(6),
                Price: r.GetDecimal(7),
                Available: r.GetBoolean(8),
                Description: r.IsDBNull(9) ? null : r.GetString(9),
                Params: ParseParams(r.GetString(10)),
                UsersMax: r.IsDBNull(11) ? null : r.GetInt32(11),
                NodesMax: r.IsDBNull(12) ? null : r.GetInt32(12),
                TermMonths: r.IsDBNull(13) ? null : r.GetInt32(13),
                LicenseType: r.GetFieldValue<string[]>(14),
                OrgType: r.GetFieldValue<string[]>(15),
                InRuRegistry: r.GetBoolean(16),
                Platform: r.IsDBNull(17) ? null : r.GetString(17),
                ProductType: r.IsDBNull(18) ? null : r.GetString(18)));
        }

        if (batch.Count > 0)
        {
            cards.Add(ProductGroupBuilder.Build(batchGroup, batch, categories, russianVendors));
        }

        return cards;
    }

    public static IReadOnlyDictionary<string, IReadOnlyList<string>> ParseParams(string json) =>
        JsonSerializer.Deserialize<Dictionary<string, List<string>>>(json)?
            .ToDictionary(kv => kv.Key, kv => (IReadOnlyList<string>)kv.Value, StringComparer.Ordinal)
        ?? new Dictionary<string, IReadOnlyList<string>>();

    private static async Task WriteAsync<T>(NpgsqlBinaryImporter w, T? value, NpgsqlDbType type, CancellationToken ct)
        where T : struct
    {
        if (value is null)
        {
            await w.WriteNullAsync(ct);
        }
        else
        {
            await w.WriteAsync(value.Value, type, ct);
        }
    }

    private static async Task WriteAsync(NpgsqlBinaryImporter w, string? value, CancellationToken ct)
    {
        if (value is null)
        {
            await w.WriteNullAsync(ct);
        }
        else
        {
            await w.WriteAsync(value, NpgsqlDbType.Text, ct);
        }
    }
}
