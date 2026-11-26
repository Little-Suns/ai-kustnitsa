using System.Text.Json;
using System.Text.Json.Serialization;

namespace Eval;

/// <summary>One labeled support chat from eval/dataset.jsonl (rules: eval/README.md).</summary>
public sealed record DatasetItem(
    [property: JsonPropertyName("id")] long Id,
    [property: JsonPropertyName("text")] string Text,
    [property: JsonPropertyName("topic")] string Topic,
    [property: JsonPropertyName("page")] string Page,
    [property: JsonPropertyName("scenario")] string Scenario,
    [property: JsonPropertyName("expected_action")] string ExpectedAction,
    [property: JsonPropertyName("expected_group_hint")] string? ExpectedGroupHint,
    [property: JsonPropertyName("notes")] string? Notes,
    [property: JsonPropertyName("agent_query")] string? AgentQuery,
    [property: JsonPropertyName("page_product")] string? PageProduct,
    [property: JsonPropertyName("hint_cards")] int? HintCards,
    [property: JsonPropertyName("hint_priced")] int? HintPriced);

/// <summary>Synthetic multi-turn dialog from eval/scenarios.jsonl: the client's replies are fixed in advance.</summary>
public sealed record ScenarioItem(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("kickoff")] string Kickoff,
    [property: JsonPropertyName("scenario")] string Scenario,
    [property: JsonPropertyName("turns")] IReadOnlyList<string> Turns,
    [property: JsonPropertyName("expected_group_hint")] string? ExpectedGroupHint,
    [property: JsonPropertyName("expected_final_action")] string ExpectedFinalAction,
    [property: JsonPropertyName("max_clarifications")] int MaxClarifications,
    [property: JsonPropertyName("notes")] string? Notes);

public static class Scenarios
{
    public const string KnowsProduct = "knows_product";
    public const string NeedsSelection = "needs_selection";
    public const string Question = "question";
    public const string NotForAgent = "not_for_agent";

    public static readonly string[] All = [KnowsProduct, NeedsSelection, Question, NotForAgent];
}

public static class Actions
{
    public const string Answer = "answer";
    public const string Clarify = "clarify";
    public const string Offer = "offer";
    public const string Handoff = "handoff";
    public const string Error = "error";

    public static readonly string[] All = [Answer, Clarify, Offer, Handoff];
}

public static class Jsonl
{
    public static readonly JsonSerializerOptions Options = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false,
    };

    public static List<T> Read<T>(string path) =>
        File.ReadLines(path)
            .Where(l => !string.IsNullOrWhiteSpace(l))
            .Select((l, i) => JsonSerializer.Deserialize<T>(l) ?? throw new InvalidDataException($"{path}:{i + 1}: empty"))
            .ToList();
}
