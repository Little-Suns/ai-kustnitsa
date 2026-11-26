namespace ChatGateway.Conversations;

// Every agent turn costs model tokens: these bound how many run at once and how many may wait (docs/chat-api.md).
public sealed class TurnLimitOptions
{
    public const string Section = "Turns";

    // Agent calls running at the same time across all conversations (widget and Webim); the rest wait for a slot.
    public int MaxConcurrent { get; set; } = 8;

    // Turns of one conversation waiting behind its running turn; one more message is refused with 429.
    public int MaxQueuedPerConversation { get; set; } = 3;

    // Accepted but unfinished turns of the whole gateway (running + waiting); one more message is refused with 429.
    public int MaxPendingTotal { get; set; } = 200;
}

// Global slots for agent calls. A singleton: shared by the widget API and the Webim adapter.
public sealed class AgentTurnSlots(Microsoft.Extensions.Options.IOptions<TurnLimitOptions> options) : IDisposable
{
    private readonly SemaphoreSlim _slots = new(Math.Max(1, options.Value.MaxConcurrent));

    public bool TryEnter() => _slots.Wait(0);

    public Task EnterAsync(CancellationToken ct) => _slots.WaitAsync(ct);

    public void Exit() => _slots.Release();

    public void Dispose() => _slots.Dispose();
}

public enum TurnRefusal
{
    None,

    // This conversation already has MaxQueuedPerConversation turns waiting.
    ConversationBusy,

    // The gateway has MaxPendingTotal unfinished turns.
    Overloaded,
}
