namespace Agent.Dialog;

/// <summary>Limits and settings of a dialog turn, configuration section <c>Agent</c>.</summary>
public sealed class AgentOptions
{
    public const string SectionName = "Agent";

    /// <summary>Model rounds with tool calls per turn; then the model must answer with what it has.</summary>
    public int MaxToolSteps { get; set; } = 8;

    /// <summary>Whole-turn budget; below the gateway limit (Agent:TurnTimeoutSeconds = 180 there).</summary>
    public int TurnTimeoutSeconds { get; set; } = 150;

    /// <summary>Token budget of a turn (all model calls); when exceeded, tools are switched off and the model answers.</summary>
    public long MaxTurnTokens { get; set; } = 80_000;

    public int MaxOutputTokens { get; set; } = 1500;

    public float? Temperature { get; set; } = 0.2f;

    /// <summary>
    /// Reasoning effort sent to the model (None, Low, Medium, High, ExtraHigh); null — the provider default. Reasoning
    /// tokens count towards <see cref="MaxOutputTokens"/>: minimax-m3.1-flash on polza.ai reasons at «max» by default.
    /// </summary>
    public Microsoft.Extensions.AI.ReasoningEffort? ReasoningEffort { get; set; }

    /// <summary>Messages of the dialog given to the model.</summary>
    public int HistoryLimit { get; set; } = 30;

    /// <summary>Pause between text-delta chunks of the checked answer («печатающийся» вывод).</summary>
    public int DeltaDelayMs { get; set; } = 15;

    /// <summary>Words per text-delta chunk.</summary>
    public int DeltaWords { get; set; } = 3;

    /// <summary>
    /// Prefix of the quote PDF url for the client (create_quote returns a relative /api/quotes/{id}.pdf).
    /// Empty — the relative url is sent as-is (the gateway / proxy serves it).
    /// </summary>
    public string? PublicBaseUrl { get; set; }

    /// <summary>Tool answers longer than this are cut before going to the model.</summary>
    public int MaxToolOutputChars { get; set; } = 12_000;

    /// <summary>
    /// Tokens of all turns in the last 24 hours; above it a turn ends with <c>error agent_unavailable</c> before any
    /// model call. 0 — no limit.
    /// </summary>
    public long DailyTokenBudget { get; set; }

    /// <summary>The same for the cost (in the currency of <c>Llm:*PricePerMillionTokens</c>). 0 — no limit.</summary>
    public decimal DailyCostBudget { get; set; }

    /// <summary>
    /// Service instructions of the agent (price regeneration, tools limit) go to the model as system messages.
    /// false — as user messages, for providers / chat templates that accept a system message only first.
    /// </summary>
    public bool ServiceMessagesAsSystem { get; set; } = true;
}
