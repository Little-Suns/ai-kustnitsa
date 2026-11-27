using System.Text.Json.Nodes;
using Catalog.Feed;

namespace Catalog.Tests;

public sealed class ProductGroupBuilderTests
{
    private static readonly Dictionary<long, CategoryNode> Categories = new()
    {
        [1] = new CategoryNode(null, "Сеть и интернет"),
        [2] = new CategoryNode(1, "Почтовые клиенты"),
    };

    private static GroupOffer MDaemon(long id, int users, string license, decimal price, bool available = true,
        string term = "12 мес.") =>
        new(
            Id: id,
            Name: $"MDaemon Technologies, Ltd. MDaemon Messaging Server ({license}), {users} пользователей",
            Vendor: "MDaemon Technologies, Ltd.",
            CategoryId: 2,
            Url: $"https://store.softline.ru/mdaemon/-{id}/",
            Picture: $"https://store.softline.ru/img/{id}.png",
            Price: price,
            Available: available,
            Description: $"Срок действия: {term} • Платформа: Windows • К-во пользователей: {users} • Минимальная покупка: от 1 шт.",
            Params: new Dictionary<string, IReadOnlyList<string>>
            {
                ["Срок действия"] = [term],
                ["Тип поставки"] = ["электронная"],
                ["Версия"] = ["другое или отсутствует"],
                ["Серийный номер"] = [$"SN-{id}"],
            },
            UsersMax: users,
            NodesMax: null,
            TermMonths: OfferNormalizer.ParseTermMonths(term),
            LicenseType: [license.StartsWith("продление", StringComparison.Ordinal) ? "Продление" : "Полная версия"],
            OrgType: ["Коммерческая"],
            InRuRegistry: false,
            Platform: null,
            ProductType: "софт");

    [Fact]
    public void MDaemon_card_has_users_and_license_type_varying_and_term_common()
    {
        var offers = new[]
        {
            MDaemon(19575, 10, "лицензия с подпиской на обновления на 1 год", 61698),
            MDaemon(19574, 5, "лицензия с подпиской на обновления на 1 год", 47808),
            MDaemon(19590, 5, "продление подписки на обновления на 1 год", 23903),
            MDaemon(19591, 100, "продление подписки на обновления на 1 год", 0, available: true),
        };

        var card = ProductGroupBuilder.Build(16940, offers, Categories);

        Assert.Equal("16940", card.Key);
        Assert.Equal("MDaemon Messaging Server", card.Name);
        Assert.Equal("Сеть и интернет / Почтовые клиенты", card.CategoryPath);
        Assert.Equal([1L, 2L], card.CategoryIds);
        Assert.Equal([19574L, 19575L, 19590L, 19591L], card.OfferIds);
        Assert.Equal("[5,10,100]", card.VaryingParams["users_max"]!.ToJsonString());
        Assert.Equal(["Полная версия", "Продление"], card.VaryingParams["license_type"]!.AsArray().Select(v => v!.GetValue<string>()));
        Assert.Equal("[12]", card.CommonParams["term_months"]!.ToJsonString());
        Assert.False(card.VaryingParams.ContainsKey("term_months"));
        // "другое или отсутствует" is not a value; a param unique to every offer is still a varying param (<= 30 values).
        Assert.False(card.CommonParams.ContainsKey("Версия"));
        Assert.Equal(4, card.VaryingParams["Серийный номер"]!.AsArray().Count);

        // price = 0 is not sellable: 3 of 4, the cheapest sellable variant gives url and picture.
        Assert.Equal(3, card.AvailableCount);
        Assert.True(card.Available);
        Assert.Equal(23903m, card.PriceMin);
        Assert.Equal(61698m, card.PriceMax);
        Assert.Equal("https://store.softline.ru/mdaemon/-19590/", card.Url);

        // Shared description segments only, without the boilerplate and the per-variant user count.
        Assert.Equal("Срок действия: 12 мес. • Платформа: Windows", card.Description);
    }

    [Fact]
    public void Card_without_priced_variants_is_unavailable_without_prices()
    {
        var offers = new[] { MDaemon(1, 5, "лицензия", 0), MDaemon(2, 10, "лицензия", 0, available: false) };

        var card = ProductGroupBuilder.Build(7, offers, Categories);

        Assert.False(card.Available);
        Assert.Equal(0, card.AvailableCount);
        Assert.Null(card.PriceMin);
        Assert.Null(card.PriceMax);
        Assert.Equal("https://store.softline.ru/mdaemon/-1/", card.Url);
    }

    // Organizers 27.11: priced offers with available=false are sold, so they count for the card and its price range.
    [Fact]
    public void Priced_variant_not_in_stock_makes_the_card_sellable()
    {
        var offers = new[] { MDaemon(1, 5, "лицензия", 0), MDaemon(2, 10, "лицензия", 5000, available: false) };

        var card = ProductGroupBuilder.Build(7, offers, Categories);

        Assert.True(card.Available);
        Assert.Equal((5000m, 5000m), (card.PriceMin, card.PriceMax));
    }

