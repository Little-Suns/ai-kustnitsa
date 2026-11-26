using ChatGateway.AgentApi;
using ChatGateway.Api;
using ChatGateway.Conversations;
using ChatGateway.Data;
using ChatGateway.Manager;
using ChatGateway.Webim;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
builder.AddServiceDb<GatewayDbContext>(GatewayDbContext.Schema);

builder.Services.AddProblemDetails();
builder.Services.AddOpenApi();
builder.Services.AddSingleton(TimeProvider.System);

// Agent: no resilience handler (a turn is not idempotent, the stream is long), the turn timeout is ours.
builder.Services.Configure<AgentOptions>(builder.Configuration.GetSection(AgentOptions.Section));
var agentHttp = builder.Services.AddHttpClient<AgentClient>(c =>
{
    c.BaseAddress = new Uri("https+http://agent");
    c.Timeout = Timeout.InfiniteTimeSpan;
});
#pragma warning disable EXTEXP0001 // experimental, but the supported way to opt out of AddStandardResilienceHandler
agentHttp.RemoveAllResilienceHandlers();
#pragma warning restore EXTEXP0001
// Plain client for the /api/deps smoke check.
builder.Services.AddHttpClient("agent", c => c.BaseAddress = new Uri("https+http://agent"));
// Catalog: quote PDFs behind /api/quotes/{id}.pdf.
builder.Services.AddHttpClient(QuoteProxyEndpoints.CatalogClient, c => c.BaseAddress = new Uri("https+http://catalog"));

// Agent journal and usage for the manager cabinet: idempotent GETs, standard resilience from service defaults.
builder.Services.AddHttpClient<AgentJournalClient>(c => c.BaseAddress = new Uri("https+http://agent"));
// Learned knowledge base articles for the cabinet («База знаний»): proxied to the knowledge service.
builder.Services.AddHttpClient<KnowledgeAdminClient>(c => c.BaseAddress = new Uri("https+http://knowledge"));

builder.Services.Configure<ManagerOptions>(builder.Configuration.GetSection(ManagerOptions.Section));
builder.Services.Configure<MetricsOptions>(builder.Configuration.GetSection(MetricsOptions.Section));
builder.Services.AddScoped<ManagerAuthFilter>();

builder.Services.AddSingleton<ConversationNotifier>();
builder.Services.AddSingleton<TurnDispatcher>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<TurnDispatcher>());
builder.Services.AddScoped<EventStore>();
builder.Services.AddScoped<TurnRunner>();
builder.Services.AddScoped<ConversationAuthFilter>();

// CORS: origins of the sites the widget is embedded into. "*" allows any origin (dev only).
var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
builder.Services.AddCors(options => options.AddDefaultPolicy(policy =>
{
    if (allowedOrigins.Contains("*"))
    {
        policy.AllowAnyOrigin();
    }
    else
    {
        policy.WithOrigins(allowedOrigins);
    }

    policy.WithMethods("GET", "POST")
        .WithHeaders("Authorization", "Content-Type", "Last-Event-ID")
        .WithExposedHeaders("Location", "Retry-After")
        .SetPreflightMaxAge(TimeSpan.FromMinutes(10));
}));

builder.AddWebim(); // optional Webim "Smart bot 2.0" adapter, docs/webim.md

builder.Services.AddGatewayRateLimiting(
    builder.Configuration.GetSection(RateLimitSettings.Section).Get<RateLimitSettings>() ?? new RateLimitSettings());

var app = builder.Build();

app.UseExceptionHandler();
app.UseCors();
app.UseRateLimiter();

app.MapDefaultEndpoints();
app.MapOpenApi();
app.MapGet("/", () => new { service = "chat-gateway" }).ExcludeFromDescription();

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
}).ExcludeFromDescription();

app.MapConversationApi();
app.MapQuoteProxy();
app.MapManagerApi();
app.MapManagerKb();

await app.MigrateDbAsync<GatewayDbContext>();
await app.MapWebimAsync();

app.Run();

public partial class Program;
