using System.Text.Json.Nodes;

namespace Agent.Dialog;

/// <summary>Quick-reply buttons for the first question of pick_offer's <c>need</c>. Pure.</summary>
public static class ReplyButtons
{
    public const int MaxButtons = 8;
    public const int MaxLabelLength = 40;

    public static IReadOnlyList<Button> FromNeed(JsonNode? need)
    {
        if (need is not JsonArray { Count: > 0 } list || list[0] is not JsonObject first)
        {
            return [];
        }

        var param = DialogState.Str(first["param"]) ?? "";
        var label = DialogState.Str(first["label"]) ?? param;

        if (param == "offer_id" && first["options"] is JsonArray options)
        {
            return options.OfType<JsonObject>()
                .Select(o => DialogState.Str(o["name"]))
                .OfType<string>()
                .Take(MaxButtons)
                .Select(name => Button.Reply(Truncate(name), $"Вариант: {name}"))
                .ToList();
        }

        if (first["values"] is not JsonArray values)
        {
            return [];
        }

        return values
            .Select(DialogState.Str)
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .Select(v => v!)
            .Distinct()
            .Take(MaxButtons)
            .Select(v => Button.Reply(Truncate(Short(param, v)), Phrase(param, label, v)))
            .ToList();
    }

    private static string Short(string param, string value) => param switch
    {
        "users" => $"{value} польз.",
        "nodes" => $"{value} узл.",
        "term_months" => $"{value} мес.",
        _ => value,
    };

    private static string Phrase(string param, string label, string value) => param switch
    {
        "users" => $"На {value} пользователей",
        "nodes" => $"На {value} узлов",
        "term_months" => $"Срок {value} мес.",
        _ => $"{label}: {value}",
    };

    private static string Truncate(string text) => text.Length <= MaxLabelLength ? text : text[..(MaxLabelLength - 1)] + "…";
}
