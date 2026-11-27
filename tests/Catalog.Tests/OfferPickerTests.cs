using Catalog.Feed;
using Catalog.Tools;

namespace Catalog.Tests;

public sealed class OfferPickerTests
{
    private static GroupOffer Offer(long id, string name, decimal price, bool available = true, int? users = null,
        int? term = 12, string[]? license = null, string[]? org = null, string? platform = null,
        Dictionary<string, IReadOnlyList<string>>? raw = null) =>
        new(
            Id: id,
            Name: name,
            Vendor: "Vendor",
            CategoryId: 1,
            Url: $"https://store.softline.ru/x/-{id}/",
            Picture: null,
            Price: price,
            Available: available,
            Description: null,
            Params: raw ?? new Dictionary<string, IReadOnlyList<string>>(),
            UsersMax: users,
            NodesMax: null,
            TermMonths: term,
            LicenseType: license ?? [],
            OrgType: org ?? ["Коммерческая"],
            InRuRegistry: false,
            Platform: platform,
            ProductType: "софт");

    // MDaemon Messaging Server as in the feed: new licenses and renewals by user steps, 12 months.
    private static List<GroupOffer> MDaemon()
    {
        var offers = new List<GroupOffer>();
        long id = 100;
        foreach (var users in new[] { 5, 10, 20, 50, 60, 100 })
        {
            offers.Add(Offer(id++, $"MDaemon Messaging Server (лицензия), {users} пользователей", 1000m + users * 10,
                users: users, license: ["Полная версия"]));
            offers.Add(Offer(id++, $"MDaemon Messaging Server (продление), {users} пользователей", 500m + users * 5,
                users: users, license: ["Продление"]));
        }

        return offers;
    }

    private static Dictionary<string, string?> Slots(params (string Key, string? Value)[] slots) =>
        slots.ToDictionary(s => s.Key, s => s.Value);

    [Fact]
    public void Exact_match_returns_offer_with_feed_price_and_total()
    {
        var result = OfferPicker.Pick(MDaemon(), Slots(("license_type", "Полная версия"), ("users", "50")), qty: 3);

        var match = Assert.IsType<PickMatch>(result);
        Assert.Equal("MDaemon Messaging Server (лицензия), 50 пользователей", match.Offer.Name);
        Assert.Equal(1500m, match.Offer.Price);
        Assert.Equal(3, match.Qty);
        Assert.Equal(4500m, match.Total);
        Assert.Empty(match.Adjusted);
    }

    [Fact]
    public void Synonyms_map_customer_words_to_feed_values()
    {
        var result = OfferPicker.Pick(MDaemon(), Slots(("license_type", "новая"), ("users", "50 пользователей")));

        var match = Assert.IsType<PickMatch>(result);
        Assert.Equal(["Полная версия"], match.Offer.LicenseType);
        Assert.Equal(1, match.Qty);
        Assert.Contains("license_type: «новая» → «Полная версия»", match.Adjusted);
    }

    [Fact]
    public void Users_between_steps_take_the_nearest_step_above()
    {
        var result = OfferPicker.Pick(MDaemon(), Slots(("license_type", "продление"), ("users", "55")));

        var match = Assert.IsType<PickMatch>(result);
        Assert.Equal(60, match.Offer.UsersMax);
        Assert.Contains("users: 55 → ближайшая ступень сверху 60", match.Adjusted);
    }

    [Fact]
    public void Missing_slots_ask_only_for_params_that_differ_in_importance_order()
    {
        var result = OfferPicker.Pick(MDaemon(), Slots());

        var need = Assert.IsType<PickNeed>(result);
        Assert.Equal(["license_type", "users"], need.Need.Select(p => p.Param));
        Assert.Equal(["Полная версия", "Продление"], need.Need[0].Values);
        Assert.Equal([5, 10, 20, 50, 60, 100], need.Need[1].Values);
        Assert.Equal(12, need.Remaining);
        Assert.Equal(525m, need.PriceMin);
        Assert.Equal(2000m, need.PriceMax);
    }

    [Fact]
    public void Need_lists_only_what_is_still_open()
    {
        var result = OfferPicker.Pick(MDaemon(), Slots(("users", "20")));

        var need = Assert.IsType<PickNeed>(result);
        var param = Assert.Single(need.Need);
        Assert.Equal("license_type", param.Param);
    }

