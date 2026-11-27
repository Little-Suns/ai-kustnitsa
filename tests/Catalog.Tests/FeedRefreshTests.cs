using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using Catalog.Feed;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Testcontainers.PostgreSql;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;

namespace Catalog.Tests;

// Feed refresh from Feed:Url (T-535): a local WireMock stub serves the feed, a real Postgres holds the catalog.
// Every test first loads a baseline catalog, then checks what a refresh does to it.
public sealed class FeedRefreshTests(FeedRefreshFixture fx) : IClassFixture<FeedRefreshFixture>
{
    private const int Baseline = 10;

    [Fact]
    public async Task Refresh_imports_the_downloaded_feed_and_rebuilds_cards()
    {
        await LoadBaselineAsync();
        fx.Serve(FeedRefreshFixture.Feed(12, firstId: 1001));

        var response = await fx.RefreshAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<FeedImportResult>();
        Assert.Equal(12, result!.Offers);
        Assert.Equal(Enumerable.Range(1001, 12).Select(i => (long)i), await fx.OfferIdsAsync());
        Assert.Equal(12, await fx.ScalarAsync("SELECT count(*) FROM catalog.product_groups"));
    }

    [Fact]
    public async Task Download_failure_keeps_the_catalog()
    {
        await LoadBaselineAsync();
        fx.Server.ResetMappings();
        fx.Server.Given(Request.Create().WithPath(FeedRefreshFixture.FeedPath).UsingGet())
            .RespondWith(Response.Create().WithStatusCode(HttpStatusCode.InternalServerError));

        var response = await fx.RefreshAsync();

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        await AssertBaselineKeptAsync();
    }

    [Fact]
    public async Task Broken_feed_keeps_the_catalog()
    {
        await LoadBaselineAsync();
        var xml = FeedRefreshFixture.FeedXml(12, firstId: 1001);
        fx.Serve(FeedRefreshFixture.Gzip(xml[..(xml.Length / 2)]));

        var response = await fx.RefreshAsync();

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        await AssertBaselineKeptAsync();
    }

    [Fact]
    public async Task Feed_much_smaller_than_the_catalog_is_rejected()
    {
        await LoadBaselineAsync();
        fx.Serve(FeedRefreshFixture.Feed(8, firstId: 1001)); // 80% of the current offers

        var response = await fx.RefreshAsync();

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        await AssertBaselineKeptAsync();
    }

    [Fact]
    public async Task Slightly_smaller_feed_is_accepted()
    {
        await LoadBaselineAsync();
        fx.Serve(FeedRefreshFixture.Feed(9, firstId: 1001)); // 90%

        var response = await fx.RefreshAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(9, await fx.ScalarAsync("SELECT count(*) FROM catalog.offers"));
    }

    [Fact]
    public async Task Second_refresh_while_one_downloads_is_409()
    {
        await LoadBaselineAsync();
        fx.Serve(FeedRefreshFixture.Feed(12, firstId: 1001), delay: TimeSpan.FromSeconds(3));
        var requestsBefore = fx.Server.LogEntries.Count();

        var first = fx.RefreshAsync();
        // The first refresh is now waiting for the slow download, before the importer's own gate.
        // (WireMock logs a request only after responding, so the log cannot tell when it arrived.)
        await Task.Delay(TimeSpan.FromSeconds(1));
        var second = await fx.RefreshAsync();

        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await first).StatusCode);
        Assert.Equal(requestsBefore + 1, fx.Server.LogEntries.Count()); // the second one did not download
    }

    [Fact]
    public async Task Download_over_the_size_cap_keeps_the_catalog_and_removes_the_temp_file()
    {
        await LoadBaselineAsync();
        var body = new byte[FeedRefreshFixture.MaxDownloadMegabytes * 1024 * 1024 + 1];
        Random.Shared.NextBytes(body);
        fx.Serve(body);

        var response = await fx.RefreshAsync();

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Contains("MaxDownloadMegabytes", await response.Content.ReadAsStringAsync());
        await AssertBaselineKeptAsync();
        Assert.Empty(Directory.GetFiles(Path.GetTempPath(), "feed-*"));
    }

    [Fact]
    public async Task Last_import_age_comes_from_the_post_import_analyze()
    {
        await LoadBaselineAsync();

        var age = await fx.Services.GetRequiredService<FeedImporter>().LastImportAgeAsync(CancellationToken.None);

        Assert.NotNull(age);
        Assert.InRange(age.Value, TimeSpan.Zero, TimeSpan.FromMinutes(1));
    }

    [Theory]
    [InlineData(null, 2)]          // never imported (or stats reset): soon after startup
    [InlineData(1.0, 23 * 60)]     // imported an hour ago: the rest of the 24 h period
    [InlineData(23.99, 2)]         // the period is almost over: not earlier than the startup delay
    [InlineData(30.0, 2)]          // overdue
    public void First_refresh_waits_for_the_rest_of_the_period(double? hoursSinceImport, int expectedMinutes)
    {
        var delay = FeedRefresher.FirstDelay(
            hoursSinceImport is { } h ? TimeSpan.FromHours(h) : null, TimeSpan.FromHours(24));

        Assert.Equal(TimeSpan.FromMinutes(expectedMinutes), delay);
    }

    private async Task LoadBaselineAsync()
    {
        // Deleted first so the baseline loads whatever the previous test left (the share guard compares with it).
        await fx.ExecuteAsync("DELETE FROM catalog.offers; DELETE FROM catalog.categories;");
        fx.Serve(FeedRefreshFixture.Feed(Baseline, firstId: 1));
        var response = await fx.RefreshAsync();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private async Task AssertBaselineKeptAsync()
    {
        Assert.Equal(Enumerable.Range(1, Baseline).Select(i => (long)i), await fx.OfferIdsAsync());
        Assert.Equal(Baseline, await fx.ScalarAsync("SELECT count(*) FROM catalog.product_groups"));
    }
}

