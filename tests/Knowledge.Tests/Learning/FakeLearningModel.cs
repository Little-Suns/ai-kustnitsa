using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Knowledge.Learning;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;

namespace Knowledge.Tests.Learning;

/// <summary>
/// WireMock posing as an OpenAI-compatible chat model for the learner. Routes by the marker the learner puts at the start
/// of its system prompts: <c>[kb-learn:extract]</c> → <see cref="OnExtract"/>, <c>[kb-learn:judge]</c> → <see cref="OnJudge"/>.
/// Handlers get the user message (transcript / article with fragments) and return the JSON the model "answers".
/// </summary>
public sealed class FakeLearningModel : IDisposable
{
    public FakeLearningModel()
    {
        Server.Given(Request.Create().WithPath("/v1/chat/completions").UsingPost())
            .RespondWith(Response.Create().WithCallback(request =>
            {
                var body = JsonNode.Parse(request.Body!)!;
                var messages = body["messages"]!.AsArray();
                var system = Content(messages[0]);
                var user = Content(messages[^1]);
                object answer;
                if (system.StartsWith(LearningModel.ExtractMarker, StringComparison.Ordinal))
                {
                    ExtractInputs.Enqueue(user);
                    answer = OnExtract(user);
                }
                else if (system.StartsWith(LearningModel.JudgeMarker, StringComparison.Ordinal))
                {
                    JudgeInputs.Enqueue(user);
                    answer = OnJudge(user);
                }
                else
                {
                    answer = new { error = "unexpected prompt" };
                }

                return new WireMock.ResponseMessage
                {
                    StatusCode = 200,
                    Headers = new Dictionary<string, WireMock.Types.WireMockList<string>> { ["Content-Type"] = new("application/json") },
                    BodyData = new WireMock.Util.BodyData
                    {
                        BodyAsString = Completion(answer as string ?? JsonSerializer.Serialize(answer)),
                        DetectedBodyType = WireMock.Types.BodyType.String,
                        Encoding = System.Text.Encoding.UTF8,
                    },
                };
            }));
    }

    public WireMockServer Server { get; } = WireMockServer.Start();

    public string BaseUrl => Server.Url + "/v1";

    public Func<string, object> OnExtract { get; set; } = _ => new { sentiment = "neutral", items = Array.Empty<object>() };

    public Func<string, object> OnJudge { get; set; } = _ => new { verdict = "new", fragment = 0, reason = "другое" };

    public ConcurrentQueue<string> ExtractInputs { get; } = new();

    public ConcurrentQueue<string> JudgeInputs { get; } = new();

    public int Calls => ExtractInputs.Count + JudgeInputs.Count;

    /// <summary>The extract answer with the given tone and items (question, answer).</summary>
    public static object Extract(string sentiment, params (string Question, string Answer)[] items) =>
        new { sentiment, items = items.Select(i => new { question = i.Question, answer = i.Answer }).ToArray() };

    /// <summary>Number of the fragment of the judge input that is an auto article (0 when none).</summary>
    public static int AutoFragment(string judgeInput)
    {
        var line = judgeInput.Split('\n').FirstOrDefault(l => l.Contains("] (авто)", StringComparison.Ordinal));
        return line is null ? 0 : int.Parse(line[1..line.IndexOf(']')]);
    }

    /// <summary>Number of the first fragment whose title contains <paramref name="title"/> (0 when none).</summary>
    public static int FragmentTitled(string judgeInput, string title)
    {
        var line = judgeInput.Split('\n').FirstOrDefault(l => l.StartsWith('[') && l.Contains(title, StringComparison.Ordinal));
        return line is null ? 0 : int.Parse(line[1..line.IndexOf(']')]);
    }

    public void Dispose() => Server.Stop();

    private static string Content(JsonNode? message) => message?["content"] switch
    {
        JsonValue v => v.GetValue<string>(),
        JsonArray parts => string.Concat(parts.Select(p => (string?)p?["text"])),
        _ => "",
    };

    private static string Completion(string content) =>
        new JsonObject
        {
            ["id"] = "chatcmpl-" + Guid.NewGuid().ToString("N"),
            ["object"] = "chat.completion",
            ["created"] = 1_760_000_000,
            ["model"] = "test-chat",
            ["choices"] = new JsonArray(new JsonObject
            {
                ["index"] = 0,
                ["message"] = new JsonObject { ["role"] = "assistant", ["content"] = content },
                ["finish_reason"] = "stop",
            }),
            ["usage"] = new JsonObject { ["prompt_tokens"] = 100, ["completion_tokens"] = 20, ["total_tokens"] = 120 },
        }.ToJsonString();
}
