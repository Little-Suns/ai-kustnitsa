namespace Knowledge.Crawling;

/// <summary>Configuration section <c>Crawler</c>.</summary>
public sealed class CrawlerOptions
{
    public const string Section = "Crawler";

    /// <summary>
    /// Honest User-Agent without personal data. store.softline.ru answers 403 to agents containing "Bot",
    /// so the token is "AiKustnitsa" and the comment says what it is.
    /// </summary>
    public string UserAgent { get; set; } = "AiKustnitsa/0.1 (hackathon prototype)";

    /// <summary>Pause between any two requests of a crawl; values below 1000 are raised to 1000.</summary>
    public int DelayMilliseconds { get; set; } = 1000;

    /// <summary>Upper bound of saved pages over all seeds.</summary>
    public int MaxPages { get; set; } = 500;

    /// <summary>Timeout of one request.</summary>
    public int TimeoutSeconds { get; set; } = 30;

    /// <summary>Output directory; when empty, <c>materials/kb-snapshot</c> of the repository (see <see cref="KnowledgeOptions.SnapshotPath"/>).</summary>
    public string? OutputPath { get; set; }

    /// <summary>Start pages. Replacing the list in configuration replaces both defaults.</summary>
    public List<CrawlSeed> Seeds { get; set; } = [];

    public static IReadOnlyList<CrawlSeed> DefaultSeeds { get; } =
    [
        new() { Url = "https://docs.softline.com/ru-ru", MaxDepth = 6 },
        new() { Url = "https://store.softline.ru/delivery_info/", MaxDepth = 0 },
    ];

    public IReadOnlyList<CrawlSeed> EffectiveSeeds => Seeds.Count > 0 ? Seeds : DefaultSeeds;
}

public sealed class CrawlSeed
{
    /// <summary>Start page.</summary>
    public string Url { get; set; } = "";

    /// <summary>Only links under this URL prefix are followed; defaults to <see cref="Url"/>.</summary>
    public string? Scope { get; set; }

    /// <summary>Link depth from the start page; 0 = only the start page.</summary>
    public int MaxDepth { get; set; }
}
