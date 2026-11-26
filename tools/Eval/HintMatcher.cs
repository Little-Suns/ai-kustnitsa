using System.Text;
using System.Text.RegularExpressions;

namespace Eval;

/// <summary>
/// «Нужная группа»: a search hit matches the expected hint when every word of one of its alternatives ("a|b")
/// starts a word of the hit's normalized name + vendor + url (words up to 3 characters — "bi", "365", "pro" —
/// must be whole words). Same rule the dataset builder used to count hint_cards / hint_priced against the feed,
/// so a hint with hint_cards &gt; 0 is reachable by search.
/// </summary>
public static partial class HintMatcher
{
    public const int ShortWord = 3;

    public static bool Matches(string hint, string? name, string? vendor, string? url)
    {
        var hay = Normalize($"{name} {vendor} {url}");
        foreach (var alternative in hint.Split('|'))
        {
            var words = Normalize(alternative).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length > 0 && words.All(w => hay.Contains(w.Length <= ShortWord ? $" {w} " : $" {w}", StringComparison.Ordinal)))
            {
                return true;
            }
        }

        return false;
    }

    // Lower case, ё -> е, everything but Latin/Cyrillic letters and digits -> single spaces, padded with spaces.
    public static string Normalize(string text)
    {
        var lower = text.ToLowerInvariant().Replace('ё', 'е');
        var spaced = NonWord().Replace(lower, " ");
        var sb = new StringBuilder(" ");
        sb.AppendJoin(' ', spaced.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return sb.Append(' ').ToString();
    }

    [GeneratedRegex("[^0-9a-zа-я]+")]
    private static partial Regex NonWord();
}
