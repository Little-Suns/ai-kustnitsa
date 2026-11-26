using Catalog.Data;
using Catalog.Feed;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
builder.AddServiceDb<CatalogDbContext>(CatalogDbContext.Schema);
builder.AddLlm();

builder.Services.Configure<FeedOptions>(builder.Configuration.GetSection(FeedOptions.Section));
builder.Services.AddSingleton<FeedImporter>();
builder.Services.AddHostedService<FeedImportOnStartup>();

var app = builder.Build();

app.MapDefaultEndpoints();
app.MapGet("/", () => new { service = "catalog" });

// Full reload of categories and offers from Feed:Path. Synchronous: returns the counters (~tens of seconds).
app.MapPost("/admin/import-feed", async (FeedImporter importer, CancellationToken ct) =>
{
    try
    {
        return Results.Ok(await importer.ImportAsync(ct));
    }
    catch (FeedImportInProgressException ex)
    {
        return Results.Problem(ex.Message, statusCode: StatusCodes.Status409Conflict);
    }
    catch (FeedNotAvailableException ex)
    {
        return Results.Problem(ex.Message, statusCode: StatusCodes.Status400BadRequest);
    }
});

await app.MigrateDbAsync<CatalogDbContext>();

// CLI: dotnet run --project src/Catalog -- import-feed  (migrate, import, exit)
if (args.Contains("import-feed"))
{
    await app.Services.GetRequiredService<FeedImporter>().ImportAsync(CancellationToken.None);
    return;
}

app.Run();

public partial class Program;