    [Fact]
    public void Unavailable_variant_is_reported_for_handoff()
    {
        var offers = MDaemon();
        offers[0] = offers[0] with { Price = 0 };

        var result = OfferPicker.Pick(offers, Slots(("license_type", "Полная версия"), ("users", "5")));

        var unavailable = Assert.IsType<PickUnavailable>(result);
        Assert.Equal(offers[0].Id, unavailable.Offer.Id);
        Assert.Equal("Нет цены в фиде", unavailable.Reason);
    }

    // Organizers 27.11: a priced offer with available=false is sold — price, quote, invoice; a manager confirms delivery.
    [Fact]
    public void Priced_offer_not_in_stock_matches_and_says_so()
    {
        var offers = new[] { Offer(1, "Single", 100m, available: false) };

        var result = OfferPicker.Pick(offers, Slots());

        var match = Assert.IsType<PickMatch>(result);
        Assert.Equal(100m, match.Total);
        Assert.False(match.Offer.Available);
    }

    [Fact]
    public void In_stock_duplicate_wins_over_cheaper_one_not_in_stock()
    {
        var offers = new[] { Offer(1, "Single", 80m, available: false), Offer(2, "Single", 90m) };

        var result = OfferPicker.Pick(offers, Slots());

        Assert.Equal(2, Assert.IsType<PickMatch>(result).Offer.Id);
    }

    [Fact]
    public void Offer_without_price_is_still_unavailable()
    {
        var offers = new[] { Offer(1, "Single", 0m) };

        var result = OfferPicker.Pick(offers, Slots());

        Assert.Equal("Нет цены в фиде", Assert.IsType<PickUnavailable>(result).Reason);
    }

    [Fact]
    public void Single_variant_group_matches_without_questions()
    {
        var offers = new[] { Offer(1, "Утилита", 990m, users: 1) };

        var result = OfferPicker.Pick(offers, Slots(("org_type", "государственная"), ("budget", "10000")), qty: 2);

        var match = Assert.IsType<PickMatch>(result);
        Assert.Equal(1980m, match.Total);
        Assert.Contains("budget", match.Ignored);
        Assert.Contains("org_type: для «государственная» отдельного варианта нет → «Коммерческая»", match.Adjusted);
    }

    [Fact]
    public void Special_org_type_wins_when_it_exists()
    {
        var offers = new[]
        {
            Offer(1, "Коммерческая", 1000m, org: ["Коммерческая"]),
            Offer(2, "Академическая", 400m, org: ["Академическая"]),
        };

        var match = Assert.IsType<PickMatch>(OfferPicker.Pick(offers, Slots(("org_type", "вуз"))));

        Assert.Equal(2, match.Offer.Id);
    }

    [Fact]
    public void Single_offer_card_without_params_matches_and_ignores_slots_it_cannot_check()
    {
        var offers = new[] { Offer(777, "Кабель HDMI", 350m, term: null, org: []) };

        var result = OfferPicker.Pick(offers, Slots(("users", "10"), ("license_type", "новая")));

        var match = Assert.IsType<PickMatch>(result);
        Assert.Equal(777, match.Offer.Id);
        Assert.Equal(350m, match.Total);
    }

    [Fact]
    public void Contradicting_slot_is_named_with_allowed_values()
    {
        var result = OfferPicker.Pick(MDaemon(), Slots(("license_type", "Миграция")));

        var notFound = Assert.IsType<PickNotFound>(result);
        Assert.Equal("license_type", notFound.Slot);
        Assert.Equal(["Полная версия", "Продление"], notFound.Allowed!);
    }

    [Fact]
    public void Too_many_users_is_not_found_with_the_maximum()
    {
        var result = OfferPicker.Pick(MDaemon(), Slots(("users", "500")));

        var notFound = Assert.IsType<PickNotFound>(result);
        Assert.Equal("users", notFound.Slot);
        Assert.Contains("100", notFound.Reason);
    }

    [Fact]
    public void Combination_conflict_mentions_the_slots_already_applied()
    {
        var offers = MDaemon().Where(o => !(o.LicenseType[0] == "Продление" && o.UsersMax > 20)).ToList();

        var result = OfferPicker.Pick(offers, Slots(("license_type", "продление"), ("users", "50")));

        var notFound = Assert.IsType<PickNotFound>(result);
        Assert.Equal("users", notFound.Slot);
        Assert.Contains("license_type=Продление", notFound.Reason);
        Assert.Equal([5, 10, 20], notFound.Allowed!);
    }

