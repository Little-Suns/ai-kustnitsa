using System.Text.RegularExpressions;

namespace Knowledge.Learning;

/// <summary>
/// Code check of a learned article after the model has generalised it: anything personal or "live" (prices, sums,
/// discounts, contacts, INN, ticket / quote / order numbers, calendar dates) left in the text means the article is not
/// written. The model is asked to remove these; the guard does not trust it.
/// </summary>
public static partial class PersonalDataGuard
{
    /// <summary>Names of the rules the text breaks; empty — the text is clean.</summary>
    public static IReadOnlyList<string> Check(string text)
    {
        var found = new List<string>();
        foreach (var (name, regex) in Rules)
        {
            if (regex.IsMatch(text))
            {
                found.Add(name);
            }
        }

        return found;
    }

    private static readonly (string Name, Regex Regex)[] Rules =
    [
        ("сумма", Money()),
        ("процент", Percent()),
        ("персональная скидка", PersonalDiscount()),
        ("телефон", Phone()),
        ("email", Email()),
        ("ИНН", Inn()),
        ("номер обращения", TicketNumber()),
        ("номер КП", QuoteNumber()),
        ("номер заказа", OrderNumber()),
        ("дата", Date()),
    ];

    // 12 990 ₽, 85 000 руб., 1500 р., $300, 300 USD, 20 тыс. рублей, 1,5 млн
    [GeneratedRegex(
        @"\d[\d\s  ]*(?:[.,]\d+)?\s*(?:₽|руб|р\.|\$|€|usd\b|eur\b|rub\b|долл|евро|тыс|млн)|[$€]\s*\d",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Money();

    // 15 %, 10%, 5 процентов
    [GeneratedRegex(@"\d+(?:[.,]\d+)?\s*(?:%|процент)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Percent();

    // «ваша скидка», «для вас скидка», «персональная скидка», «скидку вам»
    [GeneratedRegex(
        @"(?:ваш\w*|вам|для\s+вас|персональн\w*|индивидуальн\w*)\s+(?:\w+\s+){0,2}скидк|скидк\w*\s+(?:\w+\s+){0,2}(?:вам|для\s+вас|вашей)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PersonalDiscount();

    // +7 (495) 123-45-67, 8 800 100 00 00
    [GeneratedRegex(@"(?:\+7|\b8)[\s\-(]*\d{3}[\s\-)]*\d{3}[\s\-]*\d{2}[\s\-]*\d{2}\b", RegexOptions.CultureInvariant)]
    private static partial Regex Phone();

    [GeneratedRegex(@"[\w.+\-]+@[\w\-]+\.[\w.\-]+", RegexOptions.CultureInvariant)]
    private static partial Regex Email();

    // «ИНН 7701234567» or a bare 10/12-digit number
    [GeneratedRegex(@"ИНН\s*:?\s*\d|(?<!\d)(?:\d{10}|\d{12})(?!\d)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Inn();

    // H-0001 (latin or cyrillic Н)
    [GeneratedRegex(@"(?<![\p{L}\d])[HН]-?\d{2,}", RegexOptions.CultureInvariant)]
    private static partial Regex TicketNumber();

    // КП-20261126-0001, КП № 15, KP-12
    [GeneratedRegex(@"(?:КП|KP)\s*(?:№|N|#|-)?\s*\d", RegexOptions.CultureInvariant)]
    private static partial Regex QuoteNumber();

    // заказ № 12345, заказа 123456, № 4567
    [GeneratedRegex(@"заказ\w*\s*(?:№|N|#)?\s*\d{3,}|№\s*\d{3,}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OrderNumber();

    // 15.12.2026, 15 декабря
    [GeneratedRegex(
        @"\b\d{1,2}\.\d{1,2}\.\d{2,4}\b|\b\d{1,2}\s+(?:январ|феврал|март|апрел|ма[яй]|июн|июл|август|сентябр|октябр|ноябр|декабр)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Date();
}
