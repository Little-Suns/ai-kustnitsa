using Catalog.Feed;

namespace Catalog.Tests;

public sealed class GroupNamerTests
{
    [Fact]
    public void MDaemon_variants_share_product_name_without_license_and_users()
    {
        string[] names =
        [
            "MDaemon Technologies, Ltd. MDaemon Messaging Server (лицензия с подпиской на обновления на 1 год), 100 пользователей",
            "MDaemon Technologies, Ltd. MDaemon Messaging Server (лицензия с подпиской на обновления на 1 год), 5 пользователей",
            "MDaemon Technologies, Ltd. MDaemon Messaging Server (продление подписки на обновления на 1 год), 50 пользователей",
            "MDaemon Technologies, Ltd. MDaemon Messaging Server (продление просроченной подписки на обновления на 1 год), 10",
        ];

        Assert.Equal("MDaemon Messaging Server", GroupNamer.Name(names, "MDaemon Technologies, Ltd."));
    }

    [Fact]
    public void Kaspersky_variants_lose_term_and_devices()
    {
        string[] names =
        [
            "Kaspersky Premium + Who Calls лицензия Base Download Pack Russian Edition на 1 год и на 10 устройств",
            "Kaspersky Premium + Who Calls лицензия Base Download Pack Russian Edition на 1 год и на 5 устройств",
            "Kaspersky Premium + Who Calls лицензия Base Download Pack Russian Edition на 1 год и на 3 устройства",
        ];

        Assert.Equal("Kaspersky Premium + Who Calls", GroupNamer.Name(names, "«Лаборатория Касперского»"));
    }

    [Fact]
    public void Kaspersky_report_variants_lose_license_and_term()
    {
        string[] names =
        [
            "Аналитические отчеты об APT-Угрозах, Основные результаты расследований продление лицензии на 1 год",
            "Аналитические отчеты об APT-Угрозах, Основные результаты расследований лицензия на 1 год",
            "Аналитические отчеты об APT-Угрозах, Основные результаты расследований лицензия на 2 года",
        ];

        Assert.Equal(
            "Аналитические отчеты об APT-Угрозах, Основные результаты расследований",
            GroupNamer.Name(names, "«Лаборатория Касперского»"));
    }

    [Fact]
    public void Adobe_variants_drop_repeated_vendor_and_license_parenthesis()
    {
        string[] names =
        [
            "Adobe Systems Adobe Photoshop Elements (бессрочная лицензия для коммерческих организаций), 2020 Windows Russian AOO",
            "Adobe Systems Adobe Photoshop Elements (бессрочная лицензия для академических организаций), версия 2018 Windows Russian",
            "Adobe Systems Adobe Photoshop Elements (бессрочная лицензия для государственных организаций), версия 2021 Windows",
        ];

        Assert.Equal("Adobe Photoshop Elements", GroupNamer.Name(names, "Adobe Systems"));
    }

    [Fact]
    public void Differently_spelled_variants_fall_back_to_the_most_frequent_name()
    {
        string[] names =
        [
            "Microsoft Office Outlook 2019 (лицензия Open License + Software Assurance, LicSAPk), Single No Level",
            "Microsoft Office Outlook 2019 (для государственных организаций: Лицензия Open License + Software Assurance, LicSAPk),",
            "Microsoft Office Outlook 2019 (лицензия OpenLicensePack), Single OLP NL",
            "Microsoft Outlook 2019 (Academic OLP), 1 PC",
        ];

        Assert.Equal("Microsoft Office Outlook 2019", GroupNamer.Name(names, "Программы и лицензии Microsoft Corporation"));
    }

    [Fact]
    public void Prefix_equal_to_vendor_falls_back_to_a_product_name()
    {
        string[] names =
        [
            "Timberlake Consultants Limited OxMetrics Professional 7 (сетевая лицензия), 5 пользователей",
            "Timberlake Consultants Limited OxMetrics Professional 7 (сетевая лицензия), 10 пользователей",
            "Timberlake Consultants Limited Stata 18 (лицензия), 1 пользователь",
        ];

        Assert.Equal("Timberlake Consultants Limited OxMetrics Professional 7", GroupNamer.Name(names, "Timberlake Consultants Limited"));
    }

    [Theory]
    [InlineData("PRO32 Endpoint Security Standard версия на 1 год  и 100 узлов", "PRO32 Endpoint Security Standard")]
    [InlineData("Доктор Веб Комплексная защита, без компонентов на 1 год на 100 ПК", "Доктор Веб Комплексная защита")]
    [InlineData("Альт-Инвест 7 (лицензия), Корпоративная лицензия на 5 рабочих мест", "Альт-Инвест 7")]
    [InlineData("Microsoft Common Area Phone (подписка на 1 год), цена за 1 лицензию", "Microsoft Common Area Phone")]
    [InlineData("Adobe InCopy CC, лицензия, 12 мес.", "Adobe InCopy CC")]
    [InlineData("RX@Etersoft (лицензия), на 5 пользователей", "RX@Etersoft")]
    [InlineData("e-iceblue Spire.Office for C++ (подписка), Версия Site Small Business", "e-iceblue Spire.Office for C++")]
    [InlineData("Microsoft Core Infrastructure Server Suite Datacenter (License &amp; software assurance, Open Value), 2 cores",
        "Microsoft Core Infrastructure Server Suite Datacenter")]
    public void Single_name_tails(string name, string expected)
    {
        Assert.Equal(expected, GroupNamer.Name([name], null));
    }

    [Theory]
    [InlineData("Монитор Philips 27E1N1800AE 27.0-inch черный")]
    [InlineData("Оперативная память Kingston FURY Beast White KF556C40BW-32, RTL")]
    [InlineData("ИБП Импульс ЮНИОР СМАРТ 2200ВА / 1320Вт JS22223")]
    public void Electronics_names_are_kept(string name)
    {
        Assert.Equal(name, GroupNamer.Name([name], "Any"));
    }

    [Fact]
    public void Brand_vendor_is_kept_when_product_does_not_repeat_it()
    {
        Assert.Equal("Доктор Веб Комплексная защита", GroupNamer.StripVendorDuplicate("Доктор Веб Комплексная защита", "Доктор Веб"));
        Assert.Equal("Adobe Photoshop", GroupNamer.StripVendorDuplicate("Adobe Systems Adobe Photoshop", "Adobe Systems"));
    }

    [Fact]
    public void Html_entities_are_decoded()
    {
        Assert.Equal("Step-up license & software assurance – A", GroupNamer.NormalizeText("Step-up license &amp; software&nbsp;assurance &ndash; A"));
    }
}