public sealed class FeedRefreshFixture : IAsyncLifetime
{
    public const string FeedPath = "/feeds/Mindbox.yml.gz";
    public const int MaxDownloadMegabytes = 1;

    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("pgvector/pgvector:pg17")
        .WithDatabase("softline")
        .Build();

    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;

    public WireMockServer Server { get; } = WireMockServer.Start();

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("ConnectionStrings:db", _container.GetConnectionString());
            b.UseSetting("Feed:ImportOnStartup", "false");
            b.UseSetting("Feed:Url", Server.Url + FeedPath);
            b.UseSetting("Feed:RefreshHours", "0"); // no scheduled refresh: tests trigger it by hand
            b.UseSetting("Feed:MaxDownloadMegabytes", MaxDownloadMegabytes.ToString());
            b.UseSetting("Search:IndexIntervalSeconds", "3600");
        });
        _client = _factory.CreateClient();
    }

    public IServiceProvider Services => _factory.Services;

    public void Serve(byte[] body, TimeSpan? delay = null)
    {
        Server.ResetMappings();
        // As store.softline.ru: the .gz file itself, labelled Content-Encoding: gzip.
        var response = Response.Create().WithStatusCode(HttpStatusCode.OK).WithHeader("Content-Encoding", "gzip").WithBody(body);
        if (delay is not null)
        {
            response = response.WithDelay(delay.Value);
        }

        Server.Given(Request.Create().WithPath(FeedPath).UsingGet()).RespondWith(response);
    }

    public Task<HttpResponseMessage> RefreshAsync() => _client.PostAsync("/admin/refresh-feed", null);

    public static byte[] Feed(int offers, int firstId) => Gzip(FeedXml(offers, firstId));

    public static string FeedXml(int offers, int firstId)
    {
        var sb = new StringBuilder(
            """
            <?xml version="1.0" encoding="UTF-8"?>
            <yml_catalog date="2026-11-27 10:00">
              <shop>
                <categories><category id="1">Программы</category></categories>
                <offers>

            """);
        for (var id = firstId; id < firstId + offers; id++)
        {
            sb.Append(
                $"""
                      <offer id="{id}" group_id="{id}" available="true">
                        <name>Продукт {id}, лицензия на 1 год</name>
                        <vendor>Вендор</vendor>
                        <price>1000.00</price>
                        <categoryId>1</categoryId>
                      </offer>

                """);
        }

        sb.Append("    </offers>\n  </shop>\n</yml_catalog>\n");
        return sb.ToString();
    }

    public static byte[] Gzip(string text)
    {
        using var ms = new MemoryStream();
        using (var gz = new GZipStream(ms, CompressionLevel.Fastest))
        {
            gz.Write(Encoding.UTF8.GetBytes(text));
        }

        return ms.ToArray();
    }

    public async Task<List<long>> OfferIdsAsync()
    {
        await using var conn = new NpgsqlConnection(_container.GetConnectionString());
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand("SELECT id FROM catalog.offers ORDER BY id", conn);
        await using var r = await cmd.ExecuteReaderAsync();
        var ids = new List<long>();
        while (await r.ReadAsync())
        {
            ids.Add(r.GetInt64(0));
        }

        return ids;
    }

    public async Task<long> ScalarAsync(string sql)
    {
        await using var conn = new NpgsqlConnection(_container.GetConnectionString());
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        return (long)(await cmd.ExecuteScalarAsync())!;
    }

    public async Task ExecuteAsync(string sql)
    {
        await using var conn = new NpgsqlConnection(_container.GetConnectionString());
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
        Server.Stop();
        await _container.DisposeAsync();
    }
}
