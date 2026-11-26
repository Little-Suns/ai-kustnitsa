using Microsoft.Extensions.Options;

namespace Knowledge.Indexing;

/// <summary>
/// Indexes the snapshot in the background when <c>knowledge.chunks</c> is empty, or when the model is configured and
/// some chunks still have no embedding (e.g. the key was added after the first start). Failures are logged, not fatal.
/// </summary>
public sealed class IndexOnStartup(
    KnowledgeIndexer indexer,
    ChunkStore store,
    EmbeddingSource embeddings,
    IOptions<KnowledgeOptions> options,
    ILogger<IndexOnStartup> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.IndexOnStartup)
        {
            return;
        }

        try
        {
            var total = await store.CountAsync(onlyWithoutEmbedding: false, stoppingToken);
            var missing = embeddings.IsConfigured ? await store.CountAsync(onlyWithoutEmbedding: true, stoppingToken) : 0;
            if (total > 0 && missing == 0)
            {
                logger.LogInformation("knowledge.chunks has {Count} chunks, startup indexing skipped", total);
                return;
            }

            await indexer.IndexAsync(stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (IndexInProgressException)
        {
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Startup knowledge indexing failed");
        }
    }
}
