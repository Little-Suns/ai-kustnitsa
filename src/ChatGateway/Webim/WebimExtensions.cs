using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ChatGateway.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ChatGateway.Webim;

// Optional Webim "Smart bot 2.0" adapter (docs/webim.md): builder.AddWebim() + await app.MapWebimAsync().
public static class WebimExtensions
{
    public const string WebhookPath = "/webim/bot";

    public static IHostApplicationBuilder AddWebim(this IHostApplicationBuilder builder)
    {
        var section = builder.Configuration.GetSection(WebimOptions.Section);
        builder.Services.Configure<WebimOptions>(section);

        builder.Services.AddDbContext<WebimDbContext>(o => o.UseNpgsql(
            builder.Configuration.GetConnectionString(DatabaseExtensions.ConnectionName),
            npgsql =>
            {
                npgsql.MigrationsHistoryTable(WebimDbContext.MigrationsHistoryTable, GatewayDbContext.Schema);
                npgsql.EnableRetryOnFailure();
            }));

        // Own retries in WebimClient (only transient failures, business errors come as 200 {"error"}).
        var baseUrl = section.GetValue<string>(nameof(WebimOptions.BaseUrl));
        var http = builder.Services.AddHttpClient<WebimClient>(c =>
        {
            if (Uri.TryCreate(baseUrl?.TrimEnd('/') + "/", UriKind.Absolute, out var uri))
            {
                c.BaseAddress = uri;
            }

            c.Timeout = TimeSpan.FromSeconds(15);
        });
#pragma warning disable EXTEXP0001
        http.RemoveAllResilienceHandlers();
#pragma warning restore EXTEXP0001

        builder.Services.AddSingleton<WebimRelay>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<WebimRelay>());
        builder.Services.AddScoped<WebimWebhookHandler>();
        return builder;
    }

    public static async Task MapWebimAsync(this WebApplication app)
    {
        await app.MigrateDbAsync<WebimDbContext>();

        // Webim → bot. The URL in the Webim bot settings: https://{gateway}/webim/bot/{Webim:WebhookSecret}.
        app.MapPost(WebhookPath + "/{secret?}", HandleWebhook)
            .WithTags("Webim")
            .WithSummary("Webim Smart bot 2.0 webhook")
            .WithDescription("Events new_chat and new_message from Webim. Answers 200 {\"result\":\"ok\"} at once; "
                + "the agent's answer is sent later via the Webim bot API (send_message, redirect_chat, close_chat).");
    }

    private static async Task<IResult> HandleWebhook(
        string? secret, HttpRequest request, WebimWebhookHandler handler, IOptions<WebimOptions> options,
        ILoggerFactory loggers, CancellationToken ct)
    {
        var settings = options.Value;
        if (!settings.Enabled)
        {
            return Results.Json(new { error = "webim-disabled" }, statusCode: StatusCodes.Status404NotFound);
        }

        if (!SecretMatches(secret, settings.WebhookSecret))
        {
            return Results.Json(new { error = "forbidden" }, statusCode: StatusCodes.Status403Forbidden);
        }

        WebimWebhook? hook;
        try
        {
            hook = await JsonSerializer.DeserializeAsync<WebimWebhook>(request.Body, WebimJson.Options, ct);
        }
        catch (JsonException ex)
        {
            loggers.CreateLogger(typeof(WebimExtensions)).LogWarning(ex, "Webim webhook: invalid JSON");
            hook = null;
        }

        if (hook?.Event is null || !await handler.HandleAsync(hook, ct))
        {
            return Results.Json(new { error = "incorrect-request" }, statusCode: StatusCodes.Status400BadRequest);
        }

        // Webim treats anything but 200 {"result":"ok"} as a failure and moves the chat to the general queue.
        return Results.Json(new { result = "ok" });
    }

    private static bool SecretMatches(string? actual, string expected) =>
        string.IsNullOrEmpty(expected)
            ? string.IsNullOrEmpty(actual)
            : CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(actual ?? ""), Encoding.UTF8.GetBytes(expected));
}
