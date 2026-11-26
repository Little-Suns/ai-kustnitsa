using System.Net.Http.Json;
using System.Text.Json;
using ChatGateway.Tests.Infrastructure;
using E2E.Tests.Infrastructure;

namespace E2E.Tests;

// T-509 acceptance: handoff → the manager answers and closes the ticket → the knowledge service learns an article →
// a new client asks the same → the agent's search_kb finds the article. Gateway + agent + knowledge, one Postgres.
[Collection(PostgresCollection.Name)]
public sealed class KnowledgeLearningScenarioTests(PostgresFixture postgres) : IAsyncLifetime
{
    private const string Question = "Можно ли получать закрывающие документы через ЭДО?";
    private const string Answer = "Да, закрывающие документы магазин отправляет через ЭДО (Диадок, СБИС); это указывают при оформлении заказа.";

    private KnowledgeHost _knowledge = null!;
    private AgentHost _agent = null!;
    private GatewayHost _gateway = null!;

    public Task InitializeAsync()
    {
        _knowledge = new KnowledgeHost(postgres);
        _agent = new AgentHost(postgres) { Knowledge = _knowledge };
        _ = _agent.Server; // the services share the database: migrate one by one
        _ = _knowledge.Server;
        _gateway = new GatewayHost(postgres, _agent) { Knowledge = _knowledge };
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await _gateway.DisposeAsync();
        await _agent.DisposeAsync();
        await _knowledge.DisposeAsync();
    }

    [Fact]
    public async Task Manager_answer_becomes_an_article_the_agent_finds_for_the_next_client()
    {
        // 1. The agent cannot answer and hands the dialog off.
        _agent.Model(
            Completions.Tool("handoff", new { reason = "other", summary = "Клиент спрашивает про ЭДО" }),
            Completions.Text("Передал ваш вопрос менеджеру."));
        var manager = await _gateway.ManagerClientAsync();
        var (client, conversation) = await _gateway.StartConversationAsync();
        var url = $"/api/conversations/{conversation.Id}";
        await using (var sse = await SseStream.OpenAsync(client, $"{url}/events"))
        {
            await client.PostAsJsonAsync($"{url}/messages", new { text = "А документы через ЭДО вы отправляете?" });
            var turn = await sse.ReadTurnsAsync(1, timeoutSeconds: 30);
            var ticketId = Assert.Single(turn, e => e.Type == "handoff").Data.GetProperty("ticketId").GetString()!;

            // 2. The manager answers and closes the ticket.
            (await manager.PostAsJsonAsync($"/api/manager/tickets/{ticketId}/reply",
                new { text = "Да, отправляем через Диадок или СБИС — отметьте ЭДО при заказе.", name = "Ольга" })).EnsureSuccessStatusCode();
            (await manager.PostAsJsonAsync($"/api/manager/tickets/{ticketId}/close", new { text = "Хорошего дня!" })).EnsureSuccessStatusCode();

            // 3. The learner takes the closed ticket: the manager's answer is the source, the article is written.
            _knowledge.OnExtract = transcript => transcript.Contains("Менеджер [ИСТОЧНИК]: Да, отправляем через Диадок")
                ? new { sentiment = "neutral", items = new[] { new { question = Question, answer = Answer } } }
                : new { sentiment = "neutral", items = Array.Empty<object>() };
            var run = await (await _knowledge.CreateClient().PostAsync("/admin/learn", null)).Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(run.GetProperty("created").GetInt32() >= 1, run.ToString());

            // The cabinet shows it (gateway → knowledge), linked to the ticket.
            var articles = await manager.GetFromJsonAsync<JsonElement>("/api/manager/kb/articles?status=active");
            var article = articles.EnumerateArray().Single(a => a.GetProperty("sourceRef").GetString() == ticketId);
            Assert.Equal(Answer, article.GetProperty("answer").GetString());
            Assert.StartsWith("kb://auto/", article.GetProperty("url").GetString());

            // 4. Another client asks the same: the agent's search_kb returns the learned article.
            _agent.Model(
                Completions.Tool("search_kb", new { query = "закрывающие документы через ЭДО" }),
                Completions.Text("Да, документы отправляем через ЭДО — отметьте это при заказе."));
            var (other, otherConversation) = await _gateway.StartConversationAsync();
            var otherUrl = $"/api/conversations/{otherConversation.Id}";
            await using var otherSse = await SseStream.OpenAsync(other, $"{otherUrl}/events");
            await other.PostAsJsonAsync($"{otherUrl}/messages", new { text = "Документы по ЭДО получить можно?" });
            var answer = (await otherSse.ReadTurnsAsync(1, timeoutSeconds: 30)).Last();
            Assert.Equal("Да, документы отправляем через ЭДО — отметьте это при заказе.", answer.Data.GetProperty("text").GetString());

            var journal = await _agent.CreateClient().GetFromJsonAsync<JsonElement>($"/api/dialogs/{otherConversation.Id}/journal");
            var call = journal.GetProperty("turns")[0].GetProperty("toolCalls")[0];
            Assert.Equal("search_kb", call.GetProperty("tool").GetString());
            Assert.Equal("ok", call.GetProperty("status").GetString());
            Assert.Contains(article.GetProperty("url").GetString()!, call.GetProperty("output").GetString());
            Assert.Contains("Диадок", call.GetProperty("output").GetString());
        }

        // The manager rolls the article back: it is gone from the search at once.
        var id = (await manager.GetFromJsonAsync<JsonElement>("/api/manager/kb/articles?status=active"))
            .EnumerateArray().Single(a => a.GetProperty("question").GetString() == Question).GetProperty("id").GetInt64();
        (await manager.PostAsJsonAsync($"/api/manager/kb/articles/{id}/hide", new { name = "Ольга" })).EnsureSuccessStatusCode();
        var search = await (await _knowledge.CreateClient().PostAsJsonAsync("/tools/search_kb", new { query = "закрывающие документы ЭДО" }))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.DoesNotContain(search.GetProperty("results").EnumerateArray(), r => r.GetProperty("url").GetString()!.StartsWith("kb://auto/"));
    }
}
