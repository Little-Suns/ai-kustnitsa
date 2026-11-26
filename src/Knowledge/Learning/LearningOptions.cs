namespace Knowledge.Learning;

/// <summary>Configuration section <c>Learning</c>: auto-append of articles from resolved dialogs (docs/knowledge-learning.md).</summary>
public sealed class LearningOptions
{
    public const string Section = "Learning";

    /// <summary>Master switch. Even when on, the learner stays off without a chat model (Llm:BaseUrl, Llm:ChatModel).</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Pause between polls of resolved dialogs. 0 — no background polling (POST /admin/learn only).</summary>
    public int PollSeconds { get; set; } = 60;

    /// <summary>A dialog without a handoff is taken once no turn happened for this long (the client has left).</summary>
    public int DialogIdleMinutes { get; set; } = 30;

    /// <summary>Only tickets closed / dialogs active within this window are considered (not the whole history on first start).</summary>
    public int LookbackDays { get; set; } = 7;

    /// <summary>Tickets and dialogs taken per poll (each costs 1 + up to 3 model calls).</summary>
    public int BatchSize { get; set; } = 10;

    /// <summary>A source whose processing failed (model error) is retried up to this many times.</summary>
    public int MaxAttempts { get; set; } = 3;

    /// <summary>Question/answer pairs taken from one dialog.</summary>
    public int MaxItemsPerDialog { get; set; } = 3;

    /// <summary>Fragments of the base the judge compares a new article with.</summary>
    public int SimilarCandidates { get; set; } = 3;
}
