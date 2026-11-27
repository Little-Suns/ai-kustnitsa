using System.Text.Json.Nodes;

namespace Agent.Dialog;

/// <summary>
/// Forms under the assistant message (T-544). Pure: fields and option values come only from code — pick_offer's
/// <c>need</c> (params with their allowed values) or the fixed requisites whitelist with values prefilled from slots.
/// The widget sends the filled form as an ordinary client message «Поле: значение; …», so a text answer works the same.
/// </summary>
public static class ReplyForms
{
    public const string ParamsFormId = "offer_params";
    public const string RequisitesFormId = "quote_requisites";
    public const int MaxOptions = 30;
    public const int MaxOptionLabelLength = 120;

    public const string CustomerName = "customer_name";
    public const string Inn = "inn";
    public const string Kpp = "kpp";
    public const string Payment = "payment";

    /// <summary>The only fields request_details may ask for, in the order they are shown.</summary>
    public static readonly IReadOnlyList<string> RequisiteFields = [CustomerName, Inn, Kpp, Payment];

    public const string InnPattern = "^(\\d{10}|\\d{12})$";

    // Catalog's Requisites.IsValidKpp: 4 digits, 2 digits or capital Latin letters, 3 digits.
    public const string KppPattern = "^[0-9]{4}[0-9A-Z]{2}[0-9]{3}$";

    /// <summary>One select per param of <c>need</c>; null when there is nothing to choose from.</summary>
    public static Form? FromNeed(JsonNode? need)
    {
        if (need is not JsonArray list)
        {
            return null;
        }

        var fields = new List<FormField>();
        foreach (var item in list.OfType<JsonObject>())
        {
            var param = DialogState.Str(item["param"]);
            if (string.IsNullOrWhiteSpace(param) || fields.Any(f => f.Id == param))
            {
                continue;
            }

            var options = param == "offer_id" ? OfferOptions(item["options"]) : ValueOptions(param, item["values"]);
            if (options.Count == 0)
            {
                continue;
            }

            fields.Add(new FormField(param, FieldLabel(param, DialogState.Str(item["label"])), FormField.Select, Required: true, options));
        }

        return fields.Count == 0 ? null : new Form(ParamsFormId, "Параметры", fields, "Подобрать");
    }

    /// <summary>
    /// Requisites for a quote: the requested whitelist fields (unknown ids are dropped; none valid — all of them),
    /// prefilled from the slots the dialog already has.
    /// </summary>
    public static Form Requisites(IEnumerable<string>? requested, IReadOnlyDictionary<string, string> slots)
    {
        var wanted = (requested ?? []).Select(f => f.Trim().ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);
        var ids = RequisiteFields.Where(wanted.Contains).ToList();
        if (ids.Count == 0)
        {
            ids = [.. RequisiteFields];
        }

        var fields = ids.Select(id => RequisiteField(id, slots.GetValueOrDefault(id)?.Trim())).ToList();
        return new Form(RequisitesFormId, "Реквизиты для КП", fields, "Отправить");
    }

    private static FormField RequisiteField(string id, string? known) => id switch
    {
        CustomerName => new FormField(id, "Организация", FormField.Text, Required: true,
            Placeholder: "ООО «Ромашка» или ФИО", Value: Empty(known)),
        Inn => new FormField(id, "ИНН", FormField.Text, Required: true, Pattern: InnPattern,
            Error: "ИНН — 10 цифр у организации или 12 у ИП и физлица", Placeholder: "10 или 12 цифр", Value: Empty(known)),
        Kpp => new FormField(id, "КПП", FormField.Text, Required: false, Pattern: KppPattern,
            Error: "КПП — 9 символов, например 773601001", Placeholder: "9 цифр, у ИП не нужен", Value: Empty(known)),
        _ => new FormField(Payment, "Оплата", FormField.Select, Required: true,
            [new FormOption("prepay", "Предоплата"), new FormOption("postpay", "Постоплата")], Value: PaymentValue(known)),
    };

    // Payment defaults to prepay (as create_quote does); «постоплата» / postpay in the slot keeps postpay.
    private static string PaymentValue(string? known) =>
        known is { Length: > 0 } p && (p.StartsWith("пост", StringComparison.OrdinalIgnoreCase) || p.Equals("postpay", StringComparison.OrdinalIgnoreCase))
            ? "postpay"
            : "prepay";

    private static string? Empty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private static List<FormOption> OfferOptions(JsonNode? options) =>
        options is not JsonArray list
            ? []
            : list.OfType<JsonObject>()
                .Select(o => (Id: DialogState.Str(o["offer_id"]), Name: DialogState.Str(o["name"])))
                .Where(o => !string.IsNullOrWhiteSpace(o.Id) && !string.IsNullOrWhiteSpace(o.Name))
                .DistinctBy(o => o.Id)
                .Take(MaxOptions)
                .Select(o => new FormOption(o.Id!, Truncate(o.Name!)))
                .ToList();

    private static List<FormOption> ValueOptions(string param, JsonNode? values) =>
        values is not JsonArray list
            ? []
            : list.Select(DialogState.Str)
                .Where(v => !string.IsNullOrWhiteSpace(v))
                .Select(v => v!)
                .Distinct()
                .Take(MaxOptions)
                .Select(v => new FormOption(v, Truncate(OptionLabel(param, v))))
                .ToList();

    // The label goes into the submitted text «Срок: 24 мес.», so it reads as an answer.
    private static string FieldLabel(string param, string? label) => param switch
    {
        "users" => "Пользователей",
        "nodes" => "Узлов",
        "term_months" => "Срок",
        "offer_id" => "Вариант",
        _ => string.IsNullOrWhiteSpace(label) ? param : label,
    };

    private static string OptionLabel(string param, string value) => param switch
    {
        "term_months" => $"{value} мес.",
        _ => value,
    };

    private static string Truncate(string text) =>
        text.Length <= MaxOptionLabelLength ? text : text[..(MaxOptionLabelLength - 1)] + "…";
}
