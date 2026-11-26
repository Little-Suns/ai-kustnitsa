using System.Text.Json.Nodes;
using Catalog.Data;
using Catalog.Feed;
using Catalog.Tools;

namespace Catalog.Tests;

public sealed class ProductSummaryTests
{
    private static GroupOffer Offer(long id, decimal price, int? users = null, string license = "Полная версия", int term = 12,
        string org = "Коммерческая", Dictionary<string, IReadOnlyList<string>>? raw = null) =>
        new(id, $"Product {id}", "Vendor", 1, $"https://store.softline.ru/x/-{id}/", null, price, true, null,
            raw ?? new Dictionary<string, IReadOnlyList<string>>(), users, null, term, [license], [org], true, null, "софт");

    private static ProductGroup Card(IReadOnlyList<GroupOffer> offers) => new()
    {
        Key = "42",
        GroupId = 42,
        Name = "Product",
        Vendor = "Vendor",
        CategoryPath = "Софт / Почта",
        Description = new string('о', 2000),
        OfferIds = offers.Select(o => o.Id).ToArray(),
        InRuRegistry = true,
        VaryingParams = "{}",
        CommonParams = """{"Тип поставки": ["электронная"], "Язык": ["ru", "en"]}""",
        Url = "https://store.softline.ru/x/",
        SearchText = "",
    };

    [Fact]
    public void Matrix_collapses_users_into_rows_by_license_type()
    {
        var offers = new List<GroupOffer>();
        long id = 1;
        foreach (var users in new[] { 5, 10, 50 })
        {
            offers.Add(Offer(id++, 100m * users, users));
            offers.Add(Offer(id++, users == 50 ? 0 : 50m * users, users, "Продление"));
        }

        var json = ProductSummary.Build(Card(offers), offers);

        Assert.Equal("""["Полная версия","Продление"]""", json["options"]!["license_type"]!.ToJsonString(ToolJson.Options));
        Assert.Equal("[5,10,50]", json["options"]!["users"]!.ToJsonString());
        var matrix = json["matrix"]!;
        Assert.Equal("users", matrix["size"]!.GetValue<string>());
        var rows = matrix["rows"]!.AsArray();
        Assert.Equal(2, rows.Count);
        Assert.Equal("Полная версия", rows[0]!["license_type"]!.GetValue<string>());
        Assert.Equal(ProductSummary.AllSizes, rows[0]!["users"]!.GetValue<string>());
        Assert.Equal(2, rows[1]!["priced"]!.GetValue<int>());
        Assert.Equal(5, json["priced"]!.GetValue<int>());
        Assert.Equal("электронная", json["common_params"]!["Тип поставки"]!.GetValue<string>());
        Assert.True(json["in_ru_registry"]!.GetValue<bool>());
    }

    [Fact]
    public void Hundreds_of_variants_fit_into_the_size_limit()
    {
        var offers = new List<GroupOffer>();
        long id = 1;
        foreach (var license in new[] { "Полная версия", "Продление", "Техподдержка" })
        foreach (var org in new[] { "Коммерческая", "Академическая" })
        foreach (var term in new[] { 12, 24, 36 })
        foreach (var purpose in new[] { "Сервер", "Рабочая станция", "Виртуальный сервер", "Сервер с СУБД" })
        foreach (var version in new[] { "Орел", "Воронеж", "Смоленск" })
        foreach (var support in new[] { "Базовая", "Стандартная", "Привилегированная" })
        {
            offers.Add(Offer(id++, 1000m + id, license: license, term: term, org: org, raw: new()
            {
                ["Назначение"] = [purpose],
                ["Версия"] = [version],
                ["Тип техподдержки"] = [support],
            }));
        }

        var json = ProductSummary.Build(Card(offers), offers);

        Assert.True(offers.Count > 600);
        Assert.True(ProductSummary.Size(json) <= ProductSummary.MaxBytes, $"{ProductSummary.Size(json)} bytes");
        Assert.True(json["matrix"]!["rows"]!.AsArray().Count <= ProductSummary.MaxRows);
        Assert.NotNull(json["matrix"]!["not_in_rows"]);
        Assert.Equal(offers.Count, json["variants"]!.GetValue<int>());
    }

    [Fact]
    public void Single_offer_card_has_no_options()
    {
        var offers = new[] { Offer(7, 500m) };

        var json = ProductSummary.Build(Card(offers), offers);

        Assert.Empty(json["options"]!.AsObject());
        Assert.Single(json["matrix"]!["rows"]!.AsArray());
        Assert.Equal(500m, json["price_min"]!.GetValue<decimal>());
    }
}
