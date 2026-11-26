using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Agent.Dialog;

/// <summary>An amount of money named in the answer: its span in the text and the values (two for a range).</summary>
public sealed record PriceMention(int Index, int Length, string Text, IReadOnlyList<decimal> Values);

/// <summary>
/// Hard rule «нет цен вне фида»: every amount next to ₽/руб in the answer must be one of the numbers the tools
/// (or the client) said in this dialog. Pure: text + allowed numbers -> mentions that are not backed by them.
/// </summary>
public static partial class PriceGuard
{
    public const string StripReplacement = "(цену уточнит менеджер)";

    // 12 990 / 12990 / 12 990,50 / 1 200.00; thousands separated by a space, NBSP or narrow NBSP.
    private const string Num = @"\d{1,3}(?:[   ]\d{3})+(?:[.,]\d{1,2})?|\d+(?:[.,]\d{1,2})?";
    private const string Mult = @"тыс\.?|млн\.?";

    [GeneratedRegex(
        @"(?<a>" + Num + @")(?:\s*(?<ma>" + Mult + @"))?" +
        @"(?:\s*(?:[-–—]|до)\s*(?<b>" + Num + @")(?:\s*(?<mb>" + Mult + @"))?)?" +
        @"\s*(?:₽|руб(?:л[а-яё]*|\.)?|р\.?(?![а-яёa-z0-9])|rub\b|RUB\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PriceRegex();

    [GeneratedRegex(Num)]
    private static partial Regex NumberRegex();

    /// <summary>All amounts of money in the text.</summary>
    public static IReadOnlyList<PriceMention> Find(string text)
    {
        var result = new List<PriceMention>();
        foreach (Match m in PriceRegex().Matches(text))
        {
            var mb = Multiplier(m.Groups["mb"].Value);
            var ma = m.Groups["ma"].Success ? Multiplier(m.Groups["ma"].Value) : m.Groups["b"].Success ? mb : 1;
            var values = new List<decimal>();
            if (Parse(m.Groups["a"].Value) is { } a)
            {
                values.Add(a * ma);
            }

            if (m.Groups["b"].Success && Parse(m.Groups["b"].Value) is { } b)
            {
                values.Add(b * mb);
            }

            if (values.Count > 0)
            {
                result.Add(new PriceMention(m.Index, m.Length, m.Value, values));
            }
        }

        return result;
    }

    /// <summary>Mentions with at least one value missing from <paramref name="allowed"/>.</summary>
    public static IReadOnlyList<PriceMention> Unknown(string text, IReadOnlySet<decimal> allowed) =>
        Find(text).Where(m => m.Values.Any(v => !allowed.Contains(v))).ToList();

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

    /// <summary>Every number in a plain text ("12 990,50", "1 000", "50").</summary>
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

        // "до 300 тыс. руб." is 300 000 when the answer repeats it.
        foreach (var value in Find(text).SelectMany(m => m.Values))
        {
            yield return value;
        }
    }

    /// <summary>Every number of a tool answer: JSON numbers and numbers inside strings; a non-JSON answer as text.</summary>
    public static IEnumerable<decimal> NumbersInToolOutput(string output)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(output);
        }
        catch (JsonException)
        {
            return NumbersIn(output).ToList();
        }

        var result = new List<decimal>();
        Walk(root, result);
        return result;
    }

    private static void Walk(JsonNode? node, List<decimal> result)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var (_, child) in obj)
                {
                    Walk(child, result);
                }

                break;
            case JsonArray arr:
                foreach (var child in arr)
                {
                    Walk(child, result);
                }

                break;
            case JsonValue value:
                if (value.GetValueKind() == JsonValueKind.Number && value.TryGetValue<decimal>(out var d))
                {
                    result.Add(d);
                }
                else if (value.GetValueKind() == JsonValueKind.String)
                {
                    result.AddRange(NumbersIn(value.GetValue<string>()));
                }

                break;
        }
    }

    private static decimal Multiplier(string text) =>
        text.StartsWith("тыс", StringComparison.OrdinalIgnoreCase) ? 1_000m
        : text.StartsWith("млн", StringComparison.OrdinalIgnoreCase) ? 1_000_000m
        : 1m;

    private static decimal? Parse(string text)
    {
        var clean = text.Replace(" ", "").Replace(" ", "").Replace(" ", "").Replace(',', '.');
        return decimal.TryParse(clean, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var d) ? d : null;
    }
}