    [Fact]
    public void Missing_value_in_some_variants_is_listed_as_null()
    {
        var offers = new[]
        {
            MDaemon(1, 5, "лицензия", 100, term: "12 мес."),
            MDaemon(2, 5, "лицензия", 200, term: "бессрочная"),
        };

        var card = ProductGroupBuilder.Build(7, offers, Categories);

        Assert.Equal("[12,null]", card.VaryingParams["term_months"]!.ToJsonString());
        // The raw param behind term_months is not repeated.
        Assert.False(card.VaryingParams.ContainsKey(OfferNormalizer.TermParam));
    }

    [Fact]
    public void Offer_without_group_is_its_own_card_with_synthetic_key()
    {
        var offer = MDaemon(555, 5, "лицензия", 100) with
        {
            Name = "Монитор Philips 27E1N1800AE 27.0-inch черный",
            Description = "Монитор &ndash; 27&nbsp;дюймов, <b>IPS</b>",
            ProductType = "электроника",
        };

        var card = ProductGroupBuilder.Build(null, [offer], Categories);

        Assert.Equal("o:555", card.Key);
        Assert.Null(card.GroupId);
        Assert.Equal("Монитор Philips 27E1N1800AE 27.0-inch черный", card.Name);
        Assert.Equal("Монитор – 27 дюймов, IPS", card.Description);
        Assert.Empty(card.VaryingParams);
        Assert.Equal("[5]", card.CommonParams["users_max"]!.ToJsonString());
    }

    [Fact]
    public void Raw_param_with_more_than_30_values_is_not_listed()
    {
        var offers = Enumerable.Range(1, 31).Select(i => MDaemon(i, 5, "лицензия", 100)).ToArray();

        var card = ProductGroupBuilder.Build(7, offers, Categories);

        Assert.False(card.VaryingParams.ContainsKey("Серийный номер"));
    }

    [Fact]
    public void Search_text_has_name_vendor_category_and_key_params_within_limit()
    {
        var offers = new[]
        {
            MDaemon(1, 5, "лицензия", 100),
            MDaemon(2, 10, "лицензия", 200),
            MDaemon(3, 20, "лицензия", 300),
            MDaemon(4, 50, "лицензия", 400),
            MDaemon(5, 100, "продление", 500),
        };

        var card = ProductGroupBuilder.Build(16940, offers, Categories);

        Assert.StartsWith("MDaemon Messaging Server. Производитель: MDaemon Technologies, Ltd. Категория: Сеть и интернет / Почтовые клиенты",
            card.SearchText);
        Assert.Contains("Число пользователей: 5–100", card.SearchText);
        Assert.Contains("Срок, мес.: 12", card.SearchText);
        Assert.Contains("Тип лицензии: Полная версия, Продление", card.SearchText);
        Assert.DoesNotContain("Минимальная покупка", card.SearchText);

        var huge = card with { Description = string.Join(" ", Enumerable.Repeat("слово", 1000)) };
        Assert.True(ProductGroupBuilder.SearchText(huge).Length <= ProductGroupBuilder.MaxSearchTextLength);
    }

    [Fact]
    public void Description_without_shared_segments_is_null()
    {
        Assert.Null(ProductGroupBuilder.Description(["К-во узлов 81 шт.", "К-во узлов 82 шт."]));
        Assert.Equal("Плоттер, Струйный, A4", ProductGroupBuilder.Description(["Плоттер, Струйный, A4", "Плоттер, Струйный, A4", null]));
    }

    [Fact]
    public void Values_sort_numerically_when_numeric()
    {
        Assert.Equal(["2", "10", "1 000"], ProductGroupBuilder.SortValues(["10", "1 000", "2"]).Cast<string>());
        Assert.Equal(["Apple", "banana"], ProductGroupBuilder.SortValues(["banana", "Apple"]).Cast<string>());
    }

    [Fact]
    public void Category_chain_survives_cycles_and_unknown_ids()
    {
        var cyclic = new Dictionary<long, CategoryNode> { [1] = new(2, "a"), [2] = new(1, "b") };

        Assert.Equal([2L, 1L], ProductGroupBuilder.CategoryChain(1, cyclic));
        Assert.Empty(ProductGroupBuilder.CategoryChain(99, cyclic));
        Assert.Empty(ProductGroupBuilder.CategoryChain(null, cyclic));
    }

    [Fact]
    public void Json_shape_is_stable()
    {
        var card = ProductGroupBuilder.Build(1, [MDaemon(1, 5, "лицензия", 100), MDaemon(2, 10, "лицензия", 100)], Categories);

        Assert.IsType<JsonArray>(card.VaryingParams["users_max"]);
        Assert.Equal(["users_max", "Серийный номер"], card.VaryingParams.Select(kv => kv.Key));
    }
}
