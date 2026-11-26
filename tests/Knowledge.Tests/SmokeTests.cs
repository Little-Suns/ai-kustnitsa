using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Knowledge.Data;

namespace Knowledge.Tests;

// Runs the service in-memory without Postgres: migrations are disabled, DB is never touched.
public sealed class SmokeTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;

    public SmokeTests(WebApplicationFactory<Program> factory)
    {
        _factory = factory.WithWebHostBuilder(b => b
            .UseSetting("Database:MigrateOnStartup", "false")
            .UseSetting("Knowledge:IndexOnStartup", "false"));
    }

    [Fact]
    public async Task Root_returns_service_name()
    {
        var client = _factory.CreateClient();

        var body = await client.GetStringAsync("/");

        Assert.Contains("knowledge", body);
    }

    [Fact]
    public async Task Alive_returns_ok()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/alive");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public void DbContext_uses_own_schema()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<KnowledgeDbContext>();

        Assert.Equal("knowledge", db.Model.GetDefaultSchema());
    }

    [Fact]
    public void DbContext_has_migrations()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<KnowledgeDbContext>();

        Assert.NotEmpty(db.Database.GetMigrations());
    }
}
