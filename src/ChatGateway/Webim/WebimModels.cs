using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;

namespace ChatGateway.Webim;

// Wire format of Webim Smart bot 2.0 (https://webim.ru/kb/bots/smart-bot/v-2-0.html): snake_case JSON.
public static class WebimJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
    };
}

public static class WebimEvents
{
    public const string NewChat = "new_chat";
    public const string NewMessage = "new_message";
}

public static class WebimMessageKinds
{
    public const string Visitor = "visitor";
    public const string KeyboardResponse = "keyboard_response";
    public const string FileVisitor = "file_visitor";
    public const string Operator = "operator";
    public const string FileOperator = "file_operator";
    public const string Keyboard = "keyboard";
}

// Webim → bot: new_chat {chat: {id}, visitor, messages}, new_message {chat_id, message}; other events are acknowledged.
public sealed record WebimWebhook(
    string? Event,
    WebimChatRef? Chat,
    long? ChatId,
    WebimVisitor? Visitor,
    WebimIncomingMessage? Message,
    List<WebimIncomingMessage>? Messages);

public sealed record WebimChatRef(long Id);

// channel: {id, type, user_id} for messengers, null for the site widget; fields: what the site passed about the visitor.
public sealed record WebimVisitor(string? Id, JsonElement? Channel, JsonElement? Fields);

// kind visitor: text; keyboard_response: data.button {id, text}; file_visitor: data {state, name, url, media_type}.
public sealed record WebimIncomingMessage(string? Id, string? Kind, string? Text, JsonElement? Data);

// Bot → Webim.
public sealed record WebimButton(string Id, string Text);

public sealed record WebimFile(string Url, string Name, string MediaType);

public sealed record WebimOutgoingMessage(
    string Kind,
    string? Text = null,
    WebimFile? Data = null,
    IReadOnlyList<IReadOnlyList<WebimButton>>? Buttons = null);

// Result of a Webim call: Error is the Webim error code ("chat-not-found", …) or a transport error description.
public sealed record WebimResult(bool Ok, string? Error = null)
{
    public static readonly WebimResult Success = new(true);
}
