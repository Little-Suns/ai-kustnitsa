using Knowledge;
using Knowledge.Crawling;
using Knowledge.Data;
using Knowledge.Indexing;
using Knowledge.Search;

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

var app = builder.Build();

// CLI: dotnet run --project src/Knowledge -- crawl  (crawls the sites into materials/kb-snapshot, no database needed)
if (args.Contains("crawl"))
{
    await app.Services.GetRequiredService<SiteCrawler>().CrawlAsync(CancellationToken.None);
    return;
}

app.MapDefaultEndpoints();
app.MapGet("/", () => new { service = "knowledge" });

// Agent tool: 3–5 knowledge base fragments with page URL. Hybrid (vector + full text, RRF) or full text only.
app.MapPost("/tools/search_kb", async (SearchKbRequest request, KnowledgeSearch search, CancellationToken ct) =>
    string.IsNullOrWhiteSpace(request.Query)
        ? Results.Problem("query is required", statusCode: StatusCodes.Status400BadRequest)
        : Results.Ok(await search.SearchAsync(request.Query, request.Limit, ct)));

// Re-index the snapshot (idempotent: unchanged chunks keep their embeddings). Returns the counters.
app.MapPost("/admin/reindex", async (KnowledgeIndexer indexer, CancellationToken ct) =>
{
    try
    {
        return Results.Ok(await indexer.IndexAsync(ct));
    }
    catch (IndexInProgressException ex)
    {
        return Results.Problem(ex.Message, statusCode: StatusCodes.Status409Conflict);
    }
});

await app.MigrateDbAsync<KnowledgeDbContext>();

// CLI: dotnet run --project src/Knowledge -- index  (migrate, index the snapshot, exit)
if (args.Contains("index"))
{
    await app.Services.GetRequiredService<KnowledgeIndexer>().IndexAsync(CancellationToken.None);
    return;
}

app.Run();

public partial class Program;
