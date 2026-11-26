using System.Text.Json.Nodes;
using Catalog.Feed;
using Catalog.Search;

namespace Catalog.Tests.Search;

public sealed class RrfTests
{
    [Fact]
    public void Scores_are_sums_of_reciprocal_ranks()
    {
        var fused = Rrf.Fuse([["a", "b", "c"], ["b", "d"]], k: 60);

        Assert.Equal(["b", "a", "d", "c"], fused.Select(f => f.Key));
        Assert.Equal(1.0 / 62 + 1.0 / 61, fused[0].Score, 12);
        Assert.Equal(1.0 / 61, fused[1].Score, 12);
        Assert.Equal(1.0 / 62, fused[2].Score, 12);
        Assert.Equal(1.0 / 63, fused[3].Score, 12);
    }

    [Fact]
    public void Item_present_in_several_rankings_beats_a_single_first_place()
    {
        var fused = Rrf.Fuse([["x", "y"], ["z", "y"], ["w", "y"]]);

        Assert.Equal("y", fused[0].Key);
    }

    [Fact]
    public void Ties_keep_first_appearance_order_and_duplicates_count_once()
    {
        var fused = Rrf.Fuse([["a", "a", "b"], ["c"]]);

        Assert.Equal(["a", "c", "b"], fused.Select(f => f.Key));
        Assert.Equal(1.0 / 61, fused[0].Score, 12);
    }

    [Fact]
    public void Empty_rankings_give_nothing()
    {
        Assert.Empty(Rrf.Fuse([[], []]));
    }
}

public sealed class ExactMatchTests
{
    [Theory]
    [InlineData("нужен MDaemon Standard", "MDaemon", "MDaemon Technologies, Ltd.", true)]
    [InlineData("mdaemon", "MDaemon Messaging Server", null, true)] // whole query inside the name
    [InlineData("нужен MDaemon Standard", "MDaemon Messaging Server", "MDaemon Technologies, Ltd.", false)]
    [InlineData("windows", "Win", null, false)] // too short to be a name match
    [InlineData("ёлка", "Елка", null, true)]
    public void Phrase_is_the_name_in_the_query_or_the_query_in_the_name(string query, string name, string? vendor, bool expected)
    {
        Assert.Equal(expected, ExactMatch.Score(query, name, vendor).Phrase);
    }

    [Fact]
    public void Name_must_match_whole_words()
    {
        Assert.False(ExactMatch.Score("нужен MDaemonX", "MDaemon", null).Phrase);
    }

    [Fact]
    public void Coverage_counts_query_words_in_name_and_vendor_with_morphology()
    {
        var match = ExactMatch.Score("Альт Рабочую станцию для школы", "BaseALT Альт Рабочая станция 11", "Базальт СПО");

        // альт, рабочую ~ рабочая, станцию ~ станция of альт/рабочую/станцию/школы ("для" is a stop word).
        Assert.Equal(0.75, match.Coverage, 6);
        Assert.False(match.IsExact);
    }

    [Fact]
    public void Variant_words_count_half_and_numbers_a_quarter()
    {
        var match = ExactMatch.Score("Astra Linux Смоленск 1.7", "Astra Linux Special Edition", "Группа Астра", "Смоленск Воронеж Орел");

        // astra 1 + linux 1 + смоленск 0.5 (variant names) + 1, 7 unmatched numbers (0.25 each) over 3.5.
        Assert.Equal(2.5 / 3.5, match.Coverage, 6);
    }

    // Astra Linux: "Linux Center" (MeeGo, Linux Eclipse) used to win on the vendor word "linux"; now the card that
    // covers more of the query ranks first.
    [Fact]
    public void Generic_vendor_word_does_not_outrank_the_named_product()
    {
        var ranked = ExactMatch.Rank("Astra Linux Special Edition сервер Смоленск", [
            ("meego", "MeeGo Linuxcenter Edition 1.1 (техподдержка)", "Linux Center", null),
            ("eclipse", "Linux Eclipse 3.4", "Linux Center", null),
            ("astra", "Astra Linux Special Edition 1.8, х86-64, «Максимальный»", "Группа Астра", "Смоленск Воронеж серверная"),
        ]);

        Assert.Equal("astra", ranked[0]);
    }

