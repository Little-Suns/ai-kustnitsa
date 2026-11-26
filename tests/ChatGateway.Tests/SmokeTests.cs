using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;

namespace ChatGateway.Tests;

// Runs the service in-memory without Postgres: migrations are disabled, DB is never touched.
public sealed class SmokeTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;

    public SmokeTests(WebApplicationFactory<Program> factory)
    {
        _factory = factory.WithWebHostBuilder(b => b.UseSetting("Database:MigrateOnStartup", "false"));
    }

    [Fact]
    public async Task Root_returns_service_name()
    {
        var client = _factory.CreateClient();

        var body = await client.GetStringAsync("/");

        Assert.Contains("chat-gateway", body);
    }

    [Fact]
    public async Task Alive_returns_ok()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/alive");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
