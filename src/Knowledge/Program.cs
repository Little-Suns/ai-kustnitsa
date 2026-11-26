using Knowledge;
using Knowledge.Crawling;
using Knowledge.Data;
using Knowledge.Indexing;
using Knowledge.Learning;
using Knowledge.Search;
using Knowledge.Snapshot;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
builder.AddServiceDb<KnowledgeDbContext>(KnowledgeDbContext.Schema);
builder.AddLlm();

builder.Services.Configure<KnowledgeOptions>(builder.Configuration.GetSection(KnowledgeOptions.Section));
builder.Services.Configure<CrawlerOptions>(builder.Configuration.GetSection(CrawlerOptions.Section));
builder.Services.AddHttpClient(SiteCrawler.HttpClientName, (sp, http) =>
{
    var crawler = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<CrawlerOptions>>().Value;
    http.Timeout = TimeSpan.FromSeconds(Math.Max(5, crawler.TimeoutSeconds));
});
builder.Services.AddSingleton<SiteCrawler>();

// knowledge.chunks is accessed with plain SQL (dynamic vector size), through its own data source.
builder.Services.AddSingleton<ChunkStore>();
builder.Services.AddSingleton<EmbeddingSource>();
builder.Services.AddSingleton<KnowledgeIndexer>();
builder.Services.AddSingleton<KnowledgeSearch>();
builder.Services.AddHostedService<IndexOnStartup>();

// Auto-append of articles from resolved dialogs (docs/knowledge-learning.md); off without a chat model.
builder.Services.Configure<LearningOptions>(builder.Configuration.GetSection(LearningOptions.Section));
builder.Services.AddSingleton<ResolvedDialogSource>();
builder.Services.AddSingleton<LearningModel>();
builder.Services.AddSingleton<AutoArticleStore>();
builder.Services.AddSingleton<KbLearner>();
builder.Services.AddHostedService<LearningWorker>();

var app = builder.Build();
app.UseAdminToken();

// CLI: dotnet run --project src/Knowledge -- crawl  (crawls the sites into materials/kb-snapshot, no database needed)
if (args.Contains("crawl"))
{
    await app.Services.GetRequiredService<SiteCrawler>().CrawlAsync(CancellationToken.None);
    return;
}

app.MapDefaultEndpoints();
app.MapGet("/", () => new { service = "knowledge" });

// Agent tool: 3–5 knowledge base fragments with page URL. Hybrid (vector + full text, RRF) or full text only.
app.MapPost("/tools/search_kb", async (SearchKbRequest request, KnowledgeSearch search, IOptions<KnowledgeOptions> options,
    CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(request.Query))
    {
        return Results.Problem("query is required", statusCode: StatusCodes.Status400BadRequest);
    }

    var max = options.Value.SearchMaxQueryChars;
    return request.Query.Length > max
        ? Results.Problem($"query is longer than {max} characters", statusCode: StatusCodes.Status400BadRequest)
        : Results.Ok(await search.SearchAsync(request.Query, request.Limit, ct));
});

// Re-index the snapshot (idempotent: unchanged chunks keep their embeddings). Returns the counters.
app.MapPost("/admin/reindex", async (KnowledgeIndexer indexer, CancellationToken ct) =>
{
    try
    {
        return Results.Ok(await indexer.IndexAsync(ct));
    }
    catch (Exception ex) when (ex is IndexInProgressException or SnapshotIncompleteException)
    {
        return Results.Problem(ex.Message, statusCode: StatusCodes.Status409Conflict);
    }
});

// Learned articles for the manager cabinet (proxied by the gateway) and a manual learner run.
app.MapKbAdmin();

await app.MigrateDbAsync<KnowledgeDbContext>();

// CLI: dotnet run --project src/Knowledge -- index  (migrate, index the snapshot, exit)
if (args.Contains("index"))
{
    await app.Services.GetRequiredService<KnowledgeIndexer>().IndexAsync(CancellationToken.None);
    return;
}

app.Run();

public partial class Program;
