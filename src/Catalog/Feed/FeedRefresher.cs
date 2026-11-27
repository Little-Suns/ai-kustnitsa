using System.Diagnostics;
using System.Net;
using Microsoft.Extensions.Options;

namespace Catalog.Feed;

// Periodic refresh of the catalog from the live feed (Feed:Url, store.softline.ru publishes it several times a day):
// download to a temp file, then the regular transactional import. Any failure — download, broken gzip/XML, a feed with
// fewer than MinOfferShare of the current offers — rolls back and keeps the current catalog (the snapshot at Feed:Path
// stays the startup fallback). Card embeddings follow by themselves: GroupEmbeddingIndexer re-embeds changed cards.
public sealed class FeedRefresher(FeedImporter importer, IOptions<FeedOptions> options, ILogger<FeedRefresher> logger)
    : BackgroundService
{
    public const double MinOfferShare = 0.9;

    // After the startup snapshot import has taken the importer (it starts at once on an empty database).
    private static readonly TimeSpan StartupDelay = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan BusyRetryDelay = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(5);

    // Own client, not IHttpClientFactory: the default resilience handler's 30 s total timeout and retries are made for
    // API calls, not for a once-a-day download of ~6 MB. No automatic decompression: store.softline.ru serves the .gz
    // file with Content-Encoding: gzip, the bytes are kept as is and sniffed below.
    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromHours(1),
        AutomaticDecompression = DecompressionMethods.None,
    })
    {
        Timeout = Timeout.InfiniteTimeSpan,
    };

    public async Task<FeedImportResult> RefreshAsync(CancellationToken ct)
    {
        var url = options.Value.Url;
        if (string.IsNullOrWhiteSpace(url))
        {
            throw new FeedNotAvailableException($"{FeedOptions.Section}:Url is not configured");
        }

        if (importer.IsRunning)
        {
            throw new FeedImportInProgressException();
        }

        var download = Path.Combine(Path.GetTempPath(), $"feed-{Guid.NewGuid():N}");
        var file = download;
        try
        {
            var sw = Stopwatch.StartNew();
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                timeout.CancelAfter(DownloadTimeout);
                using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                response.EnsureSuccessStatusCode();
                await using var target = File.Create(download);
                await response.Content.CopyToAsync(target, timeout.Token);
            }

            // YmlFeedReader picks gzip by the file extension.
            file = download + (await IsGzipAsync(download, ct) ? ".xml.gz" : ".xml");
            File.Move(download, file);

            logger.LogInformation("Feed downloaded from {Url} in {Elapsed:F1}s: {Bytes} bytes",
                url, sw.Elapsed.TotalSeconds, new FileInfo(file).Length);
            return await importer.ImportAsync(file, MinOfferShare, ct);
        }
        finally
        {
            File.Delete(download);
            File.Delete(file);
        }
    }

    private static async Task<bool> IsGzipAsync(string path, CancellationToken ct)
    {
        var magic = new byte[2];
        await using var f = File.OpenRead(path);
        return await f.ReadAtLeastAsync(magic, 2, throwOnEndOfStream: false, ct) == 2 && magic[0] == 0x1f && magic[1] == 0x8b;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var o = options.Value;
        if (string.IsNullOrWhiteSpace(o.Url) || o.RefreshHours <= 0)
        {
            logger.LogInformation("Scheduled feed refresh is off (Feed:Url empty or Feed:RefreshHours <= 0)");
            return;
        }

        var period = TimeSpan.FromHours(o.RefreshHours);
        logger.LogInformation("Feed refresh from {Url} every {Hours} h, first in {Delay}", o.Url, o.RefreshHours, StartupDelay);
        var delay = StartupDelay;
        while (true)
        {
            try
            {
                await Task.Delay(delay, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            delay = period;
            try
            {
                await RefreshAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (FeedImportInProgressException)
            {
                delay = BusyRetryDelay;
                logger.LogInformation("Feed import is running, refresh retried in {Delay}", delay);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Feed refresh from {Url} failed, current catalog kept; next attempt in {Delay}", o.Url, delay);
            }
        }
    }
}
