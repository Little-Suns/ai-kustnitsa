using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Knowledge.Indexing;
using Knowledge.Search;
using Knowledge.Snapshot;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Knowledge.Tests;

/// <summary>One pgvector/pgvector:pg17 container for the test class; every test starts from an empty schema.</summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    public PostgreSqlContainer Container { get; } = new PostgreSqlBuilder("pgvector/pgvector:pg17")
        .WithDatabase("softline")
        .Build();

    public Task InitializeAsync() => Container.StartAsync();

    public Task DisposeAsync() => Container.DisposeAsync().AsTask();
}

/// <summary>Real Postgres with pgvector (Testcontainers), fake deterministic embeddings, the real HTTP endpoint.</summary>
public sealed class SearchIntegrationTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private const int Dimensions = 64;

    private readonly PostgreSqlContainer _postgres = fixture.Container;

    private readonly string _snapshot = Path.Combine(Path.GetTempPath(), "kb-snapshot-test-" + Guid.NewGuid().ToString("N"));
    private readonly FakeEmbeddingGenerator _embeddings = new(Dimensions);

    public async Task InitializeAsync()
    {
        // The service migrates on startup: dropping the schema (with its migrations history) gives a fresh database.
        await Scalar("DROP SCHEMA IF EXISTS knowledge CASCADE");
        WriteSnapshot(DefaultPages());
    }

    public Task DisposeAsync()
    {
        if (Directory.Exists(_snapshot))
        {
            Directory.Delete(_snapshot, recursive: true);
        }

        return Task.CompletedTask;
    }

    [Fact]
    public async Task Hybrid_search_finds_relevant_fragments_through_the_endpoint()
    {
        await using var app = CreateApp(withModel: true);
        await Index(app);

        var keys = await Search(app, "как получить ключи");
        var delivery = await Search(app, "сроки доставки");
        var person = await Search(app, "можно ли купить физическому лицу");

        Assert.Equal("hybrid", keys.Mode);
        Assert.Equal("https://docs.example/keys", keys.Results[0].Url);
        Assert.Equal("https://store.example/delivery", delivery.Results[0].Url);
        Assert.Contains("Виды и сроки доставки", delivery.Results[0].Text);
        Assert.Equal("https://store.example/buyers", person.Results[0].Url);
        Assert.InRange(keys.Results.Count, 1, 5);
    }

    [Fact]
    public async Task Without_model_index_and_search_use_full_text_only()
    {
        await using var app = CreateApp(withModel: false);

        var result = await Index(app);
        var found = await Search(app, "сроки доставки");
        var person = await Search(app, "можно ли купить физлицу"); // colloquial form, expanded to «физическое лицо»

        Assert.Equal("skipped: model not configured", result.EmbeddingStatus);
        Assert.Equal(0, _embeddings.Calls);
        Assert.Equal("fulltext", found.Mode);
        Assert.Equal("https://store.example/delivery", found.Results[0].Url);
        Assert.Equal("https://store.example/buyers", person.Results[0].Url);
        Assert.Equal(0, await Scalar("SELECT count(*) FROM knowledge.chunks WHERE embedding IS NOT NULL"));
    }

    [Fact]
    public async Task Reindex_does_not_duplicate_chunks_nor_recompute_unchanged_embeddings()
    {
        await using var app = CreateApp(withModel: true);
        var first = await Index(app);
        var embeddedTexts = _embeddings.Inputs;

        var second = await Index(app);

        Assert.Equal(first.Chunks, second.Chunks);
        Assert.Equal(first.Chunks, second.Unchanged);
        Assert.Equal(0, second.Inserted + second.Updated + second.Deleted + second.Embedded);
        Assert.Equal(embeddedTexts, _embeddings.Inputs);
        Assert.Equal(first.Chunks, await Scalar("SELECT count(*) FROM knowledge.chunks"));
        Assert.Equal(first.Chunks, await Scalar("SELECT count(*) FROM knowledge.chunks WHERE embedding IS NOT NULL"));

        // One page changes, one disappears: only the changed chunk is embedded again.
        var pages = DefaultPages();
        pages[0] = pages[0] with { Markdown = pages[0].Markdown.Replace("Дистрибутивы и ключи", "Ключи и дистрибутивы") };
        pages.RemoveAt(2);
        WriteSnapshot(pages);

        var third = await Index(app);

        Assert.Equal(1, third.Updated);
        Assert.Equal(1, third.Embedded);
        Assert.True(third.Deleted > 0);
        Assert.Equal(third.Chunks, await Scalar("SELECT count(*) FROM knowledge.chunks"));
        Assert.Equal(0, await Scalar("SELECT count(*) FROM knowledge.chunks WHERE url = 'https://store.example/buyers'"));
    }

    [Fact]
    public async Task Embedding_column_follows_configured_dimensions()
    {
        await using var app = CreateApp(withModel: true);
        await Index(app);

        Assert.Equal(Dimensions, await Scalar("""
            SELECT atttypmod FROM pg_attribute
            WHERE attrelid = 'knowledge.chunks'::regclass AND attname = 'embedding'
            """));
        Assert.Equal(1, await Scalar("SELECT count(*) FROM pg_indexes WHERE indexname = 'ix_chunks_embedding' AND indexdef LIKE '%hnsw%'"));
    }

    [Fact]
    public async Task Empty_query_is_rejected()
    {
        await using var app = CreateApp(withModel: false);
        var client = app.CreateClient();

        var response = await client.PostAsJsonAsync("/tools/search_kb", new { query = " " });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Too_long_query_is_rejected()
    {
        await using var app = CreateApp(withModel: false);
        var client = app.CreateClient();

        var ok = await client.PostAsJsonAsync("/tools/search_kb", new { query = new string('а', 1000) });
        var tooLong = await client.PostAsJsonAsync("/tools/search_kb", new { query = new string('а', 1001) });

        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
        Assert.Contains("1000", await tooLong.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Slow_query_embedding_falls_back_to_full_text_within_the_timeout()
    {
        await using var app = CreateApp(withModel: true, configure: b => b.UseSetting("Knowledge:SearchEmbeddingTimeoutMs", "300"));
        await Index(app);
        _embeddings.Delay = TimeSpan.FromSeconds(30);

        var started = System.Diagnostics.Stopwatch.StartNew();
        var found = await Search(app, "сроки доставки");

        Assert.True(started.Elapsed < TimeSpan.FromSeconds(10), $"search took {started.Elapsed}");
        Assert.Equal("fulltext", found.Mode);
        Assert.Equal("https://store.example/delivery", found.Results[0].Url);
    }

    [Fact]
    public async Task Partially_mounted_snapshot_does_not_delete_fragments()
    {
        await using var app = CreateApp(withModel: false);
        var first = await Index(app);

        // index.json still lists 4 pages, but the files of 2 of them are gone (half-copied volume, broken mount).
        foreach (var file in Directory.EnumerateFiles(Path.Combine(_snapshot, KbSnapshot.PagesDir)).Take(2))
        {
            File.Delete(file);
        }

        var response = await app.CreateClient().PostAsync("/admin/reindex", null);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("2 of 4", await response.Content.ReadAsStringAsync());
        Assert.Equal(first.Chunks, await Scalar("SELECT count(*) FROM knowledge.chunks"));
    }

    [Fact]
    public async Task One_missing_page_file_is_tolerated()
    {
        var pages = DefaultPages();
        pages.AddRange(Enumerable.Range(1, 8).Select(i => new Page($"https://store.example/extra{i}", $"Страница {i}", $"# Страница {i}\n\nТекст страницы номер {i}.")));
        WriteSnapshot(pages);
        await using var app = CreateApp(withModel: false);
        File.Delete(Path.Combine(_snapshot, KbSnapshot.PagesDir, KbSnapshot.FileNameFor(new Uri("https://store.example/extra1"))));

        var result = await Index(app);

        Assert.Equal(11, result.Pages);
    }

    private WebApplicationFactory<Program> CreateApp(bool withModel, Action<Microsoft.AspNetCore.Hosting.IWebHostBuilder>? configure = null) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            configure?.Invoke(b);
            b.UseSetting("ConnectionStrings:db", _postgres.GetConnectionString());
            b.UseSetting("Knowledge:IndexOnStartup", "false");
            b.UseSetting("Knowledge:SnapshotPath", _snapshot);
            b.UseSetting("Knowledge:MinPageChars", "10");
            b.UseSetting("Llm:EmbeddingDimensions", Dimensions.ToString());
            if (withModel)
            {
                b.UseSetting("Llm:BaseUrl", "http://fake-llm.invalid/v1");
                b.UseSetting("Llm:EmbeddingModel", "fake");
            }

            b.ConfigureServices(services =>
            {
                services.RemoveAll<IEmbeddingGenerator<string, Embedding<float>>>();
                services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(_embeddings);
            });
        });

    private static async Task<IndexResult> Index(WebApplicationFactory<Program> app)
    {
        var response = await app.CreateClient().PostAsync("/admin/reindex", null);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<IndexResult>())!;
    }

    private static async Task<SearchKbResponse> Search(WebApplicationFactory<Program> app, string query)
    {
        var response = await app.CreateClient().PostAsJsonAsync("/tools/search_kb", new { query, limit = 3 });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<SearchKbResponse>())!;
    }

    private async Task<long> Scalar(string sql)
    {
        await using var connection = new NpgsqlConnection(_postgres.GetConnectionString());
        await connection.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, connection);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync());
    }

    private sealed record Page(string Url, string Title, string Markdown);

    private static List<Page> DefaultPages() =>
    [
        new("https://docs.example/keys", "Ключи и дистрибутивы", """
            # Ключи и дистрибутивы

            ## Как найти лицензионную информацию по продукту

            Откройте личный кабинет и перейдите в раздел Дистрибутивы и ключи. Там можно получить ключи активации и скачать дистрибутивы.
            """),
        new("https://store.example/delivery", "Оплата и доставка", """
            # Информация об оплате и доставке

            ## Как оплатить заказ?

            Банковский платёж, банковская карта, СБП.

            ## Виды и сроки доставки

            Электронные лицензии доставляются по электронной почте в срок от 1 до 3 рабочих дней. Коробочные версии — курьером, срок доставки зависит от региона.
            """),
        new("https://store.example/buyers", "Покупателям", """
            # Покупателям

            ## Физическим лицам

            Физическое лицо может купить лицензию в интернет-магазине и оплатить её картой. Юридические лица оплачивают по счёту.
            """),
        new("https://docs.example/password", "Восстановление пароля", """
            # Восстановление пароля

            Нажмите «Забыли пароль» на странице входа и следуйте инструкции из письма.
            """),
    ];

    private void WriteSnapshot(IEnumerable<Page> pages) =>
        KbSnapshot.Write(_snapshot, "test", pages
            .Select(p => (new SnapshotPage(p.Url, p.Title, KbSnapshot.FileNameFor(new Uri(p.Url)), DateTimeOffset.UtcNow), p.Markdown))
            .ToList());
}

