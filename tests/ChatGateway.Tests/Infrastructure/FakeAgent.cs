using System.Collections.Concurrent;
using System.IO.Pipelines;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ChatGateway.AgentApi;
using ChatGateway.Conversations;

namespace ChatGateway.Tests.Infrastructure;

public delegate Task AgentScript(AgentTurnRequest request, Func<AgentEvent, Task> send, CancellationToken ct);

// In-memory agent behind the gateway's AgentClient: speaks the NDJSON contract of docs/agent-contract.md.
// The script decides what the turn streams; events are written to the response as they are sent.
public sealed class FakeAgent : HttpMessageHandler
{
    public ConcurrentQueue<AgentTurnRequest> Requests { get; } = new();

    public AgentScript Script { get; set; } = Echo;

    // GET /api/dialogs/{id}/journal and GET /api/stats answers (JSON); null — 404.
    public string? Journal { get; set; }

    public string? Stats { get; set; }

    // Same shape as the echo stub in src/Agent: status, word-by-word deltas, final message with buttons.
    public static async Task Echo(AgentTurnRequest request, Func<AgentEvent, Task> send, CancellationToken ct)
    {
        await send(new AgentEvent("status", Text: "Ищу в каталоге", Code: "searching_catalog"));
        var words = $"Эхо: {request.Text}".Split(' ');
        for (var i = 0; i < words.Length; i++)
        {
            await send(new AgentEvent("text-delta", Text: i == 0 ? words[i] : " " + words[i]));
        }

        await send(new AgentEvent("message", Text: string.Join(' ', words),
            Buttons: [new ChatButton("reply", "Повторить", Value: request.Text)],
            Attachments: [new ChatAttachment("kp.pdf", "https://example.test/kp.pdf", "application/pdf", 1024)]));
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var path = request.RequestUri?.AbsolutePath ?? "";
        if (request.Method == HttpMethod.Get)
        {
            var json = path.StartsWith("/api/dialogs/", StringComparison.Ordinal) ? Journal
                : path == "/api/stats" ? Stats
                : null;
            return json is null
                ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }

        if (path != AgentClient.TurnsPath)
        {
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        var turn = await request.Content!.ReadFromJsonAsync<AgentTurnRequest>(ChatJson.Options, ct)
            ?? throw new InvalidOperationException("Empty turn request");
        Requests.Enqueue(turn);

        var pipe = new Pipe();
        var script = Script;
        _ = Task.Run(async () =>
        {
            try
            {
                await script(turn, async ev =>
                {
                    var line = JsonSerializer.Serialize(ev, ChatJson.Options) + "\n";
                    await pipe.Writer.WriteAsync(Encoding.UTF8.GetBytes(line), ct);
                }, ct);
                await pipe.Writer.CompleteAsync();
            }
            catch (Exception ex)
            {
                await pipe.Writer.CompleteAsync(ex);
            }
        }, CancellationToken.None);

        var content = new StreamContent(pipe.Reader.AsStream());
        content.Headers.ContentType = new MediaTypeHeaderValue(AgentClient.NdjsonMediaType);
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }
}
