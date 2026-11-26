using System.Net;
using System.Net.Http.Json;
using System.Text;
using Catalog.Search;

namespace Catalog.Tests.Search;

[Collection(SearchCollection.Name)]
public sealed class ProductSearchTests(SearchFixture fx)
{
    [Fact]
    public async Task Named_product_is_first_even_when_another_card_shares_more_words()
    {
        // "Standard" is also in "Microsoft Exchange Server 2019 Standard" (a mail server too).
        var response = await fx.SearchAsync("нужен MDaemon Standard");

        Assert.Equal(ProductSearchService.ModeHybrid, response.Mode);
        var top = response.Results[0];
        Assert.Equal("10", top.GroupId);
        Assert.Equal("MDaemon Messaging Server Standard", top.Name);
        Assert.Equal(1000m, top.PriceMin);
        Assert.Equal(5000m, top.PriceMax);
        Assert.Equal("5, 50", top.VaryingParams!["users_max"]);
        Assert.Equal("https://store.test/mdaemon-101/", top.Url);
    }

    // T-512: the vendor word "linux" of "Linux Center" no longer pulls MeeGo above the product the query names.
    [Fact]
    public async Task Product_named_by_several_words_beats_a_vendor_sharing_one_word()
    {
        var response = await fx.SearchAsync("Astra Linux Special Edition сервер бессрочная");

        Assert.Equal("30", response.Results[0].GroupId);
    }

    // T-512: an exactly named card without a price is first, ahead of sellable cards of the same vendor.
    [Fact]
    public async Task Exact_name_beats_availability()
    {
        var response = await fx.SearchAsync("Microsoft Power BI");

        var top = response.Results[0];
        Assert.Equal("90", top.GroupId);
        Assert.False(top.Available);
        Assert.Null(top.PriceMin);
    }

    // T-512: article codes come from offer URLs; a code of another license band finds the same product line.
    [Theory]
    [InlineData("KL4863RAKDQ")]
    [InlineData("kl4863rapfs")]
    [InlineData("КП на артикул kl4863rapfs")]
    public async Task Article_codes_find_the_product(string query)
    {
        var response = await fx.SearchAsync(query);

        Assert.Equal("21", response.Results[0].GroupId);
    }

    [Fact]
    public async Task Vector_part_finds_cards_without_shared_words()
    {
        // No lexeme of "laptop" is in the catalog: only the (fake) embeddings connect it to "Ноутбук".
        var response = await fx.SearchAsync("laptop");

        Assert.Equal("o:401", response.Results[0].GroupId);
    }

    [Fact]
    public async Task Russian_morphology_and_task_queries_find_mail_protection()
    {
        var response = await fx.SearchAsync("защитить почту и файлы на 50 сотрудников");

        Assert.Contains(response.Results, r => r.GroupId == "20");
    }

    [Fact]
    public async Task Registry_filter_returns_only_registry_cards()
    {
        var response = await fx.SearchAsync("операционная система", new SearchFilters(InRuRegistry: true));

        Assert.NotEmpty(response.Results);
        Assert.All(response.Results, r => Assert.True(r.InRuRegistry));
        Assert.Equal(["30", "31"], response.Results.Select(r => r.GroupId).Order());
    }

    [Fact]
    public async Task Russian_filter_adds_vendor_list_and_name_sources_to_registry()
    {
        var antivirus = await fx.SearchAsync("российский антивирус", new SearchFilters(IsRussian: true));
        Assert.Equal(["20", "21", "40"], antivirus.Results.Where(r => r.GroupId is "20" or "21" or "40").Select(r => r.GroupId).Order());
        Assert.All(antivirus.Results, r => Assert.True(r.IsRussian));
        var kes = Assert.Single(antivirus.Results, r => r.GroupId == "21");
        Assert.False(kes.InRuRegistry);
        Assert.Equal(["vendor_list"], kes.RussianSources);

        var os = await fx.SearchAsync("российская операционная система", new SearchFilters(IsRussian: true));
        var astra = Assert.Single(os.Results, r => r.GroupId == "30");
        Assert.Equal(["registry", "vendor_list"], astra.RussianSources);

        var deals = await fx.SearchAsync("контролируемые сделки", new SearchFilters(IsRussian: true));
        Assert.Equal(["name"], Assert.Single(deals.Results, r => r.GroupId == "60").RussianSources);

        // "Росреестр" in the name is not the software registry; MDaemon / Exchange are foreign.
        var foreign = await fx.SearchAsync("конвертер Росреестр почтовый сервер", new SearchFilters(IsRussian: false));
        Assert.Contains(foreign.Results, r => r.GroupId == "70");
        Assert.All(foreign.Results, r => Assert.False(r.IsRussian));
        Assert.All(foreign.Results, r => Assert.Null(r.RussianSources));
    }

