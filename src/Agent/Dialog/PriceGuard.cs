using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Agent.Dialog;

/// <summary>
/// An amount of money named in the answer: its span in the text and the values (two for a range).
/// <see cref="Foreign"/>: in dollars / euro / у.е. — the catalog has rubles only, so such an amount is never backed.
/// </summary>
public sealed record PriceMention(int Index, int Length, string Text, IReadOnlyList<decimal> Values, bool Foreign = false);

/// <summary>
/// Hard rule «нет цен вне фида»: every amount of money in the answer must be one of the prices the tools returned
/// in this dialog. Pure: text + allowed prices -> mentions that are not backed by them.
/// An amount is a number next to a currency (₽, руб, $, €, у.е., before or after it), with a multiplier (15к, 40 тыс.)
/// or right after «цена / стоимость / сумма / стоит / итого».
/// </summary>
public static partial class PriceGuard
{
    public const string StripReplacement = "(цену уточнит менеджер)";

    // 12 990 / 12990 / 12 990,50 / 1 200.00 / 15.000 / 15,000; thousands separated by a space, NBSP, narrow NBSP, dot
    // or comma (followed by exactly three digits), decimals by a dot or comma (one or two digits).
    private const string Num = @"(?:\d{1,3}(?:[ \u00A0\u202F.,]\d{3})+(?:[.,]\d{1,2})?|\d+(?:[.,]\d{1,2})?)(?!\d)";
    private const string Mult = @"тыс(?:яч[аи]?)?\.?|млн\.?|миллион[а-яё]*|к(?![а-яёa-z])|k(?![а-яёa-z])";
    private const string Range = @"\s*(?:[-–—]|до)\s*";
    private const string Rub = @"₽|руб(?:л[а-яё]*|\.)?|р\.?(?![а-яёa-z0-9])|rub\b";
    private const string Foreign = @"\$|€|usd\b|eur\b|у\.\s?е\.|долл(?:ар[а-яё]*|\.)?|евро\b";

