using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Unicode;

namespace Agent.Dialog;

// Events of docs/agent-contract.md, serialized one per NDJSON line.
public abstract record TurnEvent([property: JsonPropertyOrder(-1)] string Type)
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
    };

    public string ToJson() => JsonSerializer.Serialize(this, GetType(), Json);
}

public sealed record StatusEvent(string Code, string Text) : TurnEvent("status");

public sealed record TextDeltaEvent(string Text) : TurnEvent("text-delta");

public sealed record MessageEvent(string Text, IReadOnlyList<Button>? Buttons = null, IReadOnlyList<Attachment>? Attachments = null)
    : TurnEvent("message");

/// <summary>The dialog goes to a manager: the gateway opens the ticket from it (summary and slots are for the manager).</summary>
public sealed record HandoffEvent(string? TicketId, string? Reason, string? Text, string? Summary = null, JsonObject? Slots = null)
    : TurnEvent("handoff");

public sealed record ErrorEvent(string Code, string? Message) : TurnEvent("error");

/// <summary><c>reply</c>: label + value sent as the client's message; <c>link</c>: label + url.</summary>
public sealed record Button(string Type, string Label, string? Value = null, string? Url = null)
{
    public static Button Reply(string label, string value) => new("reply", label, value);

    public static Button Link(string label, string url) => new("link", label, Url: url);
}

public sealed record Attachment(string Name, string Url, string? ContentType = null, long? Size = null);
