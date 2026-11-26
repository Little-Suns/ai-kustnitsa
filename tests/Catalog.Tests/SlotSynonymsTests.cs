using Catalog.Tools;

namespace Catalog.Tests;

public sealed class SlotSynonymsTests
{
    private static readonly string[] LicenseTypes = ["Полная версия", "Продление", "Обновление", "Миграция", "Техподдержка"];
    private static readonly string[] OrgTypes = ["Коммерческая", "Государственная", "Академическая", "Некоммерческая"];

    [Theory]
    [InlineData("новая", "Полная версия")]
    [InlineData("Новая лицензия", "Полная версия")]
    [InlineData("покупка", "Полная версия")]
    [InlineData("полная версия", "Полная версия")]
    [InlineData("продление", "Продление")]
    [InlineData("продлить подписку", "Продление")]
    [InlineData("обновление", "Обновление")]
    [InlineData("upgrade", "Обновление")]
    [InlineData("кросс-грейд", "Миграция")]
    [InlineData("техподдержка", "Техподдержка")]
    public void License_type(string text, string expected)
    {
        Assert.Equal(expected, SlotSynonyms.Resolve(OfferDims.LicenseType, text, LicenseTypes));
    }

    [Theory]
    [InlineData("коммерческая", "Коммерческая")]
    [InlineData("ООО", "Коммерческая")]
    [InlineData("бизнес", "Коммерческая")]
    [InlineData("гос", "Государственная")]
    [InlineData("госучреждение", "Государственная")]
    [InlineData("образование", "Академическая")]
    [InlineData("вуз", "Академическая")]
    [InlineData("некоммерческая", "Некоммерческая")]
    [InlineData("частная компания", "Коммерческая")]
    public void Org_type(string text, string expected)
    {
        Assert.Equal(expected, SlotSynonyms.Resolve(OfferDims.OrgType, text, OrgTypes));
    }

    [Theory]
    [InlineData("частное лицо", "Для дома")]
    [InlineData("физлицо", "Для дома")]
    [InlineData("частная компания", "Коммерческая")]
    [InlineData("юридическое лицо", "Коммерческая")]
    public void Private_person_is_home_not_commercial(string text, string expected)
    {
        Assert.Equal(expected, SlotSynonyms.Resolve(OfferDims.OrgType, text, [.. OrgTypes, "Для дома"]));
    }

    [Fact]
    public void Bare_private_is_ambiguous()
    {
        Assert.Null(SlotSynonyms.Resolve(OfferDims.OrgType, "частный", [.. OrgTypes, "Для дома"]));
    }

    [Fact]
    public void Synonym_resolves_only_to_values_that_exist()
    {
        Assert.Equal("Full", SlotSynonyms.Resolve(OfferDims.LicenseType, "новая", ["Full", "Продление"]));
        Assert.Null(SlotSynonyms.Resolve(OfferDims.LicenseType, "новая", ["Продление"]));
    }

    [Fact]
    public void Unknown_text_falls_back_to_a_unique_substring()
    {
        Assert.Equal("Эльбрус (VLIW)", SlotSynonyms.Resolve("platform", "эльбрус", ["x86-64", "Эльбрус (VLIW)"]));
        Assert.Equal("Сервер с СУБД", SlotSynonyms.Resolve("Назначение", "субд", ["Сервер", "Сервер с СУБД"]));
        Assert.Null(SlotSynonyms.Resolve("Назначение", "сервер с", ["Сервер с 2 сокетами", "Сервер с СУБД"]));
    }

    [Theory]
    [InlineData("любой")]
    [InlineData("Не важно")]
    [InlineData("any")]
    public void Any_markers(string text)
    {
        Assert.True(SlotSynonyms.IsAny(text));
    }
}
