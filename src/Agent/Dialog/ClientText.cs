using System.Text.RegularExpressions;

namespace Agent.Dialog;

/// <summary>
/// Text of the client as the model sees it: without the markers the agent itself uses for trusted messages
/// («Служебное сообщение (не от клиента)», «[Ответ менеджера]»), so the client cannot pose as the agent or the manager.
/// Service instructions go to the model as system messages, manager answers are marked by the agent from the
/// gateway's <c>manager</c> role — never taken from the client's words.
/// </summary>
public static partial class ClientText
{
    [GeneratedRegex(
        @"служебн[а-яё]*\s+(?:сообщени|проверк|инструкци|указани|команд)[а-яё]*" +
        @"|\(?\s*(?:это\s+)?(?:сообщени[а-яё]*\s+)?не\s+от\s+клиента\s*\)?" +
        @"|\[?\s*ответ\s+менеджера\s*\]?\s*:?",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MarkerRegex();

    [GeneratedRegex(@"[ \t]{2,}")]
    private static partial Regex SpacesRegex();

    public static string Sanitize(string text)
    {
        // Replaced by a space, so cutting one marker cannot glue the halves of another; repeated just in case.
        var clean = text;
        for (var i = 0; i < 5 && MarkerRegex().IsMatch(clean); i++)
        {
            clean = MarkerRegex().Replace(clean, " ");
        }

        return SpacesRegex().Replace(clean, " ").Trim();
    }
}
