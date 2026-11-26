using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Knowledge.Learning;
using Knowledge.Search;
using Knowledge.Snapshot;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Knowledge.Tests.Learning;

/// <summary>
/// T-509: articles from resolved dialogs. Real Postgres (Testcontainers) with the gateway / agent tables the learner reads,
/// a fake chat model (WireMock, routed by prompt marker), fake embeddings, the real Knowledge endpoints.
/// </summary>
public sealed class LearningIntegrationTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private const int Dimensions = 64;

    private const string InstallmentQuestion = "Можно ли оплатить лицензию в рассрочку?";
    private const string InstallmentAnswer =
        "Рассрочку магазин не предоставляет: лицензию оплачивают сразу — по счёту или банковской картой.";

    private readonly PostgreSqlContainer _postgres = fixture.Container;
    private readonly string _snapshot = Path.Combine(Path.GetTempPath(), "kb-learn-test-" + Guid.NewGuid().ToString("N"));
    private readonly FakeEmbeddingGenerator _embeddings = new(Dimensions);
    private readonly FakeLearningModel _model = new();
    private WebApplicationFactory<Program> _app = null!;
    private int _ticket;

    public async Task InitializeAsync()
    {
        await Exec("DROP SCHEMA IF EXISTS knowledge CASCADE; DROP SCHEMA IF EXISTS gateway CASCADE; DROP SCHEMA IF EXISTS agent CASCADE;");
        await Exec(OtherServicesSchema);
        WriteSnapshot();
        _app = CreateApp(withChatModel: true);
        (await _app.CreateClient().PostAsync("/admin/reindex", null)).EnsureSuccessStatusCode();
    }

    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        _model.Dispose();
        if (Directory.Exists(_snapshot))
        {
            Directory.Delete(_snapshot, recursive: true);
        }
    }

    [Fact]
    public async Task Answer_with_a_personal_discount_is_not_written()
    {
        await ClosedTicket("special_terms",
            ("user", "Можно скидку на 50 лицензий Kaspersky?"),
            ("manager", "Для вашей компании действует персональная скидка 15%, итого 85 000 ₽. Счёт пришлю на info@romashka.ru."));
        // The model "forgets" to remove the discount: the code guard must stop it.
        _model.OnExtract = _ => FakeLearningModel.Extract("positive",
            ("Есть ли скидка на Kaspersky?", "Для вашей компании действует скидка 15%, итого 85 000 ₽."));

        var run = await Learn();

        Assert.Equal(1, run.Rejected);
        Assert.Equal(0, run.Created);
        Assert.Empty(_model.JudgeInputs);
        Assert.Equal(0, await Scalar("SELECT count(*) FROM knowledge.auto_articles"));
        Assert.Equal(0, await Scalar("SELECT count(*) FROM knowledge.chunks WHERE source = 'auto'"));
        Assert.Contains("сумма", await Text("SELECT detail FROM knowledge.learn_log"));
    }

    [Fact]
    public async Task Learned_article_is_found_by_search_kb_and_survives_reindex()
    {
        await ClosedTicket("other",
            ("user", "Можно ли купить лицензию в рассрочку?"),
            ("manager", "Рассрочки у нас нет, оплата сразу по счёту или картой."),
            ("user", "Понятно, спасибо!"));
        _model.OnExtract = _ => FakeLearningModel.Extract("positive", (InstallmentQuestion, InstallmentAnswer));

        var run = await Learn();

        Assert.Equal(1, run.Created);
        Assert.Contains("Менеджер [ИСТОЧНИК]: Рассрочки у нас нет", Assert.Single(_model.ExtractInputs));
        var found = await Search("можно ли оплатить в рассрочку");
        Assert.StartsWith(AutoArticleStore.UrlPrefix, found.Results[0].Url);
        Assert.Contains(InstallmentAnswer, found.Results[0].Text);
        Assert.Equal("hybrid", found.Mode);
        Assert.Equal(1, await Scalar("SELECT count(*) FROM knowledge.chunks WHERE source = 'auto' AND embedding IS NOT NULL"));

        // Re-indexing the site snapshot keeps the learned article; a second run does not take the ticket again.
        (await _app.CreateClient().PostAsync("/admin/reindex", null)).EnsureSuccessStatusCode();
        Assert.StartsWith(AutoArticleStore.UrlPrefix, (await Search("можно ли оплатить в рассрочку")).Results[0].Url);
        var again = await Learn();
        Assert.Equal(0, again.Dialogs);
        Assert.Single(_model.ExtractInputs);

        // The cabinet sees it with a link to the ticket.
        var article = Assert.Single(await _app.CreateClient().GetFromJsonAsync<List<AutoArticleDto>>("/api/kb/articles")
                                    ?? []);
        Assert.Equal("ticket", article.SourceKind);
        Assert.Equal("H-0001", article.SourceRef);
        Assert.Equal("active", article.Status);
    }

    [Fact]
    public async Task Duplicate_is_merged_into_the_existing_article()
    {
        _model.OnExtract = _ => FakeLearningModel.Extract("positive", (InstallmentQuestion, InstallmentAnswer));
        await ClosedTicket("other", ("user", "Есть рассрочка?"), ("manager", "Нет, оплата сразу."));
        await Learn();

        _model.OnJudge = input => FakeLearningModel.AutoFragment(input) is var n and > 0
            ? new
            {
                verdict = "duplicate", fragment = n, reason = "тот же вопрос",
                merged_question = InstallmentQuestion,
                merged_answer = InstallmentAnswer + " Постоплату для организаций согласует менеджер.",
            }
            : new { verdict = "new", fragment = 0, reason = "", merged_question = "", merged_answer = "" };
        await ClosedTicket("other", ("user", "А в рассрочку можно оплатить?"), ("manager", "Нет, только сразу; постоплату для организаций согласуем."));

        var run = await Learn();

        Assert.Equal(1, run.Merged);
        Assert.Equal(0, run.Created);
        var article = Assert.Single(await _app.CreateClient().GetFromJsonAsync<List<AutoArticleDto>>("/api/kb/articles") ?? []);
        Assert.Equal(2, article.MergedCount);
        Assert.Equal(["ticket:H-0001", "ticket:H-0002"], article.Sources);
        Assert.Contains("Постоплату для организаций", article.Answer);
        Assert.Equal(1, await Scalar("SELECT count(*) FROM knowledge.chunks WHERE source = 'auto'"));
        Assert.Contains("Постоплату для организаций", (await Search("рассрочка оплата лицензии")).Results[0].Text);
    }

    [Fact]
    public async Task Contradiction_goes_to_the_review_queue_and_is_written_only_when_accepted()
    {
        await ClosedTicket("other",
            ("user", "Физлицо может купить у вас лицензию?"),
            ("manager", "Нет, мы продаём только организациям."));
        _model.OnExtract = _ => FakeLearningModel.Extract("neutral",
            ("Может ли физическое лицо купить лицензию?", "Нет, магазин продаёт лицензии только организациям."));
        _model.OnJudge = input => new
        {
            verdict = "contradiction", fragment = FakeLearningModel.FragmentTitled(input, "Покупателям"), reason = "сайт говорит обратное",
        };

        var run = await Learn();

        Assert.Equal(1, run.Queued);
        Assert.Equal(0, await Scalar("SELECT count(*) FROM knowledge.auto_articles"));
        var client = _app.CreateClient();
        var review = Assert.Single(await client.GetFromJsonAsync<List<ReviewDto>>("/api/kb/reviews?status=pending") ?? []);
        Assert.Equal("https://store.example/buyers", review.ConflictUrl);
        Assert.Contains("Физическое лицо может купить", review.ConflictText);

        var accepted = await client.PostAsJsonAsync($"/api/kb/reviews/{review.Id}/accept", new { by = "Ольга" });
        accepted.EnsureSuccessStatusCode();
        var resolved = (await accepted.Content.ReadFromJsonAsync<ReviewDto>())!;
        Assert.Equal("accepted", resolved.Status);
        Assert.Equal("Ольга", resolved.ResolvedBy);
        Assert.NotNull(resolved.ArticleId);
        Assert.Equal(1, await Scalar("SELECT count(*) FROM knowledge.chunks WHERE source = 'auto'"));
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync($"/api/kb/reviews/{review.Id}/reject", new { })).StatusCode);
    }

    [Fact]
    public async Task Complaint_and_rude_dialogs_are_ignored_without_model_calls()
    {
        await ClosedTicket("complaint",
            ("user", "Ключ не пришёл уже неделю"),
            ("manager", "Ключ отправляется на email из заказа; проверьте папку «Спам»."));
        await ClosedTicket("other",
            ("user", "Это безобразие, где мой ключ?!"),
            ("manager", "Ключ отправляется на email из заказа; проверьте папку «Спам»."));

        var run = await Learn();

        Assert.Equal(2, run.Skipped);
        Assert.Equal(0, _model.Calls);
        Assert.Equal(0, await Scalar("SELECT count(*) FROM knowledge.auto_articles"));
        Assert.Equal(2, await Scalar("SELECT count(*) FROM knowledge.learn_log WHERE status = 'skipped'"));
    }

    [Fact]
    public async Task Negative_tone_by_the_model_is_ignored()
    {
        await ClosedTicket("other", ("user", "Ну и сервис…"), ("manager", "Ключи — в личном кабинете, раздел «Дистрибутивы и ключи»."));
        _model.OnExtract = _ => FakeLearningModel.Extract("negative", ("Где ключи?", "В личном кабинете."));

        var run = await Learn();

        Assert.Equal(1, run.Skipped);
        Assert.Equal(0, await Scalar("SELECT count(*) FROM knowledge.auto_articles"));
    }

    [Fact]
    public async Task Agent_dialog_learns_only_from_kb_confirmed_answers_and_needs_a_success_signal()
    {
        var thanked = await AgentDialog(
            new Turn("Сколько стоит Kaspersky на 10 ПК?", "Kaspersky Standard на 10 ПК — 12 990 ₽.", Tool: "pick_offer"),
            new Turn("Как получить ключи после оплаты?", "Ключи — в личном кабинете, раздел «Дистрибутивы и ключи».",
                Tool: "search_kb", KbFound: true),
            new Turn("Спасибо, всё понятно!", "Рад помочь!"));
        var silent = await AgentDialog(
            new Turn("Как получить ключи после оплаты?", "Ключи — в личном кабинете.", Tool: "search_kb", KbFound: true),
            new Turn("а если не пришли", "Напишите менеджеру."));
        var catalogOnly = await AgentDialog(
            new Turn("Сколько стоит Kaspersky на 10 ПК?", "12 990 ₽.", Tool: "pick_offer"),
            new Turn("Спасибо!", "Пожалуйста!"));
        _model.OnExtract = input => input.Contains("Спасибо, всё понятно")
            ? FakeLearningModel.Extract("positive", ("Где найти ключи после оплаты?", "В личном кабинете, раздел «Дистрибутивы и ключи»."))
            : FakeLearningModel.Extract("neutral", ("Где найти ключи после оплаты?", "В личном кабинете."));

        var run = await Learn();

        Assert.Equal(3, run.Dialogs);
        Assert.Equal(1, run.Created);
        var transcript = _model.ExtractInputs.Single(i => i.Contains("Спасибо, всё понятно"));
        Assert.DoesNotContain("12 990", transcript); // a catalog answer never reaches the model as a source
        Assert.Contains("Ассистент [ИСТОЧНИК]: Ключи — в личном кабинете", transcript);
        Assert.Equal(2, _model.ExtractInputs.Count); // the catalog-only dialog is skipped before the model
        Assert.Equal("processed", await Text($"SELECT status FROM knowledge.learn_log WHERE source_key = 'dialog:{thanked}'"));
        Assert.Contains("no success signal", await Text($"SELECT detail FROM knowledge.learn_log WHERE source_key = 'dialog:{silent}'"));
        Assert.Contains("no knowledge source", await Text($"SELECT detail FROM knowledge.learn_log WHERE source_key = 'dialog:{catalogOnly}'"));
    }

    [Fact]
    public async Task Hidden_article_leaves_search_and_comes_back_on_restore()
    {
        await ClosedTicket("other", ("user", "Рассрочка есть?"), ("manager", "Нет, оплата сразу."));
        _model.OnExtract = _ => FakeLearningModel.Extract("positive", (InstallmentQuestion, InstallmentAnswer));
        await Learn();
        var client = _app.CreateClient();
        var id = Assert.Single(await client.GetFromJsonAsync<List<AutoArticleDto>>("/api/kb/articles") ?? []).Id;

        var hidden = await client.PostAsJsonAsync($"/api/kb/articles/{id}/hide", new { by = "Ольга" });

        Assert.Equal("hidden", (await hidden.Content.ReadFromJsonAsync<AutoArticleDto>())!.Status);
        Assert.DoesNotContain((await Search("оплатить в рассрочку")).Results, r => r.Url.StartsWith(AutoArticleStore.UrlPrefix));
        Assert.Empty(await client.GetFromJsonAsync<List<AutoArticleDto>>("/api/kb/articles?status=active") ?? []);

        (await client.PostAsync($"/api/kb/articles/{id}/restore", null)).EnsureSuccessStatusCode();
        Assert.StartsWith(AutoArticleStore.UrlPrefix, (await Search("оплатить в рассрочку")).Results[0].Url);
    }

    [Fact]
    public async Task Without_a_chat_model_learning_is_off()
    {
        await using var app = CreateApp(withChatModel: false);
        await ClosedTicket("other", ("user", "Рассрочка есть?"), ("manager", "Нет, оплата сразу."));

        var run = await (await app.CreateClient().PostAsync("/admin/learn", null)).Content.ReadFromJsonAsync<LearnRunResult>();
        var status = await app.CreateClient().GetFromJsonAsync<JsonElement>("/api/kb/status");

        Assert.False(run!.Enabled);
        Assert.False(status.GetProperty("enabled").GetBoolean());
        Assert.Contains("Llm:ChatModel", status.GetProperty("disabledReason").GetString());
        Assert.Equal(0, _model.Calls);
        Assert.Equal(0, await Scalar("SELECT count(*) FROM knowledge.learn_log"));
    }

    // ---- infrastructure ----

    private WebApplicationFactory<Program> CreateApp(bool withChatModel) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("ConnectionStrings:db", _postgres.GetConnectionString());
            b.UseSetting("Knowledge:IndexOnStartup", "false");
            b.UseSetting("Knowledge:SnapshotPath", _snapshot);
            b.UseSetting("Knowledge:MinPageChars", "10");
            b.UseSetting("Llm:EmbeddingDimensions", Dimensions.ToString());
            b.UseSetting("Llm:BaseUrl", _model.BaseUrl);
            b.UseSetting("Llm:EmbeddingModel", "fake");
            b.UseSetting("Llm:MaxRetries", "0");
            if (withChatModel)
            {
                b.UseSetting("Llm:ChatModel", "test-chat");
            }

            b.UseSetting("Learning:PollSeconds", "0");
            b.UseSetting("Learning:DialogIdleMinutes", "0");
            b.ConfigureServices(services =>
            {
                services.RemoveAll<IEmbeddingGenerator<string, Embedding<float>>>();
                services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(_embeddings);
            });
        });

    private async Task<LearnRunResult> Learn()
    {
        var response = await _app.CreateClient().PostAsync("/admin/learn", null);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<LearnRunResult>())!;
    }

    private async Task<SearchKbResponse> Search(string query)
    {
        var response = await _app.CreateClient().PostAsJsonAsync("/tools/search_kb", new { query, limit = 3 });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<SearchKbResponse>())!;
    }

    // A ticket closed by a manager now; the messages were written a minute earlier, in order.
    private async Task<string> ClosedTicket(string reason, params (string Role, string Text)[] messages)
    {
        var id = $"H-{++_ticket:0000}";
        var conversation = Guid.NewGuid();
        await Exec($"""
            INSERT INTO gateway.tickets (id, conversation_id, reason, status, closed_at)
            VALUES ('{id}', '{conversation}', '{reason}', 'closed', now())
            """);
        for (var i = 0; i < messages.Length; i++)
        {
            await using var c = new NpgsqlConnection(_postgres.GetConnectionString());
            await c.OpenAsync();
            await using var cmd = new NpgsqlCommand("""
                INSERT INTO gateway.messages (id, conversation_id, event_id, turn_event_id, turn_id, role, text, created_at)
                VALUES (gen_random_uuid(), @c, @e, @e, gen_random_uuid(), @role, @text, now() - interval '1 minute')
                """, c);
            cmd.Parameters.AddWithValue("c", conversation);
            cmd.Parameters.AddWithValue("e", (long)i + 1);
            cmd.Parameters.AddWithValue("role", messages[i].Role);
            cmd.Parameters.AddWithValue("text", messages[i].Text);
            await cmd.ExecuteNonQueryAsync();
        }

        return id;
    }

    private sealed record Turn(string User, string Assistant, string? Tool = null, bool KbFound = false);

    // An agent dialog without a handoff, last turn an hour ago.
    private async Task<Guid> AgentDialog(params Turn[] turns)
    {
        var conversation = Guid.NewGuid();
        await using var c = new NpgsqlConnection(_postgres.GetConnectionString());
        await c.OpenAsync();
        foreach (var t in turns)
        {
            var turnId = Guid.NewGuid();
            var output = t.Tool == "search_kb"
                ? JsonSerializer.Serialize(new
                {
                    query = t.User, mode = "fulltext",
                    results = t.KbFound ? new[] { new { url = "https://docs.example/keys", title = "Ключи", heading = "", text = "…", score = 0.1 } } : [],
                })
                : """{"status":"match","price":12990}""";
            await using var cmd = new NpgsqlCommand("""
                INSERT INTO agent.turns (turn_id, conversation_id, created_at) VALUES (@t, @c, now() - interval '1 hour');
                INSERT INTO agent.messages (conversation_id, turn_id, role, text) VALUES (@c, @t, 'user', @u), (@c, @t, 'assistant', @a);
                INSERT INTO agent.tool_calls (conversation_id, turn_id, tool, output, status)
                SELECT @c, @t, @tool, @output, 'ok' WHERE @tool::text IS NOT NULL;
                """, c);
            cmd.Parameters.AddWithValue("t", turnId);
            cmd.Parameters.AddWithValue("c", conversation);
            cmd.Parameters.AddWithValue("u", t.User);
            cmd.Parameters.AddWithValue("a", t.Assistant);
            cmd.Parameters.AddWithValue("tool", (object?)t.Tool ?? DBNull.Value);
            cmd.Parameters.AddWithValue("output", output);
            await cmd.ExecuteNonQueryAsync();
        }

        return conversation;
    }

    // The columns of gateway / agent tables the learner reads (the real ones are created by those services' migrations;
    // the E2E scenario runs against them).
    private const string OtherServicesSchema = """
        CREATE SCHEMA gateway;
        CREATE TABLE gateway.tickets (id text PRIMARY KEY, conversation_id uuid NOT NULL, reason text NOT NULL, status text NOT NULL,
                                      closed_at timestamptz);
        CREATE TABLE gateway.messages (id uuid PRIMARY KEY, conversation_id uuid NOT NULL, event_id bigint NOT NULL,
                                       turn_event_id bigint NOT NULL, turn_id uuid NOT NULL, role text NOT NULL, text text NOT NULL,
                                       created_at timestamptz NOT NULL);
        CREATE SCHEMA agent;
        CREATE TABLE agent.turns (turn_id uuid PRIMARY KEY, conversation_id uuid NOT NULL, created_at timestamptz NOT NULL);
        CREATE TABLE agent.messages (id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY, conversation_id uuid NOT NULL,
                                     turn_id uuid NOT NULL, role text NOT NULL, text text NOT NULL);
        CREATE TABLE agent.tool_calls (id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY, conversation_id uuid NOT NULL,
                                       turn_id uuid NOT NULL, tool text NOT NULL, output text NOT NULL, status text NOT NULL);
        CREATE TABLE agent.handoffs (ticket_id text PRIMARY KEY, conversation_id uuid NOT NULL);
        """;

    private async Task Exec(string sql)
    {
        await using var c = new NpgsqlConnection(_postgres.GetConnectionString());
        await c.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, c);
        await cmd.ExecuteNonQueryAsync();
    }

    private async Task<long> Scalar(string sql)
    {
        await using var c = new NpgsqlConnection(_postgres.GetConnectionString());
        await c.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, c);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync());
    }

    private async Task<string> Text(string sql)
    {
        await using var c = new NpgsqlConnection(_postgres.GetConnectionString());
        await c.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, c);
        return (string)(await cmd.ExecuteScalarAsync())!;
    }

    private void WriteSnapshot() =>
        KbSnapshot.Write(_snapshot, "test", new (string Url, string Title, string Markdown)[]
            {
                ("https://docs.example/keys", "Ключи и дистрибутивы", """
                    # Ключи и дистрибутивы

                    Откройте личный кабинет и перейдите в раздел Дистрибутивы и ключи. Там можно получить ключи активации.
                    """),
                ("https://store.example/delivery", "Оплата и доставка", """
                    # Оплата и доставка

                    Способы оплаты: банковский платёж, банковская карта, СБП. Электронные лицензии доставляются по почте.
                    """),
                ("https://store.example/buyers", "Покупателям", """
                    # Покупателям

                    Физическое лицо может купить лицензию в интернет-магазине и оплатить её картой. Юридические лица оплачивают по счёту.
                    """),
            }
            .Select(p => (new SnapshotPage(p.Url, p.Title, KbSnapshot.FileNameFor(new Uri(p.Url)), DateTimeOffset.UtcNow), p.Markdown))
            .ToList());
}
