using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace ChatGateway.Tests;

// The public stand runs in Production: developer endpoints are hidden, the manager cookie is Secure.
// No Postgres: migrations are disabled and these endpoints never touch the DB.
public sealed class PublicStandHostingTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    private HttpClient CreateClient(string environment, params (string Key, string Value)[] settings) =>
        factory.WithWebHostBuilder(b =>
        {
            b.UseEnvironment(environment);
            b.UseSetting("Database:MigrateOnStartup", "false");
            b.UseSetting("Manager:Password", "stand-pass");
            foreach (var (key, value) in settings)
            {
                b.UseSetting(key, value);
            }
        }).CreateClient();

    [Theory]
    [InlineData("/openapi/v1.json")]
    [InlineData("/api/deps")]
    public async Task Developer_endpoints_are_hidden_in_production(string path)
    {
        var response = await CreateClient("Production").GetAsync(path);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Openapi_is_served_in_development()
    {
        var response = await CreateClient("Development").GetAsync("/openapi/v1.json");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData("Production", null, true)]
    [InlineData("Production", "", true)] // compose passes MANAGER_SECURE_COOKIE unset as an empty string
    [InlineData("Development", null, false)]
    [InlineData("Production", "false", false)]
    public async Task Session_cookie_is_secure_outside_development(string environment, string? secureCookie, bool secure)
    {
        var settings = secureCookie is null ? [] : new[] { ("Manager:SecureCookie", secureCookie) };
        var client = CreateClient(environment, settings);

        var login = await client.PostAsJsonAsync("/api/manager/login", new { login = "manager", password = "stand-pass" });

        login.EnsureSuccessStatusCode();
        var cookie = Assert.Single(login.Headers.GetValues("Set-Cookie"), c => c.StartsWith("manager_session=", StringComparison.Ordinal));
        Assert.Equal(secure, cookie.Contains("secure", StringComparison.OrdinalIgnoreCase));
    }
}
