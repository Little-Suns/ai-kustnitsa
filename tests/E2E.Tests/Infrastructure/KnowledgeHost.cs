extern alias KnowledgeApp;

using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;
using LearningModel = KnowledgeApp::Knowledge.Learning.LearningModel;

namespace E2E.Tests.Infrastructure;

/// <summary>
/// The real Knowledge service (full-text search, no embeddings) with its own fake chat model for the learner: answers are
/// chosen by <see cref="OnExtract"/> / <see cref="OnJudge"/> from the user message of the learner's prompts.
/// Background polling is off; tests run the learner with POST /admin/learn.
/// </summary>
public sealed class KnowledgeHost : WebApplicationFactory<KnowledgeApp::Program>
{
    private readonly PostgresFixture _postgres;

    public KnowledgeHost(PostgresFixture postgres)
    {
        _postgres = postgres;
        Llm.Given(Request.Create().WithPath("/v1/chat/completions").UsingPost())
            .RespondWith(Response.Create().WithCallback(request =>
            {
                var messages = JsonNode.Parse(request.Body!)!["messages"]!.AsArray();
                var system = (string?)messages[0]?["content"] ?? "";
                var user = (string?)messages[^1]?["content"] ?? "";
                Prompts.Enqueue(user);
                var answer = system.StartsWith(LearningModel.ExtractMarker, StringComparison.Ordinal) ? OnExtract(user)
                    : system.StartsWith(LearningModel.JudgeMarker, StringComparison.Ordinal) ? OnJudge(user)
                    : new { error = "unexpected prompt" };
                return new WireMock.ResponseMessage
                {
                    StatusCode = 200,
                    Headers = new Dictionary<string, WireMock.Types.WireMockList<string>> { ["Content-Type"] = new("application/json") },
                    BodyData = new WireMock.Util.BodyData
                    {
                        BodyAsString = Completions.Text(JsonSerializer.Serialize(answer)),
                        DetectedBodyType = WireMock.Types.BodyType.String,
                        Encoding = System.Text.Encoding.UTF8,
                    },
                };
            }));
    }

    public WireMockServer Llm { get; } = WireMockServer.Start();

    public ConcurrentQueue<string> Prompts { get; } = new();

    public Func<string, object> OnExtract { get; set; } = _ => new { sentiment = "neutral", items = Array.Empty<object>() };

    public Func<string, object> OnJudge { get; set; } = _ => new { verdict = "new", fragment = 0, reason = "" };

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("ConnectionStrings:db", _postgres.ConnectionString);
        builder.UseSetting("Knowledge:IndexOnStartup", "false");
        builder.UseSetting("Llm:BaseUrl", Llm.Url + "/v1");
        builder.UseSetting("Llm:ChatModel", "test-chat");
        builder.UseSetting("Llm:MaxRetries", "0");
        builder.UseSetting("Learning:PollSeconds", "0");
        builder.UseSetting("Learning:DialogIdleMinutes", "0");
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        Llm.Stop();
    }
}
