namespace Catalog.Tools;

// Pure: maps the customer's wording of a slot ("новая", "гос", "продление") onto one of the values
// that actually exist among the variants ("Полная версия", "Государственная", "Продление").
public static class SlotSynonyms
{
    // A concept: word stems that name it (a token of the slot text starts with one of them) and the feed values
    // that mean it, most typical first.
    private sealed record Concept(string[] Stems, string[] Values);

    private static readonly Dictionary<string, Concept[]> Concepts = new(StringComparer.Ordinal)
    {
        [OfferDims.LicenseType] =
        [
            new(["продл", "renew", "maint"],
                ["Продление", "Maintenance", "Maintenance;Support", "Продление технической поддержки для постоянных лиц"]),
            new(["обнов", "апгрейд", "upgr", "upg", "update"], ["Обновление", "Upg", "Перекрестное обновление"]),
            new(["мигр", "кросс", "cross", "переход", "перекрест"], ["Миграция", "Перекрестное обновление"]),
            new(["техподдерж", "поддерж", "support", "сопровожд"], ["Техподдержка", "Support", "Maintenance;Support"]),
            new(["подпис", "subscr", "аренд"], ["Подписка", "Подписка CSP", "Аренда"]),
            new(["расшир", "доп", "add"], ["Расширение лицензии", "Add-on", "Модуль"]),
            new(["нов", "перв", "покуп", "куп", "полн", "базов", "new", "full", "бессроч", "постоян"],
                ["Полная версия", "Full", "Базовая", "Лицензия. Постоянная", "ESD"]),
        ],
        [OfferDims.OrgType] =
        [
            new(["некоммерч", "нко", "благотвор", "nonprofit", "non-profit"], ["Некоммерческая"]),
            // No "частн": «частное лицо» is a home license, «частная компания» is commercial (by its other word).
            new(["коммерч", "бизнес", "компан", "ооо", "ао", "ип", "юр", "commerc", "корпор", "предприят", "business"],
                ["Коммерческая"]),
            new(["гос", "бюджет", "муницип", "government", "gov"], ["Государственная"]),
            new(["образ", "академ", "вуз", "школ", "универс", "учеб", "студ", "колледж", "education", "academ"],
                ["Академическая"]),
            new(["дом", "физ", "личн", "home", "лицо", "лица", "лицу"], ["Для дома"]),
        ],
        [OfferDims.Platform] =
        [
            new(["x86", "amd64", "x64", "intel"], ["x86-64"]),
            new(["эльбрус", "elbrus", "e2k", "vliw"], ["Эльбрус (VLIW)"]),
        ],
    };

    // "любой", "не важно" -> the customer does not care: the param is neither filtered nor asked about.
    private static readonly HashSet<string> AnyMarkers = new(StringComparer.Ordinal)
    {
        "любой", "любая", "любое", "любые", "не важно", "неважно", "все равно", "без разницы", "any", "*",
    };

    public static bool IsAny(string text) => AnyMarkers.Contains(Norm(text));

    // "частный", "частник": a private person or a private company — the org type must be asked, not guessed.
    public static bool MentionsPrivate(string text) =>
        Norm(text).Split([' ', ',', '-', '/', '(', ')', '.'], StringSplitOptions.RemoveEmptyEntries)
            .Any(t => t.StartsWith("частн", StringComparison.Ordinal));

    // The value among `values` the text means: exact (case/ё-insensitive) -> synonym concept -> unique substring.
    // null when nothing fits or the text is ambiguous.
    public static string? Resolve(string dimKey, string text, IReadOnlyCollection<string> values)
    {
        var n = Norm(text);
        if (n.Length == 0 || values.Count == 0)
        {
            return null;
        }

        var exact = values.FirstOrDefault(v => Norm(v) == n);
        if (exact is not null)
        {
            return exact;
        }

        if (Concepts.TryGetValue(dimKey, out var concepts))
        {
            foreach (var token in n.Split([' ', ',', '-', '/', '(', ')', '.'], StringSplitOptions.RemoveEmptyEntries))
            {
                var concept = concepts.FirstOrDefault(c => c.Stems.Any(s => token.StartsWith(s, StringComparison.Ordinal)));
                if (concept is null)
                {
                    continue;
                }

                foreach (var canonical in concept.Values)
                {
                    var hit = values.FirstOrDefault(v => Norm(v) == Norm(canonical));
                    if (hit is not null)
                    {
                        return hit;
                    }
                }

                break;
            }
        }

        var partial = values
            .Where(v => Norm(v).Contains(n, StringComparison.Ordinal) || n.Contains(Norm(v), StringComparison.Ordinal))
            .ToList();
        return partial.Count == 1 ? partial[0] : null;
    }

    public static string Norm(string? text) =>
        string.Join(' ', (text ?? "").ToLowerInvariant().Replace('ё', 'е')
            .Split([' ', '\t', '\n', '\r', ' '], StringSplitOptions.RemoveEmptyEntries));
}
