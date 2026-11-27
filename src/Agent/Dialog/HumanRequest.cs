using System.Text.RegularExpressions;

namespace Agent.Dialog;

/// <summary>
/// A short client message that only asks for a human («нужен оператор», «позовите менеджера», «можно живого человека?»):
/// the turn hands the dialog off without the model (stand 27.11: the model took «нужен оператор» for a product).
/// Every word must be a request word or a «human» word, and there must be a «human» word — so product names
/// («ГИС Оператор», «Менеджер ресурсов», «Kaspersky для операторов связи», «оператор фискальных данных») and questions
/// about a manager («а менеджер может дать скидку?») go to the model as usual.
/// </summary>
public static partial class HumanRequest
{
    public const int MaxWords = 8;

    // Who the client asks for.
    [GeneratedRegex(
        @"^(?:оператор|менеджер|консультант|специалист|сотрудник)(?:а|у|ом|е|ы|ов|ам|ами|ах)?$" +
        @"|^(?:человек|человеч)(?:а|у|ом|е|ком|ка|ку)?$|^люд(?:и|ьми|ей)$" +
        @"|^(?:operators?|human|humans|person|agent|manager)$",
        RegexOptions.CultureInvariant)]
    private static partial Regex HumanWordRegex();

    // «живой / реальный / настоящий» in any form.
    [GeneratedRegex(@"^(?:жив|реальн|настоящ)[а-я]{0,4}$|^(?:live|real)$", RegexOptions.CultureInvariant)]
    private static partial Regex HumanAdjectiveRegex();

    [GeneratedRegex(@"[\p{L}]+")]
    private static partial Regex WordRegex();

    // Words of a request: verbs, pronouns, particles. Nothing about products, numbers or conditions.
    private static readonly HashSet<string> RequestWords = new(StringComparer.Ordinal)
    {
        "нужен", "нужна", "нужно", "нужны", "надо", "хочу", "хотим", "хотел", "хотела", "хотелось", "бы", "можно", "ли",
        "дайте", "дай", "позовите", "позови", "позвать", "пригласите", "пригласи", "вызовите", "вызови", "вызвать",
        "соедините", "соедини", "соединить", "свяжите", "свяжи", "связать", "связаться", "переключите", "переключи",
        "переключить", "переведите", "переведи", "перевести", "передайте", "передай", "подключите", "подключи",
        "поговорить", "пообщаться", "общаться", "говорить", "давайте", "давай", "пусть", "напишет", "ответит",
        "с", "со", "на", "мне", "меня", "нам", "нас", "я", "мы", "вас", "у", "есть", "а", "и", "ну", "же", "тогда", "лучше",
        "просто", "уже", "срочно", "пожалуйста", "плиз", "please", "pls", "все", "таки", "какой", "нибудь", "какого",
        "кого", "то", "один", "одного", "кто", "сейчас",
        "i", "we", "want", "need", "to", "talk", "speak", "with", "a", "an", "me", "connect", "call", "can", "get",
    };

    // A single word asks for a human only when it is unambiguous.
    private static readonly HashSet<string> SingleWords = new(StringComparer.Ordinal)
    {
        "оператор", "оператора", "менеджер", "менеджера", "operator", "human", "manager",
    };

    /// <summary>True when the whole message is a request for a human.</summary>
    public static bool IsMatch(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 120 || text.Any(char.IsDigit))
        {
            return false;
        }

        var words = WordRegex().Matches(text.ToLowerInvariant().Replace('ё', 'е')).Select(m => m.Value).ToList();
        if (words.Count == 0 || words.Count > MaxWords)
        {
            return false;
        }

        if (words.Count == 1)
        {
            return SingleWords.Contains(words[0]);
        }

        var human = false;
        foreach (var word in words)
        {
            if (HumanWordRegex().IsMatch(word))
            {
                human = true;
            }
            else if (!HumanAdjectiveRegex().IsMatch(word) && !RequestWords.Contains(word))
            {
                return false;
            }
        }

        return human;
    }
}
