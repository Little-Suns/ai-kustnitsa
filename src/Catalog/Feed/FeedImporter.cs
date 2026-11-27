using System.Diagnostics;
using System.Text.Encodings.Web;
using System.Text.Json;
using Catalog.Data;
using Microsoft.Extensions.Options;
using Npgsql;
using NpgsqlTypes;

namespace Catalog.Feed;

public sealed class FeedOptions
{
    public const string Section = "Feed";

    // Path to the YML feed (.xml or .xml.gz).
    public string? Path { get; set; }

    // Import at startup when catalog.offers is empty.
    public bool ImportOnStartup { get; set; } = true;

    // Curated Russian vendors for product_groups.is_russian; relative to the application directory.
    public string RussianVendorsPath { get; set; } = RussianVendors.DefaultPath;

    // Live feed (.yml.gz) for the periodic refresh; empty = off, the catalog stays on Path.
    public string? Url { get; set; }

    // Refresh period; the first refresh runs shortly after startup. 0 = only by hand (POST /admin/refresh-feed).
    public double RefreshHours { get; set; } = 24;

    // Cap of the downloaded (compressed) feed; the live one is ~6 MB.
    public int MaxDownloadMegabytes { get; set; } = 100;
}

public sealed record FeedImportResult(
    int Categories,
    int Offers,
    int Groups,
    int OffersWithoutGroup,
    int AvailableWithPrice,
    int DuplicatesSkipped,
    int ProductGroups,
    double ElapsedSeconds);

public sealed class FeedImportInProgressException() : Exception("Feed import is already running");

public sealed class FeedNotAvailableException(string message) : Exception(message);

// The new feed is much smaller than the current catalog (a truncated or broken upload): the import is rolled back.
public sealed class FeedRejectedException(string message) : Exception(message);

// Full reload of catalog.categories + catalog.offers from the feed in one transaction:
// streaming XmlReader over GZipStream -> Npgsql binary COPY. Idempotent: re-running replaces the data,
// readers keep seeing the old catalog until commit.
public sealed class FeedImporter(IConfiguration configuration, IOptions<FeedOptions> options, ILogger<FeedImporter> logger)
{
    private const string Categories = CatalogDbContext.Schema + ".categories";
    private const string Offers = CatalogDbContext.Schema + ".offers";
    private const string ProductGroups = CatalogDbContext.Schema + ".product_groups";

    // Arbitrary constant: serializes imports across service instances.
    private const long AdvisoryLockKey = 494_494;

    internal static readonly JsonSerializerOptions JsonOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly SemaphoreSlim _gate = new(1, 1);

    public bool IsRunning => _gate.CurrentCount == 0;

    public string? FeedPath => options.Value.Path;

