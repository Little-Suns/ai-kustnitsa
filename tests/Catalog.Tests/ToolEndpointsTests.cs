using System.Net.Http.Json;
using System.Text.Json;
using Catalog.Data;
using Catalog.Feed;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Catalog.Tests;

// The catalog service over a real Postgres (same image as the stand) seeded with a small MDaemon card; requires Docker.
public sealed class ToolsFixture : IAsyncLifetime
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
        await SeedAsync();
    }

    public async Task DisposeAsync()
    {
        await _factory.DisposeAsync();
        await _postgres.DisposeAsync();
    }

    private async Task SeedAsync()
    {
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
            db.Categories.Add(new Category { Id = 1, Name = "Почтовые серверы" });
            long id = 100;
            foreach (var users in new[] { 5, 10, 50, 60 })
            {
                db.Offers.Add(MDaemon(id++, users, "Полная версия", "лицензия", 1000m * users));
                db.Offers.Add(MDaemon(id++, users, "Продление", "продление", users == 60 ? 0 : 500m * users));
            }

            db.Offers.Add(new Offer
            {
                Id = 900, Name = "Кабель HDMI 2 м", Price = 350, Available = true, Params = "{}", CategoryId = 1,
                Url = "https://store.softline.ru/cable/-900/",
            });
            db.Offers.Add(new Offer
            {
                Id = 901, Name = "Кабель USB-C 1 м", Price = 490, Available = false, Params = "{}", CategoryId = 1,
                Url = "https://store.softline.ru/cable/-901/",
            });
            await db.SaveChangesAsync();
        }

        await using var conn = new NpgsqlConnection(_postgres.GetConnectionString());
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await ProductGroupsRebuilder.RebuildAsync(conn, tx, RussianVendors.Empty, CancellationToken.None);
        await tx.CommitAsync();
    }

    private static Offer MDaemon(long id, int users, string license, string kind, decimal price) => new()
    {
        Id = id,
        GroupId = 16940,
        Name = $"MDaemon Messaging Server ({kind} на 1 год), {users} пользователей",
        Vendor = "MDaemon Technologies, Ltd.",
        CategoryId = 1,
        Url = $"https://store.softline.ru/mdaemon/-{id}/",
        Price = price,
        Available = true,
        Params = """{"Тип поставки": ["электронная"]}""",
        UsersMax = users,
        TermMonths = 12,
        LicenseType = [license],
        OrgType = ["Коммерческая"],
    };

}

