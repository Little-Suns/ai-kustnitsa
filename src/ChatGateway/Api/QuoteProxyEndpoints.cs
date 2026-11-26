namespace ChatGateway.Api;

// Quote PDFs live in catalog (internal); the gateway is the public entry point, so the attachment link
// /api/quotes/{id}.pdf from create_quote is served here. The id is a random GUID — the link is the access key.
public static class QuoteProxyEndpoints
{
    public const string CatalogClient = "catalog";

    public static IEndpointRouteBuilder MapQuoteProxy(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/quotes/{id:guid}.pdf", async (Guid id, IHttpClientFactory clients, HttpContext http, CancellationToken ct) =>
        {
            using var response = await clients.CreateClient(CatalogClient)
                .GetAsync($"/quotes/{id}.pdf", HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode)
            {
                return response.StatusCode == System.Net.HttpStatusCode.NotFound
                    ? Results.NotFound()
                    : Results.StatusCode(StatusCodes.Status502BadGateway);
            }

            if (response.Content.Headers.ContentDisposition is { } disposition)
            {
                http.Response.Headers.ContentDisposition = disposition.ToString();
            }

            http.Response.Headers.CacheControl = "private, max-age=3600";
            var bytes = await response.Content.ReadAsByteArrayAsync(ct);
            return Results.Bytes(bytes, "application/pdf");
        }).WithTags("Quotes");

        return app;
    }
}