    // 12 990 ₽, 10–20 тыс. руб., 200 $.
    [GeneratedRegex(
        @"(?<a>" + Num + @")(?:\s*(?<ma>" + Mult + @"))?(?:" + Range + @"(?<b>" + Num + @")(?:\s*(?<mb>" + Mult + @"))?)?" +
        @"\s*(?:(?<rub>" + Rub + @")|(?<fx>" + Foreign + @"))",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AfterCurrencyRegex();

    // ₽ 15 000, $200, EUR 300.
    [GeneratedRegex(
        @"(?:(?<rub>₽|rub\b|руб\.?)|(?<fx>\$|€|usd\b|eur\b))\s*(?<a>" + Num + @")(?:\s*(?<ma>" + Mult + @"))?",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BeforeCurrencyRegex();

    // 15к, 15–20к, 40 тыс. — but not «40 тыс. пользователей».
    [GeneratedRegex(
        @"(?<a>" + Num + @")(?:" + Range + @"(?<b>" + Num + @"))?\s*(?>(?<mb>" + Mult + @"))(?![ \t]*[а-яёa-z])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MultiplierRegex();

    // «Цена 15 000», «стоимость — 45990», «итого 91 980.» — but not «стоимость 2 лицензий».
    [GeneratedRegex(
        @"(?:цен[аеуы]|стоимост[ьи]|сумм[аеуы]|стои[тл]|стоят|итого|обойд[её]тся)[ \t]*(?:[:—–-][ \t]*)?" +
        @"(?:(?:составит|составляет|будет|всего|около|примерно|от)[ \t]+)?" +
        @"(?<a>" + Num + @")(?:" + Range + @"(?<b>" + Num + @"))?(?![ \t]*[а-яёa-z%\d])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex KeywordRegex();

    [GeneratedRegex(Num)]
    private static partial Regex NumberRegex();

    [GeneratedRegex(@"[.,](\d{1,2})$")]
    private static partial Regex DecimalTailRegex();

    /// <summary>Keys of tool answers whose numbers are prices (Catalog: pick_offer, search, get_product, create_quote).</summary>
    public static readonly IReadOnlySet<string> PriceKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "price", "price_min", "price_max", "price_from", "price_to", "unit_price", "total", "sum", "subtotal", "vat", "amount", "cost",
    };

    /// <summary>All amounts of money in the text, left to right, without overlaps.</summary>
    public static IReadOnlyList<PriceMention> Find(string text)
    {
        var all = new List<PriceMention>();
        foreach (var regex in new[] { AfterCurrencyRegex(), BeforeCurrencyRegex(), MultiplierRegex(), KeywordRegex() })
        {
            foreach (Match m in regex.Matches(text))
            {
                if (ToMention(m) is { } mention)
                {
                    all.Add(mention);
                }
            }
        }

        var result = new List<PriceMention>();
        var end = 0;
        foreach (var m in all.OrderBy(m => m.Index).ThenByDescending(m => m.Length))
        {
            if (m.Index >= end)
            {
                result.Add(m);
                end = m.Index + m.Length;
            }
        }

        return result;
    }

    /// <summary>Mentions in a foreign currency or with at least one value missing from <paramref name="allowed"/>.</summary>
    public static IReadOnlyList<PriceMention> Unknown(string text, IReadOnlySet<decimal> allowed) =>
        Find(text).Where(m => m.Foreign || m.Values.Any(v => !allowed.Contains(v))).ToList();

    /// <summary>Replaces the given mentions with <see cref="StripReplacement"/>.</summary>
    public static string Strip(string text, IReadOnlyList<PriceMention> mentions)
    {
        var result = text;
        foreach (var m in mentions.OrderByDescending(m => m.Index))
        {
            result = result[..m.Index] + StripReplacement + result[(m.Index + m.Length)..];
        }

        return result;
    }

    /// <summary>Every number in a plain text ("12 990,50", "1 000", "50") and the amounts with multipliers ("300 тыс." = 300 000).</summary>
    public static IEnumerable<decimal> NumbersIn(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            yield break;
        }

        foreach (Match m in NumberRegex().Matches(text))
        {
            if (Parse(m.Value) is { } n)
            {
                yield return n;
            }
        }

        foreach (var value in Find(text).Where(m => !m.Foreign).SelectMany(m => m.Values))
        {
            yield return value;
        }
    }

    /// <summary>
    /// Prices of a tool answer: numbers under <see cref="PriceKeys"/> and ruble amounts inside strings
    /// («Доставка по Москве — 1 000 ₽»). Ids, quantities, steps and other numbers are not prices. A non-JSON answer as text.
    /// </summary>
    public static IReadOnlyList<decimal> PricesInToolOutput(string output)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(output);
        }
        catch (JsonException)
        {
            return MoneyIn(output).ToList();
        }

        var result = new List<decimal>();
        Walk(root, null, result);
        return result;
    }

    private static IEnumerable<decimal> MoneyIn(string text) =>
        Find(text).Where(m => !m.Foreign).SelectMany(m => m.Values);

    private static void Walk(JsonNode? node, string? key, List<decimal> result)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var (childKey, child) in obj)
                {
                    Walk(child, childKey, result);
                }

                break;
            case JsonArray arr:
                foreach (var child in arr)
                {
                    Walk(child, key, result);
                }

                break;
            case JsonValue value:
                if (value.GetValueKind() == JsonValueKind.Number && key is not null && PriceKeys.Contains(key)
                    && value.TryGetValue<decimal>(out var d))
                {
                    result.Add(d);
                }
                else if (value.GetValueKind() == JsonValueKind.String)
                {
                    var s = value.GetValue<string>();
                    result.AddRange(key is not null && PriceKeys.Contains(key) ? NumbersIn(s) : MoneyIn(s));
                }

                break;
        }
    }

    private static PriceMention? ToMention(Match m)
    {
        var a = m.Groups["a"];
        // «10–20 тыс.», «15к»: a trailing multiplier applies to the first number too, unless it has its own.
        var mb = m.Groups["mb"].Success ? Multiplier(m.Groups["mb"].Value) : 1m;
        var ma = m.Groups["ma"].Success ? Multiplier(m.Groups["ma"].Value) : mb;

        var values = new List<decimal>();
        if (Parse(a.Value) is { } va)
        {
            values.Add(va * ma);
        }

        if (m.Groups["b"].Success && Parse(m.Groups["b"].Value) is { } vb)
        {
            values.Add(vb * mb);
        }

        if (values.Count == 0)
        {
            return null;
        }

        // The keyword is context, not part of the amount: the span (for Strip) starts at the number.
        var start = Math.Min(a.Index, m.Groups["fx"].Success ? m.Groups["fx"].Index : int.MaxValue);
        start = Math.Min(start, m.Groups["rub"].Success ? m.Groups["rub"].Index : int.MaxValue);
        var end = m.Index + m.Length;
        return new PriceMention(start, end - start, m.Value[(start - m.Index)..], values, m.Groups["fx"].Success);
    }

    private static decimal Multiplier(string text) =>
        text.StartsWith("тыс", StringComparison.OrdinalIgnoreCase) || text.Equals("к", StringComparison.OrdinalIgnoreCase)
                                                                   || text.Equals("k", StringComparison.OrdinalIgnoreCase)
            ? 1_000m
            : text.StartsWith("млн", StringComparison.OrdinalIgnoreCase) || text.StartsWith("миллион", StringComparison.OrdinalIgnoreCase)
                ? 1_000_000m
                : 1m;

    private static decimal? Parse(string text)
    {
        var tail = DecimalTailRegex().Match(text);
        var whole = tail.Success ? text[..tail.Index] : text;
        var digits = new string(whole.Where(char.IsAsciiDigit).ToArray());
        if (digits.Length == 0 || digits.Length > 15)
        {
            return null;
        }

        var clean = tail.Success ? digits + "." + tail.Groups[1].Value : digits;
        return decimal.TryParse(clean, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var d) ? d : null;
    }
}
