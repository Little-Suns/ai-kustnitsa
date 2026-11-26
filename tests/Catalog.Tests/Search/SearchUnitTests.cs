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
    [InlineData("нужен MDaemon Standard", "MDaemon", "MDaemon Technologies, Ltd.", 2)]
    [InlineData("нужен MDaemon Standard", "MDaemon Messaging Server", "MDaemon Technologies, Ltd.", 1)]
    [InlineData("mdaemon", "MDaemon Messaging Server", null, 2)] // whole query inside the name
    [InlineData("Астра линукс", "Astra Linux Special Edition", "Группа Астра", 1)]
    [InlineData("антивирус для почты", "MDaemon AntiVirus", "MDaemon Technologies, Ltd.", 0)]
    [InlineData("нужен софт для группы", "Something", "Группа Компаний", 0)] // vendor noise words do not count
    [InlineData("windows", "Win", null, 0)] // too short to be a name match
    [InlineData("ёлка", "Елка", null, 2)]
    public void Scores_name_and_vendor_mentions(string query, string name, string? vendor, int expected)
    {
        Assert.Equal(expected, ExactMatch.Score(query, name, vendor));
    }

    [Fact]
    public void Name_must_match_whole_words()
    {
        Assert.Equal(0, ExactMatch.Score("нужен MDaemonX", "MDaemon", null));
    }

    [Fact]
    public void Rank_orders_by_score_then_by_candidate_order()
    {
        var ranked = ExactMatch.Rank("нужен MDaemon", [
            ("1", "MDaemon ActiveSync", "MDaemon Technologies"),
            ("2", "Exchange", "Microsoft"),
            ("3", "MDaemon", "MDaemon Technologies"),
            ("4", "MDaemon AntiVirus", "MDaemon Technologies"),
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
