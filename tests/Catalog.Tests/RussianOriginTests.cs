using Catalog.Feed;

namespace Catalog.Tests;

public sealed class RussianOriginTests
{
    private static readonly RussianVendors Vendors = RussianVendors.Parse(
    [
        "# comment",
        "«Лаборатория Касперского»",
        "Группа Астра   # inline comment",
        "",
        "Смарт-Cофт",
    ]);

    private static GroupOffer Offer(string name, string? vendor = "Some Vendor", bool registry = false, string? description = null) =>
        new(1, name, vendor, null, null, null, 100, true, description,
            new Dictionary<string, IReadOnlyList<string>>(), null, null, null, [], [], registry, null, "софт");

    // Real offer names of the feed.
    [Theory]
    [InlineData("Программный комплекс Solar webProxy версии 4, реестровый № в Едином реестре российских программ 1234")]
    [InlineData("Овионт Информ Модуль о контролируемых сделках , включено в реестр рос, ПО №5469 от 10.06.2019")]
    [InlineData("Postgres Pro Shardman, зарегистрировано в едином реестре российских программ для ЭВМ")]
    [InlineData("РОСА «Менеджер ресурсов» (лицензии), (Реестр) 1 host + 1 год стандартной технической поддержки")]
    [InlineData("РОСА Хром (Универсальные операционные системы, ОС реестр), сервер")]
    [InlineData("Система внесена в Единый реестр российской радиоэлектронной продукции")]
    [InlineData("Продукт из РРПО")]
    public void Registry_mentions_are_detected(string text) => Assert.True(RussianOrigin.MentionsRegistry(text));

    [Theory]
    [InlineData("RosreestrXML Конвертер XML-файлов, предоставляемых Росреестром, в печатное представление")]
    [InlineData("ООО «ЭСТИ» ГИС Аксиома (обновление в течение года), Росреестр")]
    [InlineData("«Информ-Сервис» Программный комплекс ИС Реестр имущества (подписка на 1 год)")]
    [InlineData("VAS Experts СКАТ DPI (опция black, фильтрация по реестру запрещенных сайтов и черный список)")]
    [InlineData("Mail4Windows (лицензия), Страхование Отчет Реестр предоставленных медицинских услуг")]
    [InlineData("Kaspersky Endpoint Security для бизнеса")]
    [InlineData(null)]
    public void Other_registries_and_plain_names_are_not_mentions(string? text) => Assert.False(RussianOrigin.MentionsRegistry(text));

    [Theory]
    [InlineData("«Лаборатория Касперского»")]
    [InlineData("Лаборатория Касперского")]
    [InlineData("\"лаборатория  касперского\"")]
    [InlineData("Группа Астра")]
    [InlineData("Смарт-Cофт")]
    public void Vendor_list_matches_ignoring_case_quotes_and_spacing(string vendor) => Assert.True(Vendors.Contains(vendor));

    [Theory]
    [InlineData("Группа Астра Linux")]
    [InlineData("Астра")]
    [InlineData("Microsoft Corporation")]
    [InlineData(null)]
    public void Vendor_list_matches_whole_names_only(string? vendor) => Assert.False(Vendors.Contains(vendor));

    [Fact]
    public void Comments_and_blank_lines_are_skipped() => Assert.Equal(3, Vendors.Count);

    [Fact]
    public void Sources_are_listed_in_priority_order()
    {
        var offers = new[]
        {
            Offer("Astra Linux Special Edition", "Группа Астра", registry: true),
            Offer("Astra Linux Special Edition (Реестр)", "Группа Астра"),
        };

        Assert.Equal([RussianSource.Registry, RussianSource.Name, RussianSource.VendorList],
            RussianOrigin.Sources(offers, "Группа Астра", Vendors));
    }

    [Fact]
    public void Description_mention_counts_as_name_source()
    {
        var offers = new[] { Offer("Сервер Sirius", "BITBLAZE", description: "внесена в Единый реестр российской радиоэлектронной продукции") };

        Assert.Equal([RussianSource.Name], RussianOrigin.Sources(offers, "BITBLAZE", Vendors));
    }

    [Fact]
    public void Foreign_product_without_signs_has_no_sources() =>
        Assert.Empty(RussianOrigin.Sources([Offer("MDaemon Messaging Server", "MDaemon Technologies, Ltd.")], "MDaemon Technologies, Ltd.", Vendors));

    [Fact]
    public void Shipped_vendor_list_loads_and_has_key_vendors()
    {
        var shipped = RussianVendors.Load(RussianVendors.DefaultPath);

        Assert.True(shipped.Count > 100);
        foreach (var vendor in new[] { "«Лаборатория Касперского»", "Доктор Веб", "Группа Астра", "BaseALT", "РЕД СОФТ", "МойОфис", "АО «Р7»" })
        {
            Assert.True(shipped.Contains(vendor), vendor);
        }

        Assert.False(shipped.Contains("Программы и лицензии Microsoft Corporation"));
        Assert.False(shipped.Contains("Кредо-Диалог"));
    }

    [Fact]
    public void Builder_marks_card_and_search_text()
    {
        var card = ProductGroupBuilder.Build(7, [Offer("Kaspersky Endpoint Security для бизнеса", "«Лаборатория Касперского»")],
            new Dictionary<long, CategoryNode>(), Vendors);

        Assert.True(card.IsRussian);
        Assert.False(card.InRuRegistry);
        Assert.Equal([RussianSource.VendorList], card.RussianSources!);
        Assert.Contains("Российский продукт", card.SearchText);

        var foreign = ProductGroupBuilder.Build(8, [Offer("MDaemon Messaging Server")], new Dictionary<long, CategoryNode>());
        Assert.False(foreign.IsRussian);
        Assert.DoesNotContain("Российский", foreign.SearchText);
    }
}
