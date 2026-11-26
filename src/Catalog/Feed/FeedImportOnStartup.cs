using Microsoft.Extensions.Options;

namespace Catalog.Feed;

// Imports the feed in the background when catalog.offers is empty (fresh database).
// Failures are logged, not fatal: the service stays up and the import can be retried via POST /admin/import-feed.
public sealed class FeedImportOnStartup(FeedImporter importer, IOptions<FeedOptions> options, ILogger<FeedImportOnStartup> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.ImportOnStartup)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(options.Value.Path))
        {
            logger.LogInformation("Feed:Path is not set, startup feed import skipped");
            return;
        }

        try
        {
            if (await importer.HasOffersAsync(stoppingToken))
            {
                logger.LogInformation("Catalog already has offers, startup feed import skipped");
                return;
            }

            await importer.ImportAsync(stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (FeedImportInProgressException)
        {
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Startup feed import failed");
        }
    }
}
