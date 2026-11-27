using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using Catalog.Feed;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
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
            b.UseSetting("Search:IndexIntervalSeconds", "3600");
        });
        _client = _factory.CreateClient();
    }

    public void Serve(byte[] body)
    {
        Server.ResetMappings();
        Server.Given(Request.Create().WithPath(FeedPath).UsingGet())
            // As store.softline.ru: the .gz file itself, labelled Content-Encoding: gzip.
            .RespondWith(Response.Create().WithStatusCode(HttpStatusCode.OK).WithHeader("Content-Encoding", "gzip").WithBody(body));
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
