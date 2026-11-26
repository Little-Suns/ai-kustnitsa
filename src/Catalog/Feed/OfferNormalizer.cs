using System.Globalization;
using System.Text.RegularExpressions;

namespace Catalog.Feed;

public sealed record NormalizedOffer(
    int? UsersMax,
    int? NodesMax,
    int? TermMonths,
    string[] LicenseType,
    string[] OrgType,
    bool InRuRegistry,
    string? Platform,
    string? ProductType);

// Pure functions turning raw feed params into filterable columns.
public static partial class OfferNormalizer
{
    public const string UsersParam = "К-во пользователей до";
    public const string NodesParam = "К-во узлов";
    public const string TermParam = "Срок действия";
    public const string LicenseTypeParam = "Тип лицензии";
    public const string OrgTypeParam = "Тип организации";
    public const string RegistryParam = "Номер записи в реестре отечественного ПО";
    public const string PlatformParam = "Совместимая архитектура/платформа";
    public const string ProductTypeParam = "Тип продукта";

    // Longest term we believe in (100 years); the feed has garbage like "4106.7762 мес.".
    private const int MaxTermMonths = 1200;

    private static readonly string[] NoValueMarkers = ["другое или отсутствует", "не определено", "n/a", "-"];

    public static NormalizedOffer Normalize(string name, IReadOnlyList<KeyValuePair<string, string>> parameters)
    {
        return new NormalizedOffer(
            UsersMax: ParseUsersMax(First(parameters, UsersParam), name),
            NodesMax: ParsePositiveInt(First(parameters, NodesParam)),
            TermMonths: ParseTermMonths(First(parameters, TermParam)),
            LicenseType: All(parameters, LicenseTypeParam),
            OrgType: All(parameters, OrgTypeParam),
            InRuRegistry: ParseInRuRegistry(First(parameters, RegistryParam)),
            Platform: Clean(First(parameters, PlatformParam)),
            ProductType: Clean(First(parameters, ProductTypeParam))?.ToLowerInvariant());
    }

    // Empty, "другое или отсутствует", "Не определено" -> null; otherwise trimmed value.
    public static string? Clean(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        return NoValueMarkers.Any(m => string.Equals(trimmed, m, StringComparison.OrdinalIgnoreCase)) ? null : trimmed;
    }

    // "К-во пользователей до" if it is a positive number, else the last "N пользователей / users / рабочих мест"
    // in the offer name ("MDaemon ..., 50 пользователей").
    public static int? ParseUsersMax(string? usersParam, string? offerName)
    {
        return ParsePositiveInt(usersParam) ?? ParseUsersFromName(offerName);
    }

    public static int? ParseUsersFromName(string? offerName)
    {
        if (string.IsNullOrEmpty(offerName))
        {
            return null;
        }

        var matches = UsersInNameRegex().Matches(offerName);
        for (var i = matches.Count - 1; i >= 0; i--)
        {
            var number = ParsePositiveInt(matches[i].Groups["n"].Value);
            if (number is not null)
            {
                return number;
            }
        }

        return null;
    }

    // "12 мес." -> 12, "1 год" -> 12, "3 года" -> 36, "бессрочная" / "Не определено" / garbage -> null.
    public static int? ParseTermMonths(string? value)
    {
        var clean = Clean(value);
        if (clean is null)
        {
            return null;
        }

        var match = TermRegex().Match(clean);
        if (!match.Success
            || !decimal.TryParse(match.Groups["n"].Value.Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out var amount))
        {
            return null;
        }

        var unit = match.Groups["u"].Value.ToLowerInvariant();
        var months = unit.StartsWith("мес", StringComparison.Ordinal) || unit.StartsWith("month", StringComparison.Ordinal)
            ? amount
            : amount * 12;
        var rounded = (int)Math.Round(months, MidpointRounding.AwayFromZero);
        return rounded is >= 1 and <= MaxTermMonths ? rounded : null;
    }

    // Any registry entry number -> true; "другое или отсутствует" / missing -> false.
    public static bool ParseInRuRegistry(string? value)
    {
        return Clean(value) is not null;
    }

    public static int? ParsePositiveInt(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var digits = value.Replace(" ", "").Replace(" ", "").Trim();
        return int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0 ? n : null;
    }

    private static string? First(IReadOnlyList<KeyValuePair<string, string>> parameters, string name)
    {
        foreach (var (key, value) in parameters)
        {
            if (key == name && Clean(value) is not null)
            {
                return value;
            }
        }

        return null;
    }

    private static string[] All(IReadOnlyList<KeyValuePair<string, string>> parameters, string name)
    {
        return parameters
            .Where(p => p.Key == name)
            .Select(p => Clean(p.Value))
            .OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    // Number (optionally grouped by spaces: "1 000") followed by a users/seats word.
    [GeneratedRegex(@"(?<!\d)(?<n>\d{1,3}(?:[  ]\d{3})+|\d+)\s*(?:пользовател|users?\b|рабоч\w*\s+мест)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UsersInNameRegex();

    [GeneratedRegex(@"^(?<n>\d+(?:[.,]\d+)?)\s*(?<u>мес|год|года|лет|month|year)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TermRegex();
}