    [Fact]
    public void Same_params_different_names_are_offered_by_id()
    {
        var offers = new[]
        {
            Offer(1, "Продление подписки, 50 пользователей", 500m, users: 50, license: ["Продление"]),
            Offer(2, "Продление просроченной подписки, 50 пользователей", 800m, users: 50, license: ["Продление"]),
        };

        var need = Assert.IsType<PickNeed>(OfferPicker.Pick(offers, Slots(("users", "50"))));

        var param = Assert.Single(need.Need);
        Assert.Equal("offer_id", param.Param);
        Assert.Equal([1L, 2L], param.Options!.Select(o => o.OfferId));

        var match = Assert.IsType<PickMatch>(OfferPicker.Pick(offers, Slots(("offer_id", "2"))));
        Assert.Equal(800m, match.Offer.Price);
    }

    [Fact]
    public void Offer_id_outside_the_card_is_not_found()
    {
        var result = OfferPicker.Pick(MDaemon(), Slots(("offer_id", "999999")));

        Assert.Equal("offer_id", Assert.IsType<PickNotFound>(result).Slot);
    }

    [Fact]
    public void Identical_duplicates_resolve_to_the_cheapest_sellable()
    {
        var offers = new[]
        {
            Offer(1, "Дубль", 0m),
            Offer(3, "Дубль", 200m),
            Offer(2, "Дубль", 200m),
        };

        var match = Assert.IsType<PickMatch>(OfferPicker.Pick(offers, Slots()));

        Assert.Equal(2, match.Offer.Id);
    }

    [Fact]
    public void Identical_offers_with_different_prices_go_to_a_manager()
    {
        var offers = new[]
        {
            Offer(1, "KES Cloud Plus лицензия на 1 год", 3086.10m),
            Offer(2, "KES Cloud Plus лицензия на 1 год", 4330.80m),
        };

        var unavailable = Assert.IsType<PickUnavailable>(OfferPicker.Pick(offers, Slots()));

        Assert.Contains("разной ценой", unavailable.Reason);
    }

    [Fact]
    public void Any_value_drops_the_param_from_questions()
    {
        var offers = new[]
        {
            Offer(1, "ОС, x86-64", 100m, platform: "x86-64"),
            Offer(2, "ОС, Эльбрус", 120m, platform: "Эльбрус (VLIW)"),
            Offer(3, "ОС, x86-64, гос", 90m, platform: "x86-64", org: ["Государственная"]),
        };

        var need = Assert.IsType<PickNeed>(OfferPicker.Pick(offers, Slots(("platform", "не важно"))));

        Assert.Equal(["org_type"], need.Need.Select(p => p.Param));
    }

    [Fact]
    public void Raw_params_are_asked_and_matched_by_name()
    {
        var offers = new[]
        {
            Offer(1, "KES Cloud Standard", 1600m, raw: new() { ["Редакция"] = ["Standard"] }),
            Offer(2, "KES Cloud Plus", 2600m, raw: new() { ["Редакция"] = ["Plus"] }),
        };

        var need = Assert.IsType<PickNeed>(OfferPicker.Pick(offers, Slots()));
        Assert.Equal("Редакция", Assert.Single(need.Need).Param);

        var match = Assert.IsType<PickMatch>(OfferPicker.Pick(offers, Slots(("редакция", "plus"))));
        Assert.Equal(2, match.Offer.Id);
    }

    [Fact]
    public void Params_splitting_variants_identically_are_asked_once()
    {
        var offers = new[]
        {
            Offer(1, "Коробка", 100m, raw: new() { ["Тип поставки"] = ["физическая"], ["Способ доставки"] = ["Физический"] }),
            Offer(2, "Ключ", 90m, raw: new() { ["Тип поставки"] = ["электронная"], ["Способ доставки"] = ["Электронный"] }),
        };

        var need = Assert.IsType<PickNeed>(OfferPicker.Pick(offers, Slots()));

        Assert.Single(need.Need);
    }

    [Fact]
    public void Node_band_is_priced_per_node_and_qty_defaults_to_node_count()
    {
        GroupOffer Band(long id, int from, int to, decimal price) =>
            Offer(id, $"KES {from}-{to}", price) with
            {
                NodesMax = from,
                Params = new Dictionary<string, IReadOnlyList<string>>
                {
                    [OfferNormalizer.NodesParam] = Enumerable.Range(from, to - from + 1).Select(n => n.ToString()).ToList(),
                },
            };
        var offers = new[] { Band(1, 10, 14, 3000m), Band(2, 15, 19, 2900m), Band(3, 20, 24, 2800m) };

        var match = Assert.IsType<PickMatch>(OfferPicker.Pick(offers, Slots(("nodes", "17"))));
        Assert.Equal(2, match.Offer.Id);
        Assert.Equal("узел", match.PricePer);
        Assert.Equal(17, match.Qty);
        Assert.Equal(2900m * 17, match.Total);

        var stepped = Assert.IsType<PickMatch>(OfferPicker.Pick(offers, Slots(("nodes", "5"))));
        Assert.Equal(1, stepped.Offer.Id);
        Assert.Equal(10, stepped.Qty);

        var need = Assert.IsType<PickNeed>(OfferPicker.Pick(offers, Slots()));
        Assert.Equal(["10–14", "15–19", "20–24"], Assert.Single(need.Need).Values);
    }

