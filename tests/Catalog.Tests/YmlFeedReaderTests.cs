using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Catalog.Feed;

namespace Catalog.Tests;

public sealed class YmlFeedReaderTests
{
    private const string Feed = """
        <?xml version="1.0" encoding="UTF-8"?>
        <!DOCTYPE yml_catalog
        SYSTEM "shops.dtd">
        <yml_catalog date="2026-11-25 14:12">
          <shop>
            <name>store.softline.ru</name>
            <categories>
              <category id="8">Программы для работы с текстом</category>
              <category id="6" parentId="8">Распознавание &amp; речь</category>
            </categories>
            <offers>
              <offer id="504" group_id="556" available="false">
                <name>Adobe InCopy CC, лицензия, 12 мес.</name>
                <vendor>Adobe Systems</vendor>
                <vendorCode></vendorCode>
                <url>https://store.softline.ru/adobe/504/</url>
                <price>0.00</price>
                <oldprice>0.00</oldprice>
                <categoryId>6</categoryId>
                <picture>https://img/1.png</picture>
                <description><![CDATA[Срок действия: 12 мес. • Тип лицензии: подписка]]></description>
                <group_id>556</group_id>
                <param name="Срок действия">12 мес.</param>
                <param name="Язык интерфейса">Русская версия</param>
                <param name="Язык интерфейса">Мультиязычный</param>
                <param name="Тип продукта">софт</param>
              </offer>
              <offer id="19574" group_id="16940" available="true">
                <name>MDaemon Messaging Server, 50 пользователей</name>
                <price>12345.67</price>
                <oldprice>15000.00</oldprice>
                <sales_notes>от 1 шт.</sales_notes>
              </offer>
            </offers>
          </shop>
        </yml_catalog>
        """;

    [Fact]
    public void Reads_categories_and_offers_from_gzip()
    {
        var gz = new MemoryStream();
        using (var zip = new GZipStream(gz, CompressionLevel.Fastest, leaveOpen: true))
        {
            zip.Write(Encoding.UTF8.GetBytes(Feed));
        }

        gz.Position = 0;
        using var stream = new GZipStream(gz, CompressionMode.Decompress);

        var entries = YmlFeedReader.Read(stream).ToList();

        var categories = entries.OfType<FeedCategory>().ToList();
        Assert.Equal([new FeedCategory(8, null, "Программы для работы с текстом"), new FeedCategory(6, 8, "Распознавание & речь")],
            categories);

        var offers = entries.OfType<FeedOffer>().ToList();
        Assert.Equal(2, offers.Count);

        var adobe = offers[0];
        Assert.Equal(504, adobe.Id);
        Assert.Equal(556, adobe.GroupId);
        Assert.False(adobe.Available);
        Assert.Equal("Adobe InCopy CC, лицензия, 12 мес.", adobe.Name);
        Assert.Equal("Adobe Systems", adobe.Vendor);
        Assert.Equal(0m, adobe.Price);
        Assert.Null(adobe.OldPrice);
        Assert.Equal(6, adobe.CategoryId);
        Assert.Equal("https://img/1.png", adobe.Picture);
        Assert.StartsWith("Срок действия", adobe.Description);
        Assert.Equal(4, adobe.Params.Count);

        var mdaemon = offers[1];
        Assert.True(mdaemon.Available);
        Assert.Equal(12345.67m, mdaemon.Price);
        Assert.Equal(15000m, mdaemon.OldPrice);
        Assert.Equal("от 1 шт.", mdaemon.SalesNotes);
        Assert.Empty(mdaemon.Params);
    }

    [Fact]
    public void Repeated_params_become_json_arrays()
    {
        var offer = YmlFeedReader.Read(new MemoryStream(Encoding.UTF8.GetBytes(Feed))).OfType<FeedOffer>().First();

        var json = FeedImporter.ParamsToJson(offer.Params);

        var parsed = JsonSerializer.Deserialize<Dictionary<string, string[]>>(json)!;
        Assert.Equal(["Русская версия", "Мультиязычный"], parsed["Язык интерфейса"]);
        Assert.Equal(["12 мес."], parsed["Срок действия"]);
        Assert.Contains("Русская версия", json); // Cyrillic is not \u-escaped
    }

    [Theory]
    [InlineData("690,30", "690.30")]
    [InlineData("690.30", "690.30")]
    [InlineData("12 345,67", "12345.67")]
    [InlineData("1,234.50", "1234.50")]
    [InlineData("17080", "17080")]
    public void Price_with_a_decimal_comma_is_not_multiplied_by_100(string text, string expected)
    {
        var offer = ReadSingle($"""<offer id="1" available="true"><name>X</name><price>{text}</price></offer>""");

        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), offer.Price);
    }

    [Fact]
    public void Offer_without_available_attribute_is_available_as_yml_says()
    {
        Assert.True(ReadSingle("""<offer id="1"><name>X</name><price>10</price></offer>""").Available);
        Assert.False(ReadSingle("""<offer id="1" available="false"><name>X</name><price>10</price></offer>""").Available);
    }

    private static FeedOffer ReadSingle(string offerXml) =>
        YmlFeedReader.Read(new MemoryStream(Encoding.UTF8.GetBytes($"<yml_catalog><shop><offers>{offerXml}</offers></shop></yml_catalog>")))
            .OfType<FeedOffer>()
            .Single();
}
