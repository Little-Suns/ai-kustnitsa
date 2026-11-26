var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
builder.Services.AddHttpClient("agent", c => c.BaseAddress = new Uri("https+http://agent"));

var app = builder.Build();

app.MapDefaultEndpoints();
app.MapGet("/", () => new { service = "chat-gateway" });

// Smoke check of service discovery: calls /health of downstream services.
app.MapGet("/api/deps", async (IHttpClientFactory httpClientFactory, CancellationToken ct) =>
{
    var result = new Dictionary<string, string>();
    foreach (var dep in new[] { "agent" })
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

app.Run();

public partial class Program;
