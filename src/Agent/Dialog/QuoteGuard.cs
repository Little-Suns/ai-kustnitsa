using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Agent.Dialog;

/// <summary>
/// A create_quote request after the hard-rule check: items to send, or why it is rejected.
/// <see cref="Signature"/>: hash of the items (any order), customer and payment — the same signature is the same quote.
/// </summary>
/// <see cref="NeedsRequisites"/>: rejected only for lack of the customer — the client gets the requisites form.
public sealed record QuoteCheck(JsonObject? Request, string? Error, string? Signature = null, bool NeedsRequisites = false);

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

            // The range is checked on the long: (int)4294967297 is 1. A number that does not fit a long is out of range too.
            var rawQty = obj["qty"] is null ? matched.Qty : DialogState.Long(obj["qty"]);
            if (rawQty is not { } qty || qty is < 1 or > MaxQty)
            {
                return Reject($"qty для offer_id {offerId} должно быть от 1 до {MaxQty}.");
            }

            normalized.Add(new JsonObject { ["offer_id"] = offerId, ["qty"] = (int)qty });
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
            return new QuoteCheck(null,
                "customer_name пуст: клиенту показана форма реквизитов. Попросите одной короткой фразой заполнить её " +
                "(или написать название организации, ИНН и КПП текстом), поля не перечисляйте; после ответа запишите " +
                "реквизиты в update_slots и повторите create_quote.", NeedsRequisites: true);
        }

        var request = new JsonObject
        {
            ["items"] = normalized,
            ["customer_name"] = customer,
            ["payment"] = payment,
        };

        // ИНН/КПП for «Заказчик» (T-534): Catalog validates them; empty ones are left out.
        foreach (var key in (string[])["inn", "kpp"])
        {
            var value = DialogState.Str(args[key])?.Trim();
            if (string.IsNullOrEmpty(value))
            {
                value = state.Slots.GetValueOrDefault(key)?.Trim();
            }

            if (!string.IsNullOrEmpty(value))
            {
                request[key] = value;
            }
        }
        return new QuoteCheck(request, null, Sign(normalized, customer, payment));
    }

    private static string Sign(JsonArray items, string customer, string payment)
    {
        var lines = items.OfType<JsonObject>()
            .Select(i => $"{(long)i["offer_id"]!}x{(int)i["qty"]!}")
            .Order(StringComparer.Ordinal);
        var text = string.Join(";", lines) + "|" + customer.ToLowerInvariant() + "|" + payment;
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];
    }

    private static QuoteCheck Reject(string error) => new(null, error);
}
