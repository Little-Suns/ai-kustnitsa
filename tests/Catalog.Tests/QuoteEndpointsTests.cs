using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Catalog.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Testcontainers.PostgreSql;

namespace Catalog.Tests;

// The catalog service over a real Postgres with a few offers: regular, registry software, unavailable, no price,
// a node band priced per node, registry technical support sold with VAT. /admin/* requires the token.
public sealed class QuotesFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("pgvector/pgvector:pg17").WithDatabase("softline").Build();
    private WebApplicationFactory<Program> _factory = null!;

    public const string AdminToken = "test-admin-token";

    public HttpClient Client { get; private set; } = null!;

    public async Task<long> CountQuotesAsync()
    {
        using var scope = _factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<CatalogDbContext>().Quotes.LongCountAsync();
    }

    public async Task InitializeAsync()
    {
        await _postgres.StartAsync();
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("ConnectionStrings:db", _postgres.GetConnectionString());
            b.UseSetting("Feed:ImportOnStartup", "false");
            b.UseSetting("Admin:Token", AdminToken);
        });
        Client = _factory.CreateClient();

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
        db.Offers.AddRange(
            Offer(19579, "MDaemon Messaging Server (лицензия на 1 год), 50 пользователей", 120500m, available: true),
            Offer(500, "Astra Linux Special Edition, лицензия на 1 год", 15000m, available: true, registry: true),
            Offer(501, "Kaspersky Endpoint Security, снят с продажи", 9000m, available: false),
            Offer(502, "Microsoft 365 E3, цена по запросу", 0m, available: true),
            Offer(3878, "Kaspersky Security для интернет-шлюзов лицензия для академических учреждений на 2 года. Количество узлов",
                690.30m, available: true, @params: """{"К-во узлов": ["10", "11", "12", "13", "14"]}"""),
            Offer(503172, "Группа Астра DCImanager Infrastructure (обновления и техническая поддержка, с НДС), Сертификат техподдержки и",
                17080m, available: true, registry: true));
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await _factory.DisposeAsync();
        await _postgres.DisposeAsync();
    }

    private static Offer Offer(long id, string name, decimal price, bool available, bool registry = false, string @params = "{}") => new()
    {
        Id = id, Name = name, Price = price, Available = available, InRuRegistry = registry, Params = @params,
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

    // T-534: «Заказчик» as in an order — name, ИНН, КПП (organizers 26.11).
    [Fact]
    public async Task Inn_and_kpp_go_under_the_customer_name_in_the_pdf()
    {
        var response = await quotes.Client.PostAsJsonAsync("/tools/create_quote", new
        {
            items = new[] { new { offer_id = 500, qty = 1 } },
            customer_name = "ООО «Ромашка»", inn = " 7707083893 ", kpp = "773601001", payment = "prepay",
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("quote_id").GetGuid();
        var text = QuoteDocumentTests.PdfText(await (await quotes.Client.GetAsync($"/quotes/{id}.pdf")).Content.ReadAsByteArrayAsync());
        Assert.Contains("ИНН 7707083893, КПП 773601001", text);
    }

    [Theory]
    [InlineData("7707083894", null, "inn")]           // bad checksum
    [InlineData("500100732259", "773601001", "kpp")]  // КПП only for an organization (10-digit ИНН)
    [InlineData("7707083893", "7736", "kpp")]
    public async Task Bad_inn_or_kpp_is_rejected_with_the_field(string inn, string? kpp, string field)
    {
        var response = await quotes.Client.PostAsJsonAsync("/tools/create_quote", new
        {
            items = new[] { new { offer_id = 500, qty = 1 } }, customer_name = "ООО «Ромашка»", inn, kpp, payment = "prepay",
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(field, await response.Content.ReadAsStringAsync());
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
    public async Task Unpriced_and_unknown_positions_are_rejected_one_by_one_priced_out_of_stock_is_not()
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
        // 501 has a price but available=false: sold since 27.11 (organizers), a manager confirms delivery.
        Assert.Equal([2, 3], items.Select(i => i.GetProperty("index").GetInt32()));
        Assert.Contains("нет цены", items[0].GetProperty("reason").GetString());
        Assert.Contains("не найдена", items[1].GetProperty("reason").GetString());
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

    [Fact]
    public async Task Node_band_position_with_qty_outside_the_band_is_rejected()
    {
        var one = await quotes.Client.PostAsJsonAsync("/tools/create_quote",
            new { items = new[] { new { offer_id = 3878, qty = 1 } }, customer_name = "МГУ", payment = "prepay" });

        Assert.Equal(HttpStatusCode.BadRequest, one.StatusCode);
        var reason = (await one.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("items")[0].GetProperty("reason").GetString();
        Assert.Contains("от 10 до 14", reason);

        var twelve = await quotes.Client.PostAsJsonAsync("/tools/create_quote",
            new { items = new[] { new { offer_id = 3878, qty = 12 } }, customer_name = "МГУ", payment = "prepay" });

        Assert.Equal(HttpStatusCode.OK, twelve.StatusCode);
        Assert.Equal(8283.60m, (await twelve.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("total").GetDecimal()); // 690,30 × 12
    }

    [Fact]
    public async Task Registry_technical_support_with_vat_in_its_name_is_not_vat_exempt()
    {
        var response = await quotes.Client.PostAsJsonAsync("/tools/create_quote",
            new { items = new[] { new { offer_id = 503172, qty = 1 } }, customer_name = "ООО «Ромашка»", payment = "prepay" });

        var quote = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(3080m, quote.GetProperty("vat").GetDecimal()); // 17 080 × 22 / 122
        Assert.False(quote.TryGetProperty("vat_note", out _));
        Assert.False(quote.GetProperty("items")[0].TryGetProperty("vat_exempt", out _));
    }

    [Fact]
    public async Task Repeated_create_quote_with_the_same_idempotency_key_returns_the_same_quote()
    {
        var key = "turn-" + Guid.NewGuid().ToString("N");
        var body = new { items = new[] { new { offer_id = 19579, qty = 1 } }, customer_name = "ООО «Ромашка»", payment = "prepay", idempotency_key = key };
        var before = await quotes.CountQuotesAsync();

        // Concurrent retries (the HTTP client retried a POST that actually went through) and a late one.
        var concurrent = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => quotes.Client.PostAsJsonAsync("/tools/create_quote", body)));
        var late = await quotes.Client.PostAsJsonAsync("/tools/create_quote", body);

        var answers = new List<JsonElement>();
        foreach (var response in concurrent.Append(late))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            answers.Add(await response.Content.ReadFromJsonAsync<JsonElement>());
        }

        Assert.Single(answers.Select(a => a.GetProperty("quote_id").GetGuid()).Distinct());
        Assert.Single(answers.Select(a => a.GetProperty("number").GetString()).Distinct());
        Assert.All(answers, a => Assert.Equal(120500m, a.GetProperty("total").GetDecimal()));
        Assert.All(answers, a => Assert.Equal(19579, a.GetProperty("items")[0].GetProperty("offer_id").GetInt64()));
        Assert.Equal(before + 1, await quotes.CountQuotesAsync());

        // Another key is another quote.
        var other = await quotes.Client.PostAsJsonAsync("/tools/create_quote", body with { idempotency_key = key + "-2" });
        Assert.NotEqual(answers[0].GetProperty("quote_id").GetGuid(),
            (await other.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("quote_id").GetGuid());
    }

    [Fact]
    public async Task Too_long_idempotency_key_is_rejected()
    {
        var response = await quotes.Client.PostAsJsonAsync("/tools/create_quote", new
        {
            items = new[] { new { offer_id = 19579, qty = 1 } }, customer_name = "X", payment = "prepay", idempotency_key = new string('k', 201),
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("idempotency_key", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Admin_endpoints_require_the_token()
    {
        var anonymous = await quotes.Client.PostAsync("/admin/rebuild-groups", null);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        var wrong = new HttpRequestMessage(HttpMethod.Post, "/admin/rebuild-groups") { Headers = { { "X-Admin-Token", "nope" } } };
        Assert.Equal(HttpStatusCode.Unauthorized, (await quotes.Client.SendAsync(wrong)).StatusCode);

        var ok = new HttpRequestMessage(HttpMethod.Post, "/admin/rebuild-groups") { Headers = { { "X-Admin-Token", QuotesFixture.AdminToken } } };
        Assert.Equal(HttpStatusCode.OK, (await quotes.Client.SendAsync(ok)).StatusCode);

        // Tools stay open: the agent calls them without the admin token.
        Assert.Equal(HttpStatusCode.NotFound, (await quotes.Client.GetAsync($"/quotes/{Guid.NewGuid()}.pdf")).StatusCode);
    }
}