/// <summary>
/// Deterministic bag-of-words embeddings: every word is cut to a 5-letter "stem" and hashed into one of N dimensions.
/// Texts sharing stems get a high cosine similarity, which is enough to exercise the vector path.
/// </summary>
internal sealed partial class FakeEmbeddingGenerator(int dimensions) : IEmbeddingGenerator<string, Embedding<float>>
{
    private readonly List<string> _inputs = [];

    public int Calls { get; private set; }

    /// <summary>Simulates a slow model; the wait honours the cancellation token like a real HTTP call.</summary>
    public TimeSpan Delay { get; set; }

    public IReadOnlyList<string> Inputs => _inputs.ToList();

    public async Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(
        IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default)
    {
        if (Delay > TimeSpan.Zero)
        {
            await Task.Delay(Delay, cancellationToken);
        }

        Calls++;
        var list = values.ToList();
        lock (_inputs)
        {
            _inputs.AddRange(list);
        }

        return new GeneratedEmbeddings<Embedding<float>>(list.Select(v => new Embedding<float>(Vectorize(v))));
    }

    private float[] Vectorize(string text)
    {
        var vector = new float[dimensions];
        foreach (Match m in Word().Matches(text.ToLowerInvariant()))
        {
            var stem = m.Value.Length > 5 ? m.Value[..5] : m.Value;
            vector[(int)((uint)StableHash(stem) % (uint)dimensions)] += 1;
        }

        var norm = MathF.Sqrt(vector.Sum(x => x * x));
        if (norm == 0)
        {
            vector[0] = 1;
            return vector;
        }

        return vector.Select(x => x / norm).ToArray();
    }

    private static int StableHash(string s)
    {
        unchecked
        {
            var h = (int)2166136261;
            foreach (var c in s)
            {
                h = (h ^ c) * 16777619;
            }

            return h;
        }
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose()
    {
    }

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex Word();
}