    [Fact]
    public void Term_accepts_years_in_words()
    {
        var offers = new[]
        {
            Offer(1, "1 год", 100m, term: 12),
            Offer(2, "2 года", 180m, term: 24),
        };

        var match = Assert.IsType<PickMatch>(OfferPicker.Pick(offers, Slots(("term_months", "2 года"))));

        Assert.Equal(2, match.Offer.Id);
    }

    // Kaspersky Security для интернет-шлюзов (group 3723): one offer per node band, the price is per node.
    private static GroupOffer NodeBand(long id, int from, int to, decimal price) =>
        Offer(id, $"KES {from}-{to}", price) with
        {
            NodesMax = from,
            Params = new Dictionary<string, IReadOnlyList<string>>
            {
                [OfferNormalizer.NodesParam] = Enumerable.Range(from, to - from + 1).Select(n => n.ToString()).ToList(),
            },
        };

    private static GroupOffer[] NodeBands() => [NodeBand(3878, 10, 14, 690.30m), NodeBand(3879, 15, 19, 650m), NodeBand(3880, 20, 24, 600m)];

    [Fact]
    public void Node_band_with_qty_inside_the_band_counts_qty_nodes()
    {
        var match = Assert.IsType<PickMatch>(OfferPicker.Pick(NodeBands(), Slots(("offer_id", "3878")), qty: 12));

        Assert.Equal(12, match.Qty);
        Assert.Equal(690.30m * 12, match.Total);
        Assert.Equal("узел", match.PricePer);
    }

    [Fact]
    public void Node_band_with_qty_below_the_band_is_raised_to_its_minimum()
    {
        // The agent passes qty = 1 ("one license"): the quote must not be 690,30 for a band sold from 10 nodes.
        var match = Assert.IsType<PickMatch>(OfferPicker.Pick(NodeBands(), Slots(("offer_id", "3878")), qty: 1));

        Assert.Equal(10, match.Qty);
        Assert.Equal(6903m, match.Total);
        Assert.Contains(match.Adjusted, a => a.Contains("10–14", StringComparison.Ordinal));
    }

    [Fact]
    public void Node_band_with_qty_above_the_band_points_to_the_right_band()
    {
        var result = OfferPicker.Pick(NodeBands(), Slots(("offer_id", "3878")), qty: 17);

        var notFound = Assert.IsType<PickNotFound>(result);
        Assert.Equal(OfferDims.Nodes, notFound.Slot);
        Assert.Contains("15–19", notFound.Reason, StringComparison.Ordinal);
        Assert.Equal(["10–14", "15–19", "20–24"], notFound.Allowed);
    }

    [Fact]
    public void Node_slot_wins_over_a_different_qty()
    {
        var match = Assert.IsType<PickMatch>(OfferPicker.Pick(NodeBands(), Slots(("nodes", "12")), qty: 1));

        Assert.Equal(3878, match.Offer.Id);
        Assert.Equal(12, match.Qty);
        Assert.Equal(690.30m * 12, match.Total);
    }

    [Fact]
    public void Private_person_is_not_sold_a_commercial_license_when_a_home_one_exists()
    {
        var offers = new[]
        {
            Offer(1, "Коммерческая", 1000m, org: ["Коммерческая"]),
            Offer(2, "Для дома", 400m, org: ["Для дома"]),
        };

        var home = Assert.IsType<PickMatch>(OfferPicker.Pick(offers, Slots(("org_type", "частное лицо"))));
        Assert.Equal(2, home.Offer.Id);

        // "частный" alone is ambiguous (частная компания / частное лицо): ask, do not fall back to «Коммерческая».
        var ambiguous = Assert.IsType<PickNotFound>(OfferPicker.Pick(offers, Slots(("org_type", "частный"))));
        Assert.Equal(OfferDims.OrgType, ambiguous.Slot);
    }
}