// get_product / pick_offer over HTTP.
public sealed class ToolEndpointsTests(ToolsFixture tools) : IClassFixture<ToolsFixture>
{
    private async Task<JsonElement> PostAsync(string tool, object body)
    {
        var response = await tools.Client.PostAsJsonAsync($"/tools/{tool}", body);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    [Fact]
    public async Task Pick_offer_goes_from_need_to_match_with_price_from_offers()
    {
        var need = await PostAsync("pick_offer", new { key = "16940" });
        Assert.Equal("need", need.GetProperty("status").GetString());
        Assert.Equal(["license_type", "users"], need.GetProperty("need").EnumerateArray().Select(p => p.GetProperty("param").GetString()));

        var match = await PostAsync("pick_offer", new { key = "16940", slots = new { license_type = "новая", users = 55 }, qty = 2 });
        Assert.Equal("match", match.GetProperty("status").GetString());
        Assert.Equal(106, match.GetProperty("offer_id").GetInt64());
        Assert.Equal(60000m, match.GetProperty("price").GetDecimal());
        Assert.Equal(2, match.GetProperty("qty").GetInt32());
        Assert.Equal(120000m, match.GetProperty("total").GetDecimal());
        Assert.Equal("https://store.softline.ru/mdaemon/-106/", match.GetProperty("url").GetString());
        Assert.Contains("users: 55 → ближайшая ступень сверху 60",
            match.GetProperty("adjusted").EnumerateArray().Select(a => a.GetString()));
    }

    // Organizers 27.11: priced but available=false is sold; the agent learns it from in_stock and the delivery note.
    [Fact]
    public async Task Pick_offer_marks_a_priced_offer_not_in_stock()
    {
        var match = await PostAsync("pick_offer", new { key = "o:901" });
        Assert.Equal("match", match.GetProperty("status").GetString());
        Assert.Equal(490m, match.GetProperty("price").GetDecimal());
        Assert.False(match.GetProperty("in_stock").GetBoolean());
        Assert.Equal(Catalog.Tools.ToolEndpoints.OutOfStockNote, match.GetProperty("delivery").GetString());

        var inStock = await PostAsync("pick_offer", new { key = "o:900" });
        Assert.False(inStock.TryGetProperty("in_stock", out _));
        Assert.False(inStock.TryGetProperty("delivery", out _));
    }

    [Fact]
    public async Task Pick_offer_reports_unavailable_and_not_found()
    {
        var unavailable = await PostAsync("pick_offer", new { group_id = 16940, slots = new { license_type = "продление", users = 60 } });
        Assert.Equal("unavailable", unavailable.GetProperty("status").GetString());
        Assert.Equal(107, unavailable.GetProperty("offer_id").GetInt64());

        var conflict = await PostAsync("pick_offer", new { key = "16940", slots = new { license_type = "миграция" } });
        Assert.Equal("not_found", conflict.GetProperty("status").GetString());
        Assert.Equal("license_type", conflict.GetProperty("slot").GetString());

        var missing = await PostAsync("pick_offer", new { key = "no-such-key" });
        Assert.Equal("not_found", missing.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Bare_number_key_is_a_group_id_only_and_an_offer_id_gets_a_hint()
    {
        // 104 is an offer of group 16940, not a group: no silent guess, the answer says which key to use.
        var bare = await PostAsync("pick_offer", new { key = 104 });
        Assert.Equal("not_found", bare.GetProperty("status").GetString());
        var reason = bare.GetProperty("reason").GetString();
        Assert.Contains("o:104", reason);
        Assert.Contains("16940", reason);

        var product = await tools.Client.PostAsJsonAsync("/tools/get_product", new { key = "104" });
        Assert.Equal(System.Net.HttpStatusCode.NotFound, product.StatusCode);
        Assert.Contains("o:104", await product.Content.ReadAsStringAsync());

        // "o:<offerId>" opens the card of that offer, with the offer itself chosen.
        var byOffer = await PostAsync("pick_offer", new { key = "o:104" });
        Assert.Equal("match", byOffer.GetProperty("status").GetString());
        Assert.Equal("16940", byOffer.GetProperty("key").GetString());
        Assert.Equal(104, byOffer.GetProperty("offer_id").GetInt64());

        Assert.Equal("need", (await PostAsync("pick_offer", new { key = 16940 })).GetProperty("status").GetString());
    }

    [Fact]
    public async Task Single_offer_card_matches_at_once()
    {
        var match = await PostAsync("pick_offer", new { key = "o:900", slots = new { users = 10 } });

        Assert.Equal("match", match.GetProperty("status").GetString());
        Assert.Equal(900, match.GetProperty("offer_id").GetInt64());
        Assert.Equal(350m, match.GetProperty("total").GetDecimal());
    }

    [Fact]
    public async Task Get_product_returns_options_and_matrix()
    {
        var product = await PostAsync("get_product", new { key = "16940" });

        Assert.Equal("MDaemon Messaging Server", product.GetProperty("name").GetString());
        Assert.Equal("Почтовые серверы", product.GetProperty("category").GetString());
        Assert.Equal(8, product.GetProperty("variants").GetInt32());
        Assert.Equal(7, product.GetProperty("priced").GetInt32());
        Assert.Equal("[5,10,50,60]", product.GetProperty("options").GetProperty("users").GetRawText());
        Assert.Equal(2, product.GetProperty("matrix").GetProperty("rows").GetArrayLength());

        // An offer id resolves to its card only as "o:<id>" (a bare number is a group_id).
        var byOffer = await PostAsync("get_product", new { key = "o:101" });
        Assert.Equal("16940", byOffer.GetProperty("key").GetString());
    }
}
