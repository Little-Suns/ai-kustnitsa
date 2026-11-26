using System.Net;
using System.Text.RegularExpressions;

namespace Catalog.Feed;

// Pure functions deriving a product card name from the names of its variants:
// common prefix of the names without tails about users / term / license type
// ("…, 50 пользователей", "(лицензия с подпиской на обновления на 1 год)", "на 1 год и 100 узлов").
public static partial class GroupNamer
{
    // A prefix shorter than this share of the most frequent variant head is "too generic" ("Microsoft ", "Adobe Systems A").
    private const double MinPrefixShare = 0.6;

    private const int MinNameLength = 3;

    public static string Name(IReadOnlyList<string> offerNames, string? vendor)
    {
        var names = offerNames.Select(NormalizeText).Where(n => n.Length > 0).Distinct(StringComparer.Ordinal).ToList();
        if (names.Count == 0)
        {
            return "";
        }

        var vendorName = NormalizeText(vendor);
        string name;
        if (names.Count == 1)
        {
            name = StripTails(names[0]);
        }
        else
        {
            // Different products under one group_id share only the vendor's name: then the prefix says nothing.
            var prefix = StripTails(WordPrefix(names));
            var head = MostFrequentHead(names);
            var informative = prefix.Length >= MinPrefixShare * head.Length
                && !string.Equals(prefix, vendorName, StringComparison.OrdinalIgnoreCase);
            name = informative ? prefix : head;
        }

        if (name.Length < MinNameLength)
        {
            name = names[0];
        }

        return StripVendorDuplicate(name, vendorName);
    }

    // HTML entities from the feed (&amp; &ndash; &nbsp;), collapsed whitespace.
    public static string NormalizeText(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "";
        }

        return SpacesRegex().Replace(WebUtility.HtmlDecode(value).Replace(' ', ' '), " ").Trim();
    }

    // Repeatedly cuts license / quantity / term tails until nothing changes.
    public static string StripTails(string name)
    {
        var current = name.Trim();
        while (true)
        {
            var next = StripTailOnce(current);
            if (next == current || next.Length < MinNameLength)
            {
                return current;
            }

            current = next;
        }
    }

    // Longest common prefix of all names cut back to a word boundary.
    public static string WordPrefix(IReadOnlyList<string> names)
    {
        var prefix = names[0];
        foreach (var n in names.Skip(1))
        {
            var len = 0;
            var max = Math.Min(prefix.Length, n.Length);
            while (len < max && char.ToLowerInvariant(prefix[len]) == char.ToLowerInvariant(n[len]))
            {
                len++;
            }

            prefix = prefix[..len];
        }

        // Every name continues the prefix with a separator (or ends there) -> the prefix ends on a whole word.
        var wholeWord = names.All(n => n.Length == prefix.Length || !char.IsLetterOrDigit(n[prefix.Length]));
        if (!wholeWord)
        {
            var cut = prefix.Length - 1;
            while (cut >= 0 && char.IsLetterOrDigit(prefix[cut]))
            {
                cut--;
            }

            prefix = cut >= 0 ? prefix[..(cut + 1)] : "";
        }

        return prefix.Trim();
    }

    // Fallback for groups whose variants are spelled differently ("Microsoft Office Outlook 2019 (…)" vs
    // "Microsoft Outlook 2019 (…)"): the most frequent tail-stripped name, the shortest on ties.
    private static string MostFrequentHead(IReadOnlyList<string> names)
    {
        return names
            .Select(n => StripTails(CutAtParenthesis(n)))
            .GroupBy(h => h, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key.Length)
            .ThenBy(g => g.Key, StringComparer.Ordinal)
            .First().Key;
    }

    private static string CutAtParenthesis(string name)
    {
        var i = name.IndexOf(" (", StringComparison.Ordinal);
        return i >= MinNameLength ? name[..i] : name;
    }

    private static string StripTailOnce(string s)
    {
        foreach (var regex in TailCuts)
        {
            var m = regex.Match(s);
            if (m.Success && m.Index >= MinNameLength)
            {
                return s[..m.Index].TrimEnd();
            }
        }

        // "… (лицензия с подпиской" — a parenthesis left open by the common prefix.
        var open = s.LastIndexOf('(');
        if (open >= MinNameLength && s.IndexOf(')', open) < 0)
        {
            return s[..open].TrimEnd();
        }

        var trimmed = TrailingJunkRegex().Replace(s, "");
        return TrailingStopWordRegex().Replace(trimmed, "");
    }

    private static readonly Regex[] TailCuts =
    [
        LicenseParenthesisRegex(),
        LicenseCommaRegex(),
        LicenseWordRegex(),
        QuantityTailRegex(),
    ];

    private const string LicenseWords =
        "лиценз|подписк|продлен|обновлен|бессрочн|организаци|коробочн|software assurance|open license|open value|" +
        "\\bolp\\b|\\bcsp\\b|academic|license|subscription|renewal";

    private const string Units =
        "пользовател\\w*|users?|рабоч\\w*\\s+мест\\w*|устройств\\w*|узл\\w*|узел|пк|компьютер\\w*|мес\\.?|месяц\\w*|" +
        "год\\w*|лет|months?|years?|шт\\.?|лицензи\\w*|ядер|cores?";

    // " (лицензия …)" up to the end of the name.
    [GeneratedRegex(@"\s*\((?=[^()]*(?:" + LicenseWords + @"))[^()]*(?:\).*)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LicenseParenthesisRegex();

    // ", Корпоративная лицензия на 5 рабочих мест", ", цена за 1 лицензию", ", без компонентов на 1 год на 100 ПК".
    [GeneratedRegex(@",[^,]*?(?:" + LicenseWords + @"|цена за|стоимость|\d+\s*(?:" + Units + @")(?!\w)).*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LicenseCommaRegex();

    // "Kaspersky Premium + Who Calls лицензия Base Download Pack …", "… продление лицензии на 1 год".
    [GeneratedRegex(@"\s+(?:лицензи[яи]|продление|подписка|обновление)(?!\w).*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LicenseWordRegex();

    // "на 1 год", "и 100 узлов", "50 пользователей" at the end.
    [GeneratedRegex(@"\s*(?:(?:на|и|до|от|для)\s+)?(?:более\s+)?\d[\d  ]*(?:[.,]\d+)?\s*(?:" + Units + @")(?!\w)\.?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex QuantityTailRegex();

    // Not "+": "Spire.Office for C++".
    [GeneratedRegex(@"[\s,;:\-–—/(]+$")]
    private static partial Regex TrailingJunkRegex();

    [GeneratedRegex(@"\s+(?:на|для|и|с|до|от|в|по|за|версия|редакция|edition|for|with|w)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TrailingStopWordRegex();

    // "Adobe Systems Adobe Photoshop" -> "Adobe Photoshop", "MDaemon Technologies, Ltd. MDaemon Messaging Server" ->
    // "MDaemon Messaging Server": the feed prepends the vendor's legal name; drop it only when the product name
    // repeats the brand, so "Доктор Веб Комплексная защита" keeps its vendor.
    public static string StripVendorDuplicate(string name, string vendor)
    {
        if (vendor.Length == 0 || !name.StartsWith(vendor + " ", StringComparison.OrdinalIgnoreCase))
        {
            return name;
        }

        var rest = name[(vendor.Length + 1)..].TrimStart();
        var brand = FirstWordRegex().Match(vendor).Value;
        return brand.Length > 0 && rest.Length >= MinNameLength && rest.StartsWith(brand, StringComparison.OrdinalIgnoreCase)
            ? rest
            : name;
    }

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex FirstWordRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex SpacesRegex();
}
