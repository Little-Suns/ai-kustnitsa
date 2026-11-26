using Catalog.Data;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
builder.AddServiceDb<CatalogDbContext>(CatalogDbContext.Schema);

var app = builder.Build();

app.MapDefaultEndpoints();
app.MapGet("/", () => new { service = "catalog" });

await app.MigrateDbAsync<CatalogDbContext>();

app.Run();

public partial class Program;
