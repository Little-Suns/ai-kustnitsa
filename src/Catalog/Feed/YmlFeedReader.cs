using System.Globalization;
using System.IO.Compression;
using System.Xml;

namespace Catalog.Feed;

public abstract record FeedEntry;

public sealed record FeedCategory(long Id, long? ParentId, string Name) : FeedEntry;

public sealed record FeedOffer(
    long Id,
    long? GroupId,
    bool Available,
    string Name,
    string? Vendor,
    string? Url,
    string? Picture,
    decimal Price,
    decimal? OldPrice,
    long? CategoryId,
    string? Description,
    string? SalesNotes,
    IReadOnlyList<KeyValuePair<string, string>> Params) : FeedEntry;

// Streaming reader of a Yandex Market Language feed (yml_catalog/shop/categories + offers).
// Never loads the document into memory: categories and offers are yielded one by one, in document order.
public static class YmlFeedReader
{
    private static readonly XmlReaderSettings Settings = new()
    {
        DtdProcessing = DtdProcessing.Ignore, // the feed declares <!DOCTYPE yml_catalog SYSTEM "shops.dtd">
        XmlResolver = null,
        IgnoreComments = true,
        IgnoreWhitespace = true,
        IgnoreProcessingInstructions = true,
    };

    // Opens a .xml or .xml.gz file; gzip is decompressed on the fly.
    public static Stream OpenFile(string path)
    {
        Stream file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        return path.EndsWith(".gz", StringComparison.OrdinalIgnoreCase)
            ? new GZipStream(file, CompressionMode.Decompress, leaveOpen: false)
            : file;
    }

    public static IEnumerable<FeedEntry> Read(Stream stream)
    {
        using var reader = XmlReader.Create(stream, Settings);
        while (!reader.EOF)
        {
            if (reader.NodeType != XmlNodeType.Element)
            {
                reader.Read();
                continue;
            }

            switch (reader.LocalName)
            {
                case "category":
                    yield return ReadCategory(reader);
                    break;
                case "offer":
                    yield return ReadOffer(reader);
                    break;
                default:
                    reader.Read();
                    break;
            }
        }
    }

    private static FeedCategory ReadCategory(XmlReader reader)
    {
        var id = ParseLong(reader.GetAttribute("id")) ?? throw Error(reader, "category without id");
        var parentId = ParseLong(reader.GetAttribute("parentId"));
        var name = reader.ReadElementContentAsString().Trim();
        return new FeedCategory(id, parentId, name);
    }

    private static FeedOffer ReadOffer(XmlReader reader)
    {
        var id = ParseLong(reader.GetAttribute("id")) ?? throw Error(reader, "offer without id");
        var groupId = ParseLong(reader.GetAttribute("group_id"));
        // YML: an offer without the attribute is available; only an explicit "false" takes it off sale.
        var available = !string.Equals(reader.GetAttribute("available")?.Trim(), "false", StringComparison.OrdinalIgnoreCase);

        string? name = null, vendor = null, url = null, picture = null, description = null, salesNotes = null;
        string? price = null, oldPrice = null, categoryId = null, groupIdElement = null;
        var parameters = new List<KeyValuePair<string, string>>();

        if (reader.IsEmptyElement)
        {
            reader.Read();
        }
        else
        {
            var depth = reader.Depth;
            reader.Read();
            while (!(reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth) && !reader.EOF)
            {
                if (reader.NodeType != XmlNodeType.Element)
                {
                    reader.Read();
                    continue;
                }

                switch (reader.LocalName)
                {
                    case "name": name = ReadText(reader); break;
                    case "vendor": vendor = ReadText(reader); break;
                    case "url": url = ReadText(reader); break;
                    case "picture": picture ??= ReadText(reader); break;
                    case "price": price = ReadText(reader); break;
                    case "oldprice": oldPrice = ReadText(reader); break;
                    case "categoryId": categoryId = ReadText(reader); break;
                    case "description": description = ReadText(reader); break;
                    case "sales_notes": salesNotes = ReadText(reader); break;
                    case "group_id": groupIdElement = ReadText(reader); break;
                    case "param":
                        var paramName = reader.GetAttribute("name")?.Trim();
                        var value = reader.ReadElementContentAsString().Trim();
                        if (!string.IsNullOrEmpty(paramName))
                        {
                            parameters.Add(new(paramName, value));
                        }

                        break;
                    default:
                        reader.Skip();
                        break;
                }
            }

            reader.Read(); // past </offer>
        }

        return new FeedOffer(
            Id: id,
            GroupId: groupId ?? ParseLong(groupIdElement),
            Available: available,
            Name: name ?? "",
            Vendor: vendor,
            Url: url,
            Picture: picture,
            Price: ParseDecimal(price) ?? 0m,
            OldPrice: ParseDecimal(oldPrice) is { } old and > 0 ? old : null,
            CategoryId: ParseLong(categoryId),
            Description: description,
            SalesNotes: salesNotes,
            Params: parameters);
    }

    // Element text, null when empty.
    private static string? ReadText(XmlReader reader)
    {
        var text = reader.ReadElementContentAsString().Trim();
        return text.Length == 0 ? null : text;
    }

    private static long? ParseLong(string? value) =>
        long.TryParse(value?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : null;

    // "690.30", "690,30" (decimal comma), "12 345,67", "1,234.50". A comma is a thousands separator only next to a dot:
    // parsed as invariant, "690,30" would become 69030.
    internal static decimal? ParseDecimal(string? value)
    {
        var text = value?.Trim().Replace(" ", "").Replace("\u00A0", "").Replace("\u202F", "");
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        text = text.Contains('.') ? text.Replace(",", "") : text.Replace(',', '.');
        return decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n)
            ? n
            : null;
    }

    private static XmlException Error(XmlReader reader, string message) =>
        reader is IXmlLineInfo info ? new XmlException(message, null, info.LineNumber, info.LinePosition) : new XmlException(message);
}
