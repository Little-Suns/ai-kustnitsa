using System.Net;
using System.Net.Http.Headers;
using ChatGateway.Api;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace ChatGateway.Tests;

// /api/quotes/{id}.pdf passes the PDF from catalog through; no Postgres needed.
public sealed class QuoteProxyTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    private static readonly Guid Known = Guid.Parse("7d4c3f0e-2a51-4f43-9d5e-0b6f2c1a9e11");
    private static readonly byte[] Pdf = "%PDF-1.7 test"u8.ToArray();

    private sealed class FakeCatalog : HttpMessageHandler
    {
        public List<string> Paths { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Paths.Add(request.RequestUri!.AbsolutePath);
            if (request.RequestUri.AbsolutePath != $"/quotes/{Known}.pdf")
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }

            var content = new ByteArrayContent(Pdf);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
            content.Headers.ContentDisposition = new ContentDispositionHeaderValue("inline") { FileNameStar = "КП-20261126-0001.pdf" };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }

    private (HttpClient Client, FakeCatalog Catalog) Start()
    {
        var catalog = new FakeCatalog();
        var client = factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("Database:MigrateOnStartup", "false");
            b.UseSetting("services:catalog:http:0", "http://catalog.test");
            b.ConfigureTestServices(s => s.AddHttpClient(QuoteProxyEndpoints.CatalogClient).ConfigurePrimaryHttpMessageHandler(() => catalog));
        }).CreateClient();
        return (client, catalog);
    }

    [Fact]
    public async Task Pdf_is_passed_through_from_catalog()
    {
        var (client, catalog) = Start();

        var response = await client.GetAsync($"/api/quotes/{Known}.pdf");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/pdf", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("inline", response.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal(Pdf, await response.Content.ReadAsByteArrayAsync());
        Assert.Equal([$"/quotes/{Known}.pdf"], catalog.Paths);
    }

    [Fact]
    public async Task Unknown_quote_is_404()
    {
        var (client, _) = Start();

        var response = await client.GetAsync($"/api/quotes/{Guid.NewGuid()}.pdf");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
