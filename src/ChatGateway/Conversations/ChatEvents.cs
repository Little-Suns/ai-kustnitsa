using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;

namespace ChatGateway.Conversations;

// Public event contract of GET /api/conversations/{id}/events (see docs/chat-api.md).
public static class ChatEventTypes
{
    public const string Status = "status";
    public const string TextDelta = "text-delta";
    public const string Message = "message";
    public const string Handoff = "handoff";
    public const string Error = "error";
}

public static class ChatRoles
{
    public const string User = "user";
    public const string Assistant = "assistant";
    public const string Manager = "manager";
}

// Status codes the gateway itself writes (the agent has its own: thinking, searching_catalog, …).
public static class ChatStatusCodes
{
    // The dialog is with a manager: the message is saved and shown to the manager, the agent does not answer.
    public const string WaitingManager = "waiting_manager";

    // All agent slots are busy (Turns:MaxConcurrent): the turn waits, the answer comes later.
    public const string Queued = "queued";
}

public static class ChatJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        // Cyrillic as is (not \uXXXX); HTML-sensitive characters are still escaped.
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
    };
}

// type: "reply" — clicking sends Value as a user message; "link" — opens Url.
public sealed record ChatButton(string Type, string Label, string? Value = null, string? Url = null);

public sealed record ChatAttachment(string Name, string Url, string? ContentType = null, long? Size = null);

// A form under an assistant message (T-544): the client fills it in and the widget sends one ordinary user message
// "Label: value; …". type: "select" (one of Options) or "text" (checked by Pattern, a JS regex; Error — its message).
public sealed record ChatForm(string Id, string? Title, IReadOnlyList<ChatFormField> Fields, string SubmitLabel);

public sealed record ChatFormField(
    string Id,
    string Label,
    string Type,
    bool Required,
    IReadOnlyList<ChatFormOption>? Options = null,
    string? Pattern = null,
    string? Error = null,
    string? Placeholder = null,
    string? Value = null);

public sealed record ChatFormOption(string Value, string Label);

// Who wrote the message; set for manager messages: {role: "manager", name}.
public sealed record MessageAuthor(string Role, string? Name);

public sealed record MessageDto(
    Guid Id,
    Guid TurnId,
    string Role,
    string Text,
    IReadOnlyList<ChatButton> Buttons,
    IReadOnlyList<ChatAttachment> Attachments,
    DateTimeOffset CreatedAt,
    MessageAuthor? Author = null,
    ChatForm? Form = null);

public sealed record StatusEventData(Guid TurnId, string Text, string? Code = null);

public sealed record TextDeltaEventData(Guid TurnId, string Text);

public sealed record HandoffEventData(Guid TurnId, string? TicketId, string? Reason, string? Text);

public sealed record ErrorEventData(Guid TurnId, string Code, string Message);

// Request/response bodies of the REST endpoints.
public sealed record CreateConversationResponse(Guid Id, string Token, DateTimeOffset CreatedAt);

public sealed record SendMessageRequest(string? Text);

public sealed record SendMessageResponse(Guid MessageId, long EventId);

// EndedAt: when the conversation ended (null — still active); a new message to it gets 409 conversation_ended.
public sealed record HistoryResponse(IReadOnlyList<MessageDto> Messages, long LastEventId, DateTimeOffset? EndedAt = null);

// Machine-readable "code" of problem responses of the chat API.
public static class ConversationErrorCodes
{
    public const string ConversationEnded = "conversation_ended";
}