    // "Альт …" found Альт-Инвест / Альт-Прогноз (vendor "Альт") before BaseALT products.
    [Fact]
    public void Product_words_beat_a_shared_vendor_word()
    {
        var ranked = ExactMatch.Rank("Альт Рабочая станция 10 Эльбрус", [
            ("invest", "Альт-Инвест 7", "Альт", null),
            ("prognoz", "Альт-Прогноз 3", "Альт", null),
            ("ws", "BaseALT Альт Рабочая станция 11", "Базальт СПО", "Эльбрус x86_64"),
        ]);

        Assert.Equal(["ws", "invest", "prognoz"], ranked);
    }

    // "vMix Pro": "pro" is in many candidate names, "vmix" only in the vMix card — the rare word decides.
    [Fact]
    public void Words_rare_among_candidates_weigh_more()
    {
        var ranked = ExactMatch.Rank("vMix Pro", [
            ("gigaset", "GIGASET N870 IP PRO", "Gigaset", null),
            ("ubiquiti", "Ubiquiti G5 Pro", "Ubiquiti", null),
            ("razer", "Гарнитура Razer Kraken V4 Pro", "Razer", null),
            ("vmix", "StudioCoast Pty Ltd VMIX", "StudioCoast Pty Ltd", "Pro Basic HD 4K"),
        ]);

        Assert.Equal("vmix", ranked[0]);
        Assert.True(ExactMatch.Score("vMix Pro", "StudioCoast Pty Ltd VMIX", "StudioCoast Pty Ltd", "Pro Basic HD 4K").IsExact);
    }

    [Fact]
    public void Vendor_noise_words_do_not_count()
    {
        Assert.Equal(0, ExactMatch.Score("нужен софт для группы", "Something", "Группа Компаний").Coverage);
    }

    [Theory]
    [InlineData("Microsoft Power BI", "Microsoft Power BI", "Microsoft Corporation", true)] // the name is in the query
    [InlineData("Континент-АП 4", "Код безопасности: «Континент АП/ZTN»", "Код Безопасности", true)] // all words, number aside
    [InlineData("Microsoft Power BI", "Microsoft Project Professional 2024", "Microsoft Corporation", false)]
    [InlineData("антивирус", "Антивирус Касперского", null, false)] // one generic word does not name a product
    public void Exact_when_the_query_names_the_card(string query, string name, string? vendor, bool expected)
    {
        Assert.Equal(expected, ExactMatch.Score(query, name, vendor).IsExact);
    }

    [Theory]
    [InlineData("рабочую", "рабочая", true)]
    [InlineData("сервер", "серверная", true)]
    [InlineData("pro", "professional", false)] // short words only whole
    [InlineData("10", "11", false)]
    [InlineData("инвест", "инвестиции", true)]
    [InlineData("станция", "стандарт", false)]
    public void Words_match_whole_or_by_a_long_common_prefix(string queryWord, string nameWord, bool expected)
    {
        Assert.Equal(expected, ExactMatch.WordsMatch(queryWord, nameWord));
    }

    [Fact]
    public void Rank_orders_by_match_then_by_candidate_order()
    {
        var ranked = ExactMatch.Rank("нужен MDaemon", [
            ("1", "MDaemon ActiveSync", "MDaemon Technologies", null),
            ("2", "Exchange", "Microsoft", null),
            ("3", "MDaemon", "MDaemon Technologies", null),
            ("4", "MDaemon AntiVirus", "MDaemon Technologies", null),
        ]);

        Assert.Equal(["3", "1", "4"], ranked);
    }
}

public sealed class SearchQueryTests
{
    [Fact]
    public void Words_are_lower_case_distinct_and_keep_versions_and_articles()
    {
        var words = SearchQuery.QueryWords("Нужен 1С:Предприятие 8.3, KL4863RAQFS и kl4863raqfs — Windows-11!");

        Assert.Equal(["нужен", "1с:предприятие", "8.3", "kl4863raqfs", "и", "windows-11"], words);
    }

    [Fact]
    public void Origin_words_are_dropped_only_under_the_russian_filter()
    {
        const string text = "Российский аналог Outlook, отечественная почта из России";

        var russian = SearchQuery.From(new SearchProductsRequest(text, new SearchFilters(IsRussian: true), null));
        Assert.Equal(["outlook", "почта", "из"], russian.Words);
        Assert.Equal(text, russian.Text);

        var plain = SearchQuery.From(new SearchProductsRequest(text, null, null));
        Assert.Contains("российский", plain.Words);

        var onlyOrigin = SearchQuery.From(new SearchProductsRequest("российский аналог", new SearchFilters(IsRussian: true), null));
        Assert.Equal(["российский", "аналог"], onlyOrigin.Words);
    }

