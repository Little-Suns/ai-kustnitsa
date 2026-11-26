namespace ChatGateway.Manager;

// Lifecycle of a ticket: open → in_progress → answered → closed / returned_to_agent (docs/manager-api.md).
// A client message to an answered ticket moves it back to in_progress (the manager has something to read).
public static class TicketStatuses
{
    public const string Open = "open";
    public const string InProgress = "in_progress";
    public const string Answered = "answered";
    public const string Closed = "closed";
    public const string ReturnedToAgent = "returned_to_agent";

    public static readonly string[] All = [Open, InProgress, Answered, Closed, ReturnedToAgent];

    // While a ticket is active, the dialog belongs to the manager: the agent is not called.
    public static readonly string[] Active = [Open, InProgress, Answered];

    public static bool IsActive(string status) => Active.Contains(status);
}
