using Catalog.Search;

namespace Microsoft.Extensions.Hosting;

public static class ProductSearchEndpoints
{
    public static IHostApplicationBuilder AddProductSearch(this IHostApplicationBuilder builder)
    {
        builder.Services.Configure<ProductSearchOptions>(builder.Configuration.GetSection(ProductSearchOptions.Section));
        builder.Services.AddSingleton<SearchDataSource>();
        builder.Services.AddSingleton<GroupEmbeddingIndex>();
        builder.Services.AddSingleton<ProductSearchService>();
        builder.Services.AddHostedService<GroupEmbeddingIndexer>();
        return builder;
    }

    public static IEndpointRouteBuilder MapProductSearch(this IEndpointRouteBuilder app)
    {
        // Agent tool (TZ «Инструменты агента»): up to 5 cards, compact JSON for the model's context.
        app.MapPost("/tools/search_products", async (SearchProductsRequest request, ProductSearchService search, CancellationToken ct) =>
        {
            SearchQuery query;
            try
            {
                query = SearchQuery.From(request);
            }
            catch (SearchValidationException ex)
            {
                return Results.Problem(ex.Message, statusCode: StatusCodes.Status400BadRequest);
            }

            return Results.Json(await search.SearchAsync(query, ct), SearchJson.Options);
        });

        // Embed changed cards now (the background indexer does the same every Search:IndexIntervalSeconds).
        app.MapPost("/admin/index-embeddings", async (GroupEmbeddingIndex index, CancellationToken ct) =>
            Results.Ok(await index.IndexAsync(ct)));

        return app;
    }
}
