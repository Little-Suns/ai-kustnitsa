using Catalog.Data;
using Catalog.Feed;
using Catalog.Quotes;
using Catalog.Tools;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
builder.AddServiceDb<CatalogDbContext>(CatalogDbContext.Schema);
builder.AddLlm();
builder.AddProductSearch();

builder.Services.Configure<FeedOptions>(builder.Configuration.GetSection(FeedOptions.Section));
builder.Services.AddSingleton<FeedImporter>();
builder.Services.AddHostedService<FeedImportOnStartup>();
builder.Services.AddSingleton<FeedRefresher>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<FeedRefresher>());

builder.Services.Configure<QuoteOptions>(builder.Configuration.GetSection(QuoteOptions.Section));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<QuoteService>();

var app = builder.Build();
app.UseAdminToken();

app.MapDefaultEndpoints();
app.MapGet("/", () => new { service = "catalog" });
app.MapCatalogTools();
app.MapQuotes();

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

// Download Feed:Url and import it (what the scheduled refresh does). Any failure keeps the current catalog.
// Runs to the end even if the caller disconnects (curl Ctrl-C, proxy timeout): only shutdown cancels the import.
app.MapPost("/admin/refresh-feed", async (FeedRefresher refresher, IHostApplicationLifetime lifetime) =>
{
    var ct = lifetime.ApplicationStopping;
    try
    {
        return Results.Ok(await refresher.RefreshAsync(ct));
    }
    catch (FeedImportInProgressException ex)
    {
        return Results.Problem(ex.Message, statusCode: StatusCodes.Status409Conflict);
    }
    catch (FeedNotAvailableException ex)
    {
        return Results.Problem(ex.Message, statusCode: StatusCodes.Status400BadRequest);
    }
    catch (FeedRejectedException ex)
    {
        return Results.Problem(ex.Message, statusCode: StatusCodes.Status422UnprocessableEntity);
    }
    catch (Exception ex) when (!ct.IsCancellationRequested)
    {
        // Download, gzip or XML error: the import transaction was rolled back.
        return Results.Problem($"Feed refresh failed, current catalog kept: {ex.Message}", statusCode: StatusCodes.Status502BadGateway);
    }
});

// Rebuild catalog.product_groups from the current offers (the import does it too; this is for tuning the card builder).
app.MapPost("/admin/rebuild-groups", async (FeedImporter importer, CancellationToken ct) =>
{
    try
    {
        return Results.Ok(new { productGroups = await importer.RebuildGroupsAsync(ct) });
    }
    catch (FeedImportInProgressException ex)
    {
        return Results.Problem(ex.Message, statusCode: StatusCodes.Status409Conflict);
    }
});

app.MapProductSearch();

await app.MigrateDbAsync<CatalogDbContext>();

// CLI: dotnet run --project src/Catalog -- rebuild-groups  (migrate, rebuild cards from offers, exit)
if (args.Contains("rebuild-groups"))
{
    await app.Services.GetRequiredService<FeedImporter>().RebuildGroupsAsync(CancellationToken.None);
    return;
}

// CLI: dotnet run --project src/Catalog -- import-feed  (migrate, import, exit)
if (args.Contains("import-feed"))
{
    await app.Services.GetRequiredService<FeedImporter>().ImportAsync(CancellationToken.None);
    return;
}

app.Run();

public partial class Program;