    // Time since the last import: it runs a manual ANALYZE of offers after commit, autovacuum sets last_autoanalyze
    // instead. Null when unknown (no import yet, statistics reset after a crash).
    public async Task<TimeSpan?> LastImportAgeAsync(CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            "SELECT now() - last_analyze FROM pg_stat_user_tables WHERE schemaname = @schema AND relname = 'offers'", conn);
        cmd.Parameters.AddWithValue("schema", CatalogDbContext.Schema);
        return await cmd.ExecuteScalarAsync(ct) is TimeSpan age ? age : null;
    }

    public async Task<bool> HasOffersAsync(CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct);
        await using var cmd = new NpgsqlCommand($"SELECT EXISTS (SELECT 1 FROM {Offers})", conn);
        return (bool)(await cmd.ExecuteScalarAsync(ct))!;
    }

    public Task<FeedImportResult> ImportAsync(CancellationToken ct)
    {
        var path = options.Value.Path;
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new FeedNotAvailableException($"{FeedOptions.Section}:Path is not configured");
        }

        return ImportAsync(path, minOfferShare: 0, ct);
    }

    // minOfferShare > 0: roll back unless the new feed has at least this share of the current offers (and at least one).
    public async Task<FeedImportResult> ImportAsync(string path, double minOfferShare, CancellationToken ct)
    {
        if (!File.Exists(path))
        {
            throw new FeedNotAvailableException($"Feed file not found: {path}");
        }

        if (!await _gate.WaitAsync(0, ct))
        {
            throw new FeedImportInProgressException();
        }

        try
        {
            logger.LogInformation("Feed import started from {Path}", path);
            var sw = Stopwatch.StartNew();

            await using var conn = await OpenAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);

            await ExecuteAsync(conn, tx, $"SELECT pg_advisory_xact_lock({AdvisoryLockKey})", ct);
            var before = minOfferShare > 0 ? await CountOffersAsync(conn, tx, ct) : 0;
            // DELETE, not TRUNCATE: TRUNCATE takes ACCESS EXCLUSIVE and would block catalog readers for the whole import.
            await ExecuteAsync(conn, tx, $"DELETE FROM {Offers}; DELETE FROM {Categories};", ct);

            var duplicates = 0;
            await using (var stream = YmlFeedReader.OpenFile(path))
            {
                duplicates = await CopyAsync(conn, YmlFeedReader.Read(stream), ct);
            }

            if (minOfferShare > 0)
            {
                var after = await CountOffersAsync(conn, tx, ct);
                if (after == 0 || after < before * minOfferShare)
                {
                    // Thrown inside the transaction: disposing it rolls back, readers keep the current catalog.
                    throw new FeedRejectedException(
                        $"Feed has {after} offers, the catalog has {before}: below {minOfferShare * 100:0}%, catalog kept");
                }
            }

            // Same transaction: readers never see new offers with stale cards.
            var cards = await ProductGroupsRebuilder.RebuildAsync(conn, tx, LoadRussianVendors(), ct);

            // Counted before commit: nothing after the commit may fail the call, the new catalog is already live.
            var result = await CountAsync(conn, tx, duplicates, cards, ct);
            await tx.CommitAsync(ct);
            try
            {
                // Also the import timestamp: pg_stat_user_tables.last_analyze of offers (LastImportAgeAsync).
                await ExecuteAsync(conn, null, $"ANALYZE {Categories}; ANALYZE {Offers}; ANALYZE {ProductGroups};", ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "ANALYZE after the feed import failed, the import itself is committed");
            }

            result = result with { ElapsedSeconds = Math.Round(sw.Elapsed.TotalSeconds, 1) };
            logger.LogInformation(
                "Feed import done in {Elapsed:F1}s: {Categories} categories, {Offers} offers, {Groups} distinct group_id " +
                "(+{WithoutGroup} offers without group_id), {AvailableWithPrice} available with price > 0, {Duplicates} duplicate ids skipped, " +
                "{Cards} product cards",
                result.ElapsedSeconds, result.Categories, result.Offers, result.Groups, result.OffersWithoutGroup,
                result.AvailableWithPrice, result.DuplicatesSkipped, result.ProductGroups);
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    // Read on every rebuild: an edited list applies with /admin/rebuild-groups, no restart. Without the file cards are
    // still Russian by the registry flag and registry mentions in names.
    private RussianVendors LoadRussianVendors()
    {
        try
        {
            var vendors = RussianVendors.Load(options.Value.RussianVendorsPath);
            logger.LogInformation("Russian vendors list: {Count} vendors", vendors.Count);
            return vendors;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Russian vendors list is not available, is_russian uses the registry flag and names only");
            return RussianVendors.Empty;
        }
    }

    // Rebuilds catalog.product_groups from the offers already in the database (no feed read).
    public async Task<int> RebuildGroupsAsync(CancellationToken ct)
    {
        if (!await _gate.WaitAsync(0, ct))
        {
            throw new FeedImportInProgressException();
        }

        try
        {
            var sw = Stopwatch.StartNew();
            await using var conn = await OpenAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            await ExecuteAsync(conn, tx, $"SELECT pg_advisory_xact_lock({AdvisoryLockKey})", ct);
            var cards = await ProductGroupsRebuilder.RebuildAsync(conn, tx, LoadRussianVendors(), ct);
            await tx.CommitAsync(ct);
            await ExecuteAsync(conn, null, $"ANALYZE {ProductGroups};", ct);
            logger.LogInformation("Product cards rebuilt in {Elapsed:F1}s: {Cards} cards", sw.Elapsed.TotalSeconds, cards);
            return cards;
        }
        finally
        {
            _gate.Release();
        }
    }

    // Categories precede offers in YML, so one pass: COPY categories until the first offer, then COPY offers.
    private async Task<int> CopyAsync(NpgsqlConnection conn, IEnumerable<FeedEntry> entries, CancellationToken ct)
    {
        var categoryIds = new HashSet<long>();
        var offerIds = new HashSet<long>();
        var duplicates = 0;
        NpgsqlBinaryImporter? categories = await conn.BeginBinaryImportAsync(
            $"COPY {Categories} (id, parent_id, name) FROM STDIN (FORMAT BINARY)", ct);
        NpgsqlBinaryImporter? offers = null;

        try
        {
            foreach (var entry in entries)
            {
                switch (entry)
                {
                    case FeedCategory c when categories is not null:
                        if (!categoryIds.Add(c.Id))
                        {
                            duplicates++;
                            continue;
                        }

                        await categories.StartRowAsync(ct);
                        await categories.WriteAsync(c.Id, NpgsqlDbType.Bigint, ct);
                        await WriteNullableAsync(categories, c.ParentId, NpgsqlDbType.Bigint, ct);
                        await categories.WriteAsync(c.Name, NpgsqlDbType.Text, ct);
                        break;

                    case FeedCategory c:
                        logger.LogWarning("Category {Id} after offers ignored", c.Id);
                        break;

                    case FeedOffer o:
                        if (offers is null)
                        {
                            // Complete + dispose: the connection stays busy until the importer is disposed.
                            await CompleteAsync(categories, ct);
                            if (categories is not null) await categories.DisposeAsync();
                            categories = null;
                            offers = await conn.BeginBinaryImportAsync(
                                $"COPY {Offers} ({OfferColumns}) FROM STDIN (FORMAT BINARY)", ct);
                        }

                        if (!offerIds.Add(o.Id))
                        {
                            duplicates++;
                            continue;
                        }

                        await WriteOfferAsync(offers, o, ct);
                        break;
                }
            }

            await CompleteAsync(categories, ct);
            await CompleteAsync(offers, ct);
            return duplicates;
        }
        finally
        {
            if (categories is not null) await categories.DisposeAsync();
            if (offers is not null) await offers.DisposeAsync();
        }
    }

    private const string OfferColumns =
        "id, group_id, name, vendor, category_id, url, picture, price, old_price, available, description, sales_notes, " +
        "params, users_max, nodes_max, term_months, license_type, org_type, in_ru_registry, platform, product_type";

    private static async Task WriteOfferAsync(NpgsqlBinaryImporter w, FeedOffer o, CancellationToken ct)
    {
        var n = OfferNormalizer.Normalize(o.Name, o.Params);

        await w.StartRowAsync(ct);
        await w.WriteAsync(o.Id, NpgsqlDbType.Bigint, ct);
        await WriteNullableAsync(w, o.GroupId, NpgsqlDbType.Bigint, ct);
        await w.WriteAsync(o.Name, NpgsqlDbType.Text, ct);
        await WriteNullableAsync(w, o.Vendor, NpgsqlDbType.Text, ct);
        await WriteNullableAsync(w, o.CategoryId, NpgsqlDbType.Bigint, ct);
        await WriteNullableAsync(w, o.Url, NpgsqlDbType.Text, ct);
        await WriteNullableAsync(w, o.Picture, NpgsqlDbType.Text, ct);
        await w.WriteAsync(o.Price, NpgsqlDbType.Numeric, ct);
        await WriteNullableAsync(w, o.OldPrice, NpgsqlDbType.Numeric, ct);
        await w.WriteAsync(o.Available, NpgsqlDbType.Boolean, ct);
        await WriteNullableAsync(w, o.Description, NpgsqlDbType.Text, ct);
        await WriteNullableAsync(w, o.SalesNotes, NpgsqlDbType.Text, ct);
        await w.WriteAsync(ParamsToJson(o.Params), NpgsqlDbType.Jsonb, ct);
        await WriteNullableAsync(w, n.UsersMax, NpgsqlDbType.Integer, ct);
        await WriteNullableAsync(w, n.NodesMax, NpgsqlDbType.Integer, ct);
        await WriteNullableAsync(w, n.TermMonths, NpgsqlDbType.Integer, ct);
        await w.WriteAsync(n.LicenseType, NpgsqlDbType.Array | NpgsqlDbType.Text, ct);
        await w.WriteAsync(n.OrgType, NpgsqlDbType.Array | NpgsqlDbType.Text, ct);
        await w.WriteAsync(n.InRuRegistry, NpgsqlDbType.Boolean, ct);
        await WriteNullableAsync(w, n.Platform, NpgsqlDbType.Text, ct);
        await WriteNullableAsync(w, n.ProductType, NpgsqlDbType.Text, ct);
    }

    // {"Язык интерфейса": ["Русская версия", "Мультиязычный"], ...}, values as in the feed.
    public static string ParamsToJson(IReadOnlyList<KeyValuePair<string, string>> parameters)
    {
        var grouped = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var (key, value) in parameters)
        {
            if (!grouped.TryGetValue(key, out var values))
            {
                grouped[key] = values = [];
            }

            values.Add(value);
        }

        return JsonSerializer.Serialize(grouped, JsonOptions);
    }

    private static async Task WriteNullableAsync<T>(NpgsqlBinaryImporter w, T? value, NpgsqlDbType type, CancellationToken ct)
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

    private static async Task WriteNullableAsync(NpgsqlBinaryImporter w, string? value, NpgsqlDbType type, CancellationToken ct)
    {
        if (value is null)
        {
            await w.WriteNullAsync(ct);
        }
        else
        {
            await w.WriteAsync(value, type, ct);
        }
    }

    private static async Task CompleteAsync(NpgsqlBinaryImporter? importer, CancellationToken ct)
    {
        if (importer is not null)
        {
            await importer.CompleteAsync(ct);
        }
    }

    private static async Task<FeedImportResult> CountAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, int duplicates, int cards, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(
            $"""
             SELECT (SELECT count(*) FROM {Categories}),
                    count(*),
                    count(DISTINCT group_id),
                    count(*) FILTER (WHERE group_id IS NULL),
                    count(*) FILTER (WHERE available AND price > 0)
             FROM {Offers}
             """, conn, tx);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        await r.ReadAsync(ct);
        return new FeedImportResult(
            Categories: (int)r.GetInt64(0),
            Offers: (int)r.GetInt64(1),
            Groups: (int)r.GetInt64(2),
            OffersWithoutGroup: (int)r.GetInt64(3),
            AvailableWithPrice: (int)r.GetInt64(4),
            DuplicatesSkipped: duplicates,
            ProductGroups: cards,
            ElapsedSeconds: 0);
    }

    private async Task<NpgsqlConnection> OpenAsync(CancellationToken ct)
    {
        var connectionString = configuration.GetConnectionString(DatabaseExtensions.ConnectionName)
            ?? throw new InvalidOperationException($"ConnectionStrings:{DatabaseExtensions.ConnectionName} is not configured");
        var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        return conn;
    }

    private static async Task<long> CountOffersAsync(NpgsqlConnection conn, NpgsqlTransaction tx, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand($"SELECT count(*) FROM {Offers}", conn, tx) { CommandTimeout = 0 };
        return (long)(await cmd.ExecuteScalarAsync(ct))!;
    }

    private static async Task ExecuteAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, string sql, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(sql, conn, tx) { CommandTimeout = 0 };
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
