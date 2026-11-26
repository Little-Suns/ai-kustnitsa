using System.Text.Json.Nodes;
using Agent.Dialog;

namespace Eval;

/// <summary>
/// What the agent did in a turn, from the chat events and (when available) the journal. Pure functions.
/// action: handoff (handoff event) → offer (pick_offer returned match in this turn; without the journal — a price in
/// the answer) → clarify (the answer asks something) → answer.
/// scenario (journal only): handoff without catalog → not_for_agent; answer → question; product slot / get_product /
/// pick_offer → knows_product; task slot / search_products → needs_selection.
/// </summary>
public static class Classifier
{
    // handoff reasons (ToolCatalog) that mean «not a purchase the agent can lead»; no_price, not_found and special_terms
    // are a product the client named but the agent cannot sell itself.
    private static readonly HashSet<string> NotForAgentReasons = ["public_procurement", "complaint", "human_requested"];

    public static string Action(TurnTrace trace, JournalTurn? journal)
    {
        if (trace.Final is null || trace.Final.Type == "error")
        {
            return Actions.Error;
        }

        if (trace.HandedOff)
        {
            return Actions.Handoff;
        }

        var text = trace.AssistantText;
        var offered = journal is not null
            ? journal.ToolCalls.Any(IsMatch)
            : PriceGuard.Find(text).Count > 0;
        if (offered)
        {
            return Actions.Offer;
        }

        return text.Contains('?') ? Actions.Clarify : Actions.Answer;
    }

    public static string? Scenario(string action, JournalTurn? journal)
    {
        if (journal is null || action == Actions.Error)
        {
            return null;
        }

        var calls = journal.ToolCalls;
        var catalogUsed = calls.Any(c => c.Tool is "search_products" or "get_product" or "pick_offer");
        if (action == Actions.Handoff && (!catalogUsed || NotForAgentReasons.Contains(HandoffReason(calls) ?? "")))
        {
            return Scenarios.NotForAgent;
        }

        if (action == Actions.Answer)
        {
            return Scenarios.Question;
        }

        var slots = calls.Where(c => c.Tool == "update_slots").Select(c => Parse(c.Input)?["slots"]).ToList();
        if (slots.Any(s => !string.IsNullOrWhiteSpace(s?["product"]?.ToString())) ||
            calls.Any(c => c.Tool is "get_product" or "pick_offer"))
        {
            return Scenarios.KnowsProduct;
        }

        if (slots.Any(s => !string.IsNullOrWhiteSpace(s?["task"]?.ToString())) || calls.Any(c => c.Tool == "search_products"))
        {
            return Scenarios.NeedsSelection;
        }

        return Scenarios.Question;
    }

    /// <summary>Did any search_products answer of the turn contain a card matching the hint (live «группа в топ-5»).</summary>
    public static bool? GroupInTop5(string? hint, JournalTurn? journal)
    {
        if (hint is null || journal is null)
        {
            return null;
        }

        var searches = journal.ToolCalls.Where(c => c.Tool == "search_products" && c.Status == "ok").ToList();
        if (searches.Count == 0)
        {
            return false;
        }

        return searches.Any(s => Parse(s.Output)?["results"] is JsonArray results &&
                                 results.Take(5).Any(r => HintMatcher.Matches(hint,
                                     r?["name"]?.ToString(), r?["vendor"]?.ToString(), r?["url"]?.ToString())));
    }

    /// <summary>
    /// Amounts in the assistant's answers that are not prices of tool outputs nor the client's budget (slot budget
    /// of update_slots) — the same rule as the agent's guard (PriceGuard), but checked against the journal, not the
    /// agent's state.
    /// </summary>
    public static IReadOnlyList<string> PricesOutsideFeed(IReadOnlyList<TurnTrace> turns, IReadOnlyList<JournalTurn> journal)
    {
        var calls = journal.SelectMany(j => j.ToolCalls).ToList();
        var allowed = new HashSet<decimal>(calls.SelectMany(c => PriceGuard.PricesInToolOutput(c.Output)));
        allowed.UnionWith(calls.Where(c => c.Tool == "update_slots")
            .SelectMany(c => PriceGuard.NumbersIn(Parse(c.Input)?["slots"]?["budget"]?.ToString())));
        return turns.SelectMany(t => PriceGuard.Unknown(t.AssistantText, allowed)).Select(m => m.Text).ToList();
    }

    private static bool IsMatch(JournalToolCall call) =>
        call.Tool == "pick_offer" && call.Status == "ok" && Parse(call.Output)?["status"]?.ToString() == "match";

    private static string? HandoffReason(IEnumerable<JournalToolCall> calls) =>
        calls.Where(c => c.Tool == "handoff").Select(c => Parse(c.Input)?["reason"]?.ToString()).FirstOrDefault();

    private static JsonNode? Parse(string json)
    {
        try
        {
            return JsonNode.Parse(json);
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }
}
