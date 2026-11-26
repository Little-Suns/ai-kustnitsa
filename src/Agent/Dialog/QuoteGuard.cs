using System.Text.Json.Nodes;

namespace Agent.Dialog;

/// <summary>A create_quote request after the hard-rule check: items to send, or why it is rejected.</summary>
public sealed record QuoteCheck(JsonObject? Request, string? Error);

/// <summary>
/// Hard rule «КП только из позиций pick_offer»: every offer_id of create_quote must come from a pick_offer match of
/// this dialog. Pure: the model's arguments + dialog state -> the request for Catalog or a rejection for the model.
/// </summary>
public static class QuoteGuard
{
    public const int MaxQty = 100_000;

    public static QuoteCheck Check(JsonObject? args, DialogState state)
    {
        if (args?["items"] is not JsonArray items || items.Count == 0)
        {
            return Reject("items пуст: укажите позиции [{offer_id, qty}] из подобранных pick_offer (status=match).");
        }

        var normalized = new JsonArray();
        foreach (var item in items)
        {
            if (item is not JsonObject obj || DialogState.Long(obj["offer_id"]) is not { } offerId)
            {
                return Reject("Каждая позиция должна содержать offer_id из ответа pick_offer со status=match.");
            }

            var matched = state.Offers.FirstOrDefault(o => o.OfferId == offerId);
            if (matched is null)
            {
                var known = state.Offers.Count == 0
                    ? "в этом диалоге pick_offer ещё не вернул ни одной позиции (match)"
                    : "подобранные позиции: " + string.Join(", ", state.Offers.Select(o => o.OfferId));
                return Reject($"offer_id {offerId} не получен из pick_offer (status=match) — КП из него сделать нельзя; {known}. " +
                              "Сначала подберите позицию через pick_offer.");
            }

            var qty = (int)(DialogState.Long(obj["qty"]) ?? matched.Qty);
            if (qty is < 1 or > MaxQty)
            {
                return Reject($"qty для offer_id {offerId} должно быть от 1 до {MaxQty}.");
            }

            normalized.Add(new JsonObject { ["offer_id"] = offerId, ["qty"] = qty });
        }

        var payment = (DialogState.Str(args["payment"]) ?? "prepay").Trim().ToLowerInvariant();
        if (payment is not ("prepay" or "postpay"))
        {
            payment = payment.StartsWith("пост", StringComparison.Ordinal) ? "postpay" : "prepay";
        }

        var customer = DialogState.Str(args["customer_name"])?.Trim();
        if (string.IsNullOrEmpty(customer))
        {
            customer = state.Slots.GetValueOrDefault("customer_name")?.Trim();
        }

        if (string.IsNullOrEmpty(customer))
        {
            return Reject("customer_name пуст: спросите у клиента название организации (или ФИО) для поля «Куда» в КП, " +
                          "запишите его в update_slots и повторите create_quote.");
        }

        var request = new JsonObject
        {
            ["items"] = normalized,
            ["customer_name"] = customer,
            ["payment"] = payment,
        };
        return new QuoteCheck(request, null);
    }

    private static QuoteCheck Reject(string error) => new(null, error);
}
