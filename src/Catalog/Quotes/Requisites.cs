using System.Text.RegularExpressions;

namespace Catalog.Quotes;

// ИНН and КПП of the quote's customer («Заказчик», as in an order). ИНН: 10 digits for an organization, 12 for an
// individual entrepreneur or a person, check digits per the FNS algorithm. КПП: 9 chars, only organizations have one.
public static partial class Requisites
{
    private static readonly int[] Inn10 = [2, 4, 10, 3, 5, 9, 4, 6, 8];
    private static readonly int[] Inn11 = [7, 2, 4, 10, 3, 5, 9, 4, 6, 8];
    private static readonly int[] Inn12 = [3, 7, 2, 4, 10, 3, 5, 9, 4, 6, 8];

    public static bool IsValidInn(string inn) => inn.All(char.IsAsciiDigit) && inn.Length switch
    {
        10 => Check(inn, Inn10) == inn[9] - '0',
        12 => Check(inn, Inn11) == inn[10] - '0' && Check(inn, Inn12) == inn[11] - '0',
        _ => false,
    };

    public static bool IsValidKpp(string kpp) => KppRegex().IsMatch(kpp);

    // "ИНН 7707083893, КПП 773601001" for the PDF; null without ИНН.
    public static string? Line(string? inn, string? kpp) =>
        inn is null ? null : kpp is null ? $"ИНН {inn}" : $"ИНН {inn}, КПП {kpp}";

    private static int Check(string digits, int[] weights) =>
        weights.Select((w, i) => w * (digits[i] - '0')).Sum() % 11 % 10;

    [GeneratedRegex("^[0-9]{4}[0-9A-Z]{2}[0-9]{3}$")]
    private static partial Regex KppRegex();
}
