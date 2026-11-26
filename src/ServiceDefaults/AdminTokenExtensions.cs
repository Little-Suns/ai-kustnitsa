using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Microsoft.Extensions.Hosting;

// Service endpoints under /admin/* (feed import, reindex, learner run) require the X-Admin-Token header equal to
// Admin:Token. Without a configured token they stay open (local runs, tests) and a warning is logged at startup;
// the stand sets it (docker-compose ADMIN_TOKEN). In addition to keeping the service ports closed.
public static class AdminTokenExtensions
{
    public const string Header = "X-Admin-Token";
    public const string ConfigKey = "Admin:Token";
    private const string PathPrefix = "/admin";

    public static WebApplication UseAdminToken(this WebApplication app)
    {
        var token = app.Configuration[ConfigKey];
        if (string.IsNullOrWhiteSpace(token))
        {
            app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(AdminTokenExtensions))
                .LogWarning("{Key} is not set: {Prefix}/* endpoints are open", ConfigKey, PathPrefix);
            return app;
        }

        var expected = Encoding.UTF8.GetBytes(token.Trim());
        app.Use(async (context, next) =>
        {
            if (context.Request.Path.StartsWithSegments(PathPrefix, StringComparison.OrdinalIgnoreCase)
                && !Matches(context.Request.Headers[Header].ToString(), expected))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.WriteAsJsonAsync(new { error = $"{Header} header is required for {PathPrefix}/*" });
                return;
            }

            await next(context);
        });
        return app;
    }

    private static bool Matches(string actual, byte[] expected) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(actual.Trim()), expected);
}
