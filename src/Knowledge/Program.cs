using Knowledge.Data;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
builder.AddServiceDb<KnowledgeDbContext>(KnowledgeDbContext.Schema);
builder.AddLlm();

var app = builder.Build();

app.MapDefaultEndpoints();
app.MapGet("/", () => new { service = "knowledge" });

await app.MigrateDbAsync<KnowledgeDbContext>();

app.Run();

public partial class Program;