    [Fact]
    public void Limit_defaults_to_five_and_is_clamped()
    {
        Assert.Equal(5, SearchQuery.From(new SearchProductsRequest("x", null, null)).Limit);
        Assert.Equal(5, SearchQuery.From(new SearchProductsRequest("x", null, 50)).Limit);
        Assert.Equal(1, SearchQuery.From(new SearchProductsRequest("x", null, 0)).Limit);
        Assert.Equal(3, SearchQuery.From(new SearchProductsRequest("x", null, 3)).Limit);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Empty_query_is_rejected(string? query)
    {
        Assert.Throws<SearchValidationException>(() => SearchQuery.From(new SearchProductsRequest(query, null, null)));
    }

    [Fact]
    public void Only_available_is_off_by_default()
    {
        Assert.False(NormalizedFilters.From(null).OnlyAvailable);
        Assert.False(NormalizedFilters.From(new SearchFilters()).OnlyAvailable);
        Assert.True(NormalizedFilters.From(new SearchFilters(OnlyAvailable: true)).OnlyAvailable);
    }

    [Theory]
    [InlineData("Софт", NormalizedFilters.Software)]
    [InlineData("software", NormalizedFilters.Software)]
    [InlineData("железо", NormalizedFilters.Hardware)]
    [InlineData("электроника", NormalizedFilters.Hardware)]
    [InlineData(" ", null)]
    public void Product_type_synonyms(string value, string? expected)
    {
        Assert.Equal(expected, NormalizedFilters.ProductTypeOf(value));
    }

    [Fact]
    public void Unknown_product_type_is_rejected()
    {
        Assert.Throws<SearchValidationException>(() => NormalizedFilters.ProductTypeOf("мебель"));
    }
}

public sealed class FilterSqlTests
{
    [Fact]
    public void No_filters_is_true()
    {
        var (sql, parameters) = NormalizedFilters.From(null).ToSql();

        Assert.Equal("TRUE", sql);
        Assert.Empty(parameters);
    }

    [Fact]
    public void All_filters_are_combined_with_and_and_parameterized()
    {
        var filters = NormalizedFilters.From(new SearchFilters(
            Vendor: " Kasper%_sky ", CategoryId: 42, InRuRegistry: true, OrgType: "Государственная", ProductType: "софт",
            OnlyAvailable: true));

        var (sql, parameters) = filters.ToSql();

        Assert.Equal(
            "g.vendor ILIKE @f_vendor ESCAPE '\\' AND g.category_ids @> ARRAY[@f_category]::bigint[] AND " +
            "g.in_ru_registry = @f_registry AND " +
            "(cardinality(g.org_types) = 0 OR EXISTS (SELECT 1 FROM unnest(g.org_types) o WHERE lower(o) = lower(@f_org))) AND " +
            "g.product_type = @f_product_type AND g.available",
            sql);
        var values = parameters.ToDictionary(p => p.ParameterName, p => p.Value);
        Assert.Equal("%Kasper\\%\\_sky%", values["f_vendor"]);
        Assert.Equal(42L, values["f_category"]);
        Assert.Equal(true, values["f_registry"]);
        Assert.Equal("Государственная", values["f_org"]);
        Assert.Equal("софт", values["f_product_type"]);
    }

    [Fact]
    public void Russian_filter_is_separate_from_registry()
    {
        var (sql, parameters) = NormalizedFilters.From(new SearchFilters(IsRussian: true)).ToSql();

        Assert.Equal("g.is_russian = @f_russian", sql);
        Assert.Equal(true, Assert.Single(parameters).Value);
    }

    [Fact]
    public void Registry_false_is_a_filter_too()
    {
        var (sql, _) = NormalizedFilters.From(new SearchFilters(InRuRegistry: false)).ToSql();

        Assert.Equal("g.in_ru_registry = @f_registry", sql);
    }
}

public sealed class HitFormatterTests
{
    [Fact]
    public void Short_is_category_leaf_and_description()
    {
        Assert.Equal("Почтовые клиенты. Платформа: Windows",
            HitFormatter.Short("Сеть и интернет / Почтовые клиенты", "Платформа: Windows"));
        Assert.Equal("Ноутбуки", HitFormatter.Short("Ноутбуки", null));
        Assert.Null(HitFormatter.Short(null, " "));
        Assert.True(HitFormatter.Short("A", new string('x', 50) + " " + new string('y', 200))!.Length <= HitFormatter.MaxShortLength);
    }

