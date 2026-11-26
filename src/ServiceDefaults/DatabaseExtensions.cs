using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Microsoft.Extensions.Hosting;

// One PostgreSQL database (with pgvector) shared by all services, one schema per service.
// The connection string is always "ConnectionStrings:db": Aspire injects it via WithReference,
// docker compose passes it as ConnectionStrings__db.
public static class DatabaseExtensions
{
    public const string ConnectionName = "db";
    public const string MigrateOnStartupKey = "Database:MigrateOnStartup";

    public static IHostApplicationBuilder AddServiceDb<TContext>(this IHostApplicationBuilder builder, string schema)
        where TContext : DbContext
    {
        var connectionString = builder.Configuration.GetConnectionString(ConnectionName);

        builder.Services.AddDbContext<TContext>(options => options.UseNpgsql(connectionString, npgsql =>
        {
            npgsql.MigrationsHistoryTable("__EFMigrationsHistory", schema);
            npgsql.UseVector();
            npgsql.EnableRetryOnFailure();
        }));

        builder.Services.AddHealthChecks().AddDbContextCheck<TContext>("db");

        return builder;
    }

    // Applies EF migrations at startup (fine for the hackathon stand). Retries because
    // Postgres may still be starting and services migrate concurrently (CREATE EXTENSION race).
    public static async Task MigrateDbAsync<TContext>(this WebApplication app, CancellationToken ct = default)
        where TContext : DbContext
    {
        if (!app.Configuration.GetValue(MigrateOnStartupKey, true))
        {
            return;
        }

        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("DbMigration");
        const int maxAttempts = 10;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var scope = app.Services.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<TContext>();
                await db.Database.MigrateAsync(ct);
                logger.LogInformation("Migrations for {Context} applied", typeof(TContext).Name);
                return;
            }
            catch (Exception ex) when (attempt < maxAttempts)
            {
                logger.LogWarning(ex, "Migration attempt {Attempt}/{Max} for {Context} failed, retrying",
                    attempt, maxAttempts, typeof(TContext).Name);
                await Task.Delay(TimeSpan.FromSeconds(3), ct);
            }
        }
    }
}
