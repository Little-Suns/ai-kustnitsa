using Catalog.Feed;

namespace Catalog.Tests;

public sealed class OfferNormalizerTests
{
    [Theory]
    [InlineData("MDaemon Technologies, Ltd. MDaemon Messaging Server (лицензия с подпиской на обновления на 1 год), 50 пользователей", 50)]
    [InlineData("Альт-Инвест 7 (лицензия), Корпоративная лицензия на 5 рабочих мест", 5)]
    [InlineData("Microsoft SharePoint Online Plan 1, Подписка на 1 рабочее место на 1 год", 1)]
    [InlineData("Smartsheet (версия Advance Large Enterprise), стоимость лицензии на 1 пользователя", 1)]
    [InlineData("Qoppa Software jPDFViewer (комплект лицензий), более 10000 пользователей", 10000)]
    [InlineData("Some Product, 1 000 пользователей", 1000)]
    [InlineData("Some Product (25 users)", 25)]
    [InlineData("Softinventive Lab Inc. 3.4.0, 3.4.0 Стандартная версия, 25 устройств", null)]
    [InlineData("SunRav Software BookOffice (лицензии), Лицензия на 1 ПК", null)]
    [InlineData("Adobe InCopy CC, лицензия, 12 мес.", null)]
    public void Users_from_name(string name, int? expected)
    {
        Assert.Equal(expected, OfferNormalizer.ParseUsersMax(null, name));
    }

    [Fact]
    public void Users_param_wins_over_name()
    {
        Assert.Equal(10, OfferNormalizer.ParseUsersMax("10", "MDaemon Messaging Server, 50 пользователей"));
    }

    [Theory]
    [InlineData("000")] // broken value in the feed ("100 000" cut off)
    [InlineData("другое или отсутствует")]
    [InlineData("")]
    public void Invalid_users_param_falls_back_to_name(string param)
    {
        Assert.Equal(50, OfferNormalizer.ParseUsersMax(param, "MDaemon Messaging Server, 50 пользователей"));
    }

    [Theory]
    [InlineData("12 мес.", 12)]
    [InlineData("36 мес.", 36)]
    [InlineData("1 мес.", 1)]
    [InlineData("1 год", 12)]
    [InlineData("2 года", 24)]
    [InlineData("5 лет", 60)]
    [InlineData("0.4600 мес.", null)]
    [InlineData("4106.7762 мес.", null)]
    [InlineData("мес.", null)]
    [InlineData("бессрочная", null)]
    [InlineData("Не определено", null)]
    [InlineData("другое или отсутствует", null)]
    [InlineData(null, null)]
    public void Term_months(string? value, int? expected)
    {
        Assert.Equal(expected, OfferNormalizer.ParseTermMonths(value));
    }

    [Theory]
    [InlineData("369", true)]
    [InlineData("12159", true)]
    [InlineData("другое или отсутствует", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void In_ru_registry(string? value, bool expected)
    {
        Assert.Equal(expected, OfferNormalizer.ParseInRuRegistry(value));
    }

    [Theory]
    [InlineData("другое или отсутствует", null)]
    [InlineData("  ", null)]
    [InlineData("Не определено", null)]
    [InlineData(" x86-64 ", "x86-64")]
    public void Clean(string? value, string? expected)
    {
        Assert.Equal(expected, OfferNormalizer.Clean(value));
    }

    [Fact]
    public void Normalize_offer_params()
    {
        var parameters = new List<KeyValuePair<string, string>>
        {
            new("Совместимая архитектура/платформа", "Эльбрус (VLIW)"),
            new("Срок действия", "24 мес."),
            new("Номер записи в реестре отечественного ПО", "3462"),
            new("Тип лицензии", "Полная версия"),
            new("Тип лицензии", "Техподдержка"),
            new("Тип организации", "Коммерческая"),
            new("Тип организации", "Государственная"),
            new("Тип организации", "другое или отсутствует"),
            new("К-во пользователей до", "другое или отсутствует"),
            new("К-во узлов", "250"),
            new("Тип продукта", "софт"),
        };

        var n = OfferNormalizer.Normalize("Kaspersky Endpoint Security, 250 пользователей", parameters);

        Assert.Equal(250, n.UsersMax);
        Assert.Equal(250, n.NodesMax);
        Assert.Equal(24, n.TermMonths);
        Assert.Equal(["Полная версия", "Техподдержка"], n.LicenseType);
        Assert.Equal(["Коммерческая", "Государственная"], n.OrgType);
        Assert.True(n.InRuRegistry);
        Assert.Equal("Эльбрус (VLIW)", n.Platform);
        Assert.Equal("софт", n.ProductType);
    }

    [Fact]
    public void Normalize_empty_params()
    {
        var n = OfferNormalizer.Normalize("Монитор Dell 27\"", []);

        Assert.Null(n.UsersMax);
        Assert.Null(n.TermMonths);
        Assert.Empty(n.LicenseType);
        Assert.Empty(n.OrgType);
        Assert.False(n.InRuRegistry);
        Assert.Null(n.Platform);
        Assert.Null(n.ProductType);
    }
}
