using System.Diagnostics;
using System.Net;
using Knowledge.Content;
using Knowledge.Snapshot;
using Microsoft.Extensions.Options;

namespace Knowledge.Crawling;

public sealed record CrawlResult(string OutputPath, int Saved, int Empty, int Failed, int SkippedByRobots, TimeSpan Elapsed);

/// <summary>
/// Breadth-first crawl of the configured seeds within their scope: honours robots.txt, waits at least 1 s between
/// requests, converts pages to markdown and writes the snapshot. Run as <c>dotnet run --project src/Knowledge -- crawl</c>.
/// </summary>
public sealed class SiteCrawler(
    IHttpClientFactory httpClientFactory,
    IOptions<CrawlerOptions> crawlerOptions,
    IOptions<KnowledgeOptions> knowledgeOptions,
    ILogger<SiteCrawler> logger)
{
    public const string HttpClientName = "crawler";

    private readonly Dictionary<string, RobotsRules> _robots = new(StringComparer.OrdinalIgnoreCase);
    private long _lastRequest;

    public async Task<CrawlResult> CrawlAsync(CancellationToken ct)
    {
        var options = crawlerOptions.Value;
        var output = KbSnapshot.ResolvePath(options.OutputPath ?? knowledgeOptions.Value.SnapshotPath);
        var delay = TimeSpan.FromMilliseconds(Math.Max(1000, options.DelayMilliseconds));
        var http = httpClientFactory.CreateClient(HttpClientName);
        var started = Stopwatch.GetTimestamp();

        var pages = new List<(SnapshotPage Page, string Markdown)>();
        var files = new HashSet<string>(StringComparer.Ordinal);
        var visited = new HashSet<Uri>();
        var failed = 0;
        var empty = 0;
        var skipped = 0;

        // Shallow seeds first, so a single page (delivery_info) is never squeezed out by the MaxPages budget.
        foreach (var seed in options.EffectiveSeeds.OrderBy(s => s.MaxDepth))
        {
            var start = new Uri(seed.Url);
            var scope = new Uri(seed.Scope ?? seed.Url);
            var queue = new Queue<(Uri Url, int Depth)>();
            queue.Enqueue((start, 0));
            visited.Add(UrlScope.Normalize(start));

            while (queue.Count > 0 && pages.Count < options.MaxPages)
            {
                ct.ThrowIfCancellationRequested();
                var (url, depth) = queue.Dequeue();

                var robots = await GetRobotsAsync(http, url, options.UserAgent, delay, ct);
                if (!robots.IsAllowed(url))
                {
                    skipped++;
                    logger.LogInformation("robots.txt disallows {Url}", url);
                    continue;
                }

                var fetched = await FetchAsync(http, url, options.UserAgent, delay, ct);
                if (fetched is null)
                {
                    failed++;
                    continue;
                }

                var (finalUrl, html) = fetched.Value;
                if (!UrlScope.IsInScope(finalUrl, scope))
                {
                    logger.LogInformation("{Url} redirected out of scope to {Final}, skipped", url, finalUrl);
                    continue;
                }

                visited.Add(UrlScope.Normalize(finalUrl));
                var page = HtmlToMarkdown.Convert(html, finalUrl);
                var pageUrl = finalUrl.GetLeftPart(UriPartial.Path);
                if (page.Markdown.Trim().Length == 0)
                {
                    // docs.softline.com renders a few pages (broken links, some API references) only in the browser:
                    // the server HTML has an empty <article>. Nothing to save, but their navigation links are followed.
                    empty++;
                    logger.LogWarning("{Url}: no content in server HTML, not saved", pageUrl);
                }
                else
                {
                    var file = UniqueFileName(KbSnapshot.FileNameFor(finalUrl), files);
                    pages.Add((new SnapshotPage(pageUrl, page.Title, file, DateTimeOffset.UtcNow), page.Markdown));
                    logger.LogInformation("Saved {Count}/{Max}: {Url} ({Chars} chars, depth {Depth})",
                        pages.Count, options.MaxPages, pageUrl, page.Markdown.Length, depth);
                }

                if (depth >= seed.MaxDepth)
                {
                    continue;
                }

                foreach (var link in page.Links)
                {
                    if (!UrlScope.LooksLikePage(link) || !UrlScope.IsInScope(link, scope))
                    {
                        continue;
                    }

                    var normalized = UrlScope.Normalize(link);
                    if (visited.Add(normalized))
                    {
                        queue.Enqueue((normalized, depth + 1));
                    }
                }
            }
        }

        if (pages.Count == 0)
        {
            throw new InvalidOperationException("Crawl fetched no pages, the snapshot is left untouched.");
        }

        KbSnapshot.Write(output, options.UserAgent, pages);
        var result = new CrawlResult(output, pages.Count, empty, failed, skipped, Stopwatch.GetElapsedTime(started));
        logger.LogInformation(
            "Crawl finished: {Saved} pages saved to {Path}, {Empty} without content, {Failed} failed, {Skipped} disallowed by robots.txt, {Elapsed}",
            result.Saved, result.OutputPath, result.Empty, result.Failed, result.SkippedByRobots, result.Elapsed);
        return result;
    }

    private async Task<RobotsRules> GetRobotsAsync(HttpClient http, Uri url, string userAgent, TimeSpan delay, CancellationToken ct)
    {
        var key = url.GetLeftPart(UriPartial.Authority);
        if (_robots.TryGetValue(key, out var cached))
        {
            return cached;
        }

        RobotsRules rules;
        try
        {
            await ThrottleAsync(delay, ct);
            using var request = Request(new Uri(key + "/robots.txt"), userAgent);
            using var response = await http.SendAsync(request, ct);
            rules = response.StatusCode switch
            {
                HttpStatusCode.OK => RobotsRules.Parse(await response.Content.ReadAsStringAsync(ct), userAgent),
                // RFC 9309: 4xx means "no robots.txt", 5xx means "assume complete disallow".
                >= HttpStatusCode.BadRequest and < HttpStatusCode.InternalServerError => RobotsRules.AllowAll,
                _ => RobotsRules.DisallowAll,
            };
            logger.LogInformation("robots.txt of {Host}: HTTP {Status}", key, (int)response.StatusCode);
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning(ex, "robots.txt of {Host} is unreachable, host skipped", key);
            rules = RobotsRules.DisallowAll;
        }

        _robots[key] = rules;
        return rules;
    }

    private async Task<(Uri FinalUrl, string Html)?> FetchAsync(HttpClient http, Uri url, string userAgent, TimeSpan delay, CancellationToken ct)
    {
        try
        {
            await ThrottleAsync(delay, ct);
            using var request = Request(url, userAgent);
            using var response = await http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("{Url}: HTTP {Status}", url, (int)response.StatusCode);
                return null;
            }

            var mediaType = response.Content.Headers.ContentType?.MediaType;
            if (mediaType is not null && !mediaType.Contains("html", StringComparison.OrdinalIgnoreCase))
            {
                logger.LogInformation("{Url}: {MediaType} is not HTML, skipped", url, mediaType);
                return null;
            }

            var html = await response.Content.ReadAsStringAsync(ct);
            return (response.RequestMessage?.RequestUri ?? url, html);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "{Url}: request failed", url);
            return null;
        }
    }

    private async Task ThrottleAsync(TimeSpan delay, CancellationToken ct)
    {
        if (_lastRequest != 0)
        {
            var wait = delay - Stopwatch.GetElapsedTime(_lastRequest);
            if (wait > TimeSpan.Zero)
            {
                await Task.Delay(wait, ct);
            }
        }

        _lastRequest = Stopwatch.GetTimestamp();
    }

    private static HttpRequestMessage Request(Uri url, string userAgent)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("User-Agent", userAgent);
        request.Headers.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml");
        request.Headers.TryAddWithoutValidation("Accept-Language", "ru-RU,ru;q=0.9");
        return request;
    }

    private static string UniqueFileName(string name, HashSet<string> taken)
    {
        var candidate = name;
        for (var i = 2; !taken.Add(candidate); i++)
        {
            candidate = $"{Path.GetFileNameWithoutExtension(name)}-{i}.md";
        }

        return candidate;
    }
}
