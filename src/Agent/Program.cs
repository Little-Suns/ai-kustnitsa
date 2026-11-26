using Agent.Data;
using Agent.Dialog;
using Agent.Turns;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
builder.AddServiceDb<AgentDbContext>(AgentDbContext.Schema);
builder.AddLlm();
builder.Services.AddHttpClient(ToolExecutor.CatalogClient, c => c.BaseAddress = new Uri("https+http://catalog"));
builder.Services.AddHttpClient(ToolExecutor.KnowledgeClient, c => c.BaseAddress = new Uri("https+http://knowledge"));
builder.Services.AddOptions<AgentOptions>().BindConfiguration(AgentOptions.SectionName);
builder.Services.AddSingleton<TicketNumbers>();
builder.Services.AddSingleton<ToolExecutor>();
builder.Services.AddSingleton<TurnRunner>();

var app = builder.Build();

app.MapDefaultEndpoints();
app.MapGet("/", () => new { service = "agent" });

// Smoke check of service discovery: calls /health of downstream services.
app.MapGet("/api/deps", async (IHttpClientFactory httpClientFactory, CancellationToken ct) =>
{
    var result = new Dictionary<string, string>();
    foreach (var dep in new[] { "catalog", "knowledge" })
    {
        try
        {
            using var response = await httpClientFactory.CreateClient(dep).GetAsync("/health", ct);
            result[dep] = ((int)response.StatusCode).ToString();
        }
        catch (Exception ex)
        {
            result[dep] = ex.GetType().Name;
        }
    }
    return result;
});

app.MapTurns(); // dialog turn: docs/agent-contract.md
app.MapJournal(); // journal and usage for the manager cabinet: docs/manager-api.md

await app.MigrateDbAsync<AgentDbContext>();

app.Run();

public partial class Program;
