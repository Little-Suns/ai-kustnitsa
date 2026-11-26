using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Catalog.Data;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Testcontainers.PostgreSql;

namespace Catalog.Tests;

// The catalog service over a real Postgres with a few offers: regular, registry software, unavailable, no price.
public sealed class QuotesFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("pgvector/pgvector:pg17").WithDatabase("softline").Build();
    private WebApplicationFactory<Program> _factory = null!;

    public HttpClient Client { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        await _postgres.StartAsync();
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("ConnectionStrings:db", _postgres.GetConnectionString());
            b.UseSetting("Feed:ImportOnStartup", "false");
        });
        Client = _factory.CreateClient();

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
        db.Offers.AddRange(
            Offer(19579, "MDaemon Messaging Server (лицензия на 1 год), 50 пользователей", 120500m, available: true),
            Offer(500, "Astra Linux Special Edition, лицензия на 1 год", 15000m, available: true, registry: true),
            Offer(501, "Kaspersky Endpoint Security, снят с продажи", 9000m, available: false),
            Offer(502, "Microsoft 365 E3, цена по запросу", 0m, available: true));
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await _factory.DisposeAsync();
        await _postgres.DisposeAsync();
    }

    private static Offer Offer(long id, string name, decimal price, bool available, bool registry = false) => new()
    {
        Id = id, Name = name, Price = price, Available = available, InRuRegistry = registry, Params = "{}",
    };
}

public sealed class QuoteEndpointsTests(QuotesFixture quotes) : IClassFixture<QuotesFixture>
{
    [Fact]
    public async Task Create_quote_sums_lines_counts_vat_and_serves_the_pdf()
    {
        var response = await quotes.Client.PostAsJsonAsync("/tools/create_quote", new
        {
            items = new object[] { new { offer_id = 19579, qty = 1 }, new { offer_id = "500", qty = 2 } },
            customer_name = "ООО «Ромашка»",
            payment = "prepay",
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var quote = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("created", quote.GetProperty("status").GetString());
        Assert.Equal(150500m, quote.GetProperty("total").GetDecimal()); // 120 500 × 1 + 15 000 × 2
        Assert.Equal(21729.51m, quote.GetProperty("vat").GetDecimal()); // 120 500 × 22 / 122; Astra Linux — без НДС
        var number = quote.GetProperty("number").GetString()!;
        Assert.Matches(@"^КП-\d{8}-\d{4}$", number);
        var id = quote.GetProperty("quote_id").GetGuid();
        Assert.Equal($"/api/quotes/{id}.pdf", quote.GetProperty("url").GetString());
        var validUntil = DateOnly.Parse(quote.GetProperty("valid_until").GetString()!);
        Assert.Equal(DateOnly.ParseExact(number[3..11], "yyyyMMdd").AddDays(10), validUntil);
        var lines = quote.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(21729.51m, lines[0].GetProperty("vat").GetDecimal());
        Assert.True(lines[1].GetProperty("vat_exempt").GetBoolean());

        var pdf = await quotes.Client.GetAsync($"/quotes/{id}.pdf");
        Assert.Equal(HttpStatusCode.OK, pdf.StatusCode);
        Assert.Equal("application/pdf", pdf.Content.Headers.ContentType?.MediaType);
        Assert.Equal("inline", pdf.Content.Headers.ContentDisposition?.DispositionType);
        var text = QuoteDocumentTests.PdfText(await pdf.Content.ReadAsByteArrayAsync());
        Assert.Contains(number, text);
        Assert.Contains("Предоплата", text);
        Assert.Contains("Ромашка", text);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(text, "119021")); // address from appsettings, once
    }

    [Fact]
    public async Task Numbers_go_up()
    {
        var first = await CreateAsync();
        var second = await CreateAsync();

        Assert.True(string.CompareOrdinal(second, first) > 0, $"{second} > {first}");

        async Task<string> CreateAsync()
        {
            var response = await quotes.Client.PostAsJsonAsync("/tools/create_quote",
                new { items = new[] { new { offer_id = 500, qty = 1 } }, customer_name = "ИП Иванов", payment = "postpay" });
            return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("number").GetString()!;
        }
    }

    [Fact]
    public async Task Unavailable_unpriced_and_unknown_positions_are_rejected_one_by_one()
    {
        var response = await quotes.Client.PostAsJsonAsync("/tools/create_quote", new
        {
            items = new[]
            {
                new { offer_id = 19579, qty = 1 }, new { offer_id = 501, qty = 1 }, new { offer_id = 502, qty = 1 },
                new { offer_id = 777777, qty = 1 },
            },
            customer_name = "ООО «Ромашка»",
            payment = "postpay",
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("invalid", body.GetProperty("status").GetString());
        var items = body.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal([1, 2, 3], items.Select(i => i.GetProperty("index").GetInt32()));
        Assert.Contains("недоступна", items[0].GetProperty("reason").GetString());
        Assert.Contains("нет цены", items[1].GetProperty("reason").GetString());
        Assert.Contains("не найдена", items[2].GetProperty("reason").GetString());
    }

    [Theory]
    [InlineData("""{"items":[{"offer_id":19579,"qty":1}],"payment":"prepay"}""", "customer_name")]
    [InlineData("""{"items":[{"offer_id":19579,"qty":1}],"customer_name":"X","payment":"cash"}""", "payment")]
    [InlineData("""{"items":[],"customer_name":"X","payment":"prepay"}""", "items")]
    [InlineData("""{"items":[{"offer_id":19579,"qty":0}],"customer_name":"X","payment":"prepay"}""", "qty")]
    public async Task Bad_requests_say_what_is_wrong(string json, string field)
    {
        var response = await quotes.Client.PostAsync("/tools/create_quote",
            new StringContent(json, System.Text.Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(field, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Unknown_quote_is_404()
    {
        var response = await quotes.Client.GetAsync($"/quotes/{Guid.NewGuid()}.pdf");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