    [Fact]
    public async Task Unavailable_cards_are_found_by_default_without_prices_and_excluded_by_only_available()
    {
        var all = await fx.SearchAsync("Dr.Web антивирус");
        var drweb = Assert.Single(all.Results, r => r.GroupId == "40");
        Assert.False(drweb.Available);
        Assert.Null(drweb.PriceMin);
        Assert.Null(drweb.PriceMax);

        var available = await fx.SearchAsync("Dr.Web антивирус", new SearchFilters(OnlyAvailable: true));
        Assert.DoesNotContain(available.Results, r => r.GroupId == "40");
        Assert.All(available.Results, r => Assert.True(r.Available));
    }

    [Fact]
    public async Task Category_filter_includes_subcategories()
    {
        // Category 3 is the parent of 4 (antivirus cards); mail servers in 2 are excluded.
        var response = await fx.SearchAsync("почта сервер антивирус", new SearchFilters(CategoryId: 3));

        Assert.NotEmpty(response.Results);
        Assert.All(response.Results, r => Assert.Contains(r.GroupId, new[] { "20", "21", "40" }));
    }

    [Fact]
    public async Task Org_type_filter_keeps_matching_and_unrestricted_cards()
    {
        var response = await fx.SearchAsync("Kaspersky антивирус", new SearchFilters(OrgType: "государственная"));

        Assert.Contains(response.Results, r => r.GroupId == "21");
        Assert.DoesNotContain(response.Results, r => r.GroupId == "20"); // commercial only
        Assert.Contains(response.Results, r => r.GroupId == "40");       // no org types: not restricted
    }

    [Fact]
    public async Task Vendor_and_product_type_filters()
    {
        var kaspersky = await fx.SearchAsync("антивирус почта", new SearchFilters(Vendor: "касперск"));
        Assert.NotEmpty(kaspersky.Results);
        Assert.All(kaspersky.Results, r => Assert.Contains("Касперского", r.Vendor));

        var hardware = await fx.SearchAsync("ноутбук сервер", new SearchFilters(ProductType: "hardware"));
        Assert.Equal(["o:401"], hardware.Results.Select(r => r.GroupId));
    }

    [Fact]
    public async Task Limit_is_capped_at_five()
    {
        var response = await fx.SearchAsync("сервер антивирус система ноутбук почта", limit: 50);

        Assert.InRange(response.Results.Count, 1, SearchQuery.MaxLimit);
    }

    [Fact]
    public async Task Bad_requests_are_rejected()
    {
        var empty = await fx.Client.PostAsJsonAsync("/tools/search_products", new SearchProductsRequest(" ", null, null));
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);

        var badType = await fx.Client.PostAsJsonAsync("/tools/search_products",
            new SearchProductsRequest("ноутбук", new SearchFilters(ProductType: "мебель"), null));
        Assert.Equal(HttpStatusCode.BadRequest, badType.StatusCode);
    }

    [Fact]
    public async Task Response_is_compact_snake_case_with_cyrillic_unescaped()
    {
        var response = await fx.Client.PostAsJsonAsync("/tools/search_products", new SearchProductsRequest("нужен MDaemon", null, null));
        var json = await response.Content.ReadAsStringAsync();

        Assert.Contains("\"group_id\":\"10\"", json);
        Assert.Contains("\"price_min\":1000,", json);
        Assert.Contains("Почтовые клиенты", json);
        Assert.True(Encoding.UTF8.GetByteCount(json) < 2500, $"{Encoding.UTF8.GetByteCount(json)} bytes");
    }

    [Fact]
    public async Task Search_falls_back_to_full_text_when_the_embeddings_provider_fails()
    {
        fx.Embeddings.Fail = true;
        try
        {
            var response = await fx.SearchAsync("нужен MDaemon Standard");

            Assert.Equal(ProductSearchService.ModeFullText, response.Mode);
            Assert.Equal("10", response.Results[0].GroupId);
        }
        finally
        {
            fx.Embeddings.Fail = false;
        }
    }

    [Fact]
    public async Task Indexer_embeds_only_changed_and_new_cards_and_drops_deleted()
    {
        var again = await fx.IndexAsync();
        Assert.Equal(0, again.Indexed);

        await fx.ExecuteAsync("UPDATE catalog.product_groups SET search_text = search_text || ' обновлено' WHERE key = '50'");
        var changed = await fx.IndexAsync();
        Assert.Equal(1, changed.Indexed);

        // Simulates a feed import that replaced the cards: embeddings survive, only the difference is processed.
        await fx.ExecuteAsync(
            """
            INSERT INTO catalog.product_groups (key, name, category_ids, offer_ids, offer_count, available_count, available,
                in_ru_registry, org_types, varying_params, common_params, search_text)
            VALUES ('o:999', 'Временная карточка', '{}', '{999}', 1, 0, false, false, '{}', '{}', '{}', 'Временная карточка')
            """);
        Assert.Equal(1, (await fx.IndexAsync()).Indexed);

        await fx.ExecuteAsync("DELETE FROM catalog.product_groups WHERE key = 'o:999'");
        var removed = await fx.IndexAsync();
        Assert.Equal(0, removed.Indexed);
        Assert.Equal(1, removed.Removed);
        Assert.Equal(14, removed.Total);
    }
}