    [Fact]
    public void Varying_params_are_summarized()
    {
        var varying = HitFormatter.Varying(
            """{"users_max":[5,10,20,50,100],"term_months":[12,24,null],"license_type":["a","b","c","d","e","f"]}""");

        Assert.Equal("5–100", varying!["users_max"]);
        Assert.Equal("12, 24", varying["term_months"]);
        Assert.Equal("a, b, c, d +2", varying["license_type"]);
    }

    [Fact]
    public void Varying_params_are_capped_and_empty_is_null()
    {
        var many = new JsonObject();
        for (var i = 0; i < 10; i++)
        {
            many[$"p{i}"] = new JsonArray("x", "y");
        }

        Assert.Equal(HitFormatter.MaxVaryingParams, HitFormatter.Varying(many.ToJsonString())!.Count);
        Assert.Null(HitFormatter.Varying("{}"));
        Assert.Null(HitFormatter.Varying(null));
    }

    [Fact]
    public void Prices_lose_trailing_zeros()
    {
        Assert.Equal("47808", HitFormatter.Price(47808.00m)!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal("10.5", HitFormatter.Price(10.50m)!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Null(HitFormatter.Price(null));
    }
}

public sealed class NameTermsTests
{
    [Fact]
    public void Keeps_variant_words_missing_from_the_name_and_drops_short_numbers()
    {
        var terms = ProductGroupBuilder.NameTerms(
            [
                "MDaemon Technologies, Ltd. MDaemon Messaging Server Standard (лицензия на 1 год), 50 пользователей",
                "MDaemon Technologies, Ltd. MDaemon Messaging Server Pro KL4863 2024, 100 пользователей",
            ],
            "MDaemon Messaging Server",
            "MDaemon Technologies, Ltd.");

        Assert.Equal("Standard лицензия на год пользователей Pro KL4863 2024", terms);
    }
}

public sealed class ArticleCodesTests
{
    [Theory]
    [InlineData("https://store.softline.ru/kaspersky/kl4863rakdq-4926/", 4926, "kl4863rakdq")]
    [InlineData("https://store.softline.ru/drweb/lbs-ac-12m-1-b3-533197/", 533197, "lbs-ac-12m-1-b3")]
    [InlineData("https://store.softline.ru/Microsoft/EMJ-00557-ANNIV2018-225618/", 225618, "emj-00557-anniv2018")]
    [InlineData("https://store.softline.ru/aros/-538711/", 538711, null)] // no article
    [InlineData("https://store.softline.ru/telerik/4621-357269/", 357269, null)] // a bare number is not a code
    [InlineData("https://store.softline.ru/kaspersky/kl4863rakdq-4926/", 1, null)] // the tail is not this offer's id
    [InlineData(null, 1, null)]
    public void Article_is_the_url_slug_before_the_offer_id(string? url, long offerId, string? expected)
    {
        Assert.Equal(expected, ProductGroupBuilder.ArticleOf(url, offerId));
    }

    [Theory]
    [InlineData("https://store.softline.ru/cronos/-503681/", "cronos")]
    [InlineData("https://store.softline.ru/drweb/lbs-ac-12m-1-b3-533197/", "drweb")]
    [InlineData("https://store.softline.ru/sm/-471126/", null)] // too short
    [InlineData("https://store.softline.ru/catalog/", null)]
    public void Vendor_slug_is_the_segment_before_the_article(string url, string? expected)
    {
        Assert.Equal(expected, ProductGroupBuilder.VendorSlugOf(url));
    }

    [Fact]
    public void Card_codes_are_distinct_slugs_and_articles_of_its_variants()
    {
        GroupOffer Offer(long id, string url) => new(id, "Kaspersky Endpoint Security", "Kaspersky", null, url, null, 100, true, null,
            new Dictionary<string, IReadOnlyList<string>>(), null, null, null, [], [], false, null, "софт");

        var card = ProductGroupBuilder.Build(3953, [
            Offer(4926, "https://store.softline.ru/kaspersky/kl4863rakdq-4926/"),
            Offer(4927, "https://store.softline.ru/kaspersky/kl4863ramdq-4927/"),
            Offer(4928, "https://store.softline.ru/kaspersky/-4928/"),
        ], new Dictionary<long, CategoryNode>());

        Assert.Equal("kaspersky kl4863rakdq kl4863ramdq", card.Codes);
    }
}
