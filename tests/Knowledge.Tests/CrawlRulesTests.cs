using Knowledge.Crawling;
using Knowledge.Search;
using Knowledge.Snapshot;

namespace Knowledge.Tests;

public sealed class CrawlRulesTests
{
    private const string Agent = "AiKustnitsa/0.1 (hackathon prototype)";

    // Excerpt of https://store.softline.ru/robots.txt (2026-11-26).
    private const string StoreRobots = """
        User-agent: *
        Disallow: /order/
        Disallow: /login$
        Disallow: /index.php?
        Disallow: /basket*
        Disallow: /oplata-i-dostavka/

        User-agent: Yandex
        Disallow: /*?select_delivery=*
        """;

    [Theory]
    [InlineData("https://store.softline.ru/delivery_info/", true)]
    [InlineData("https://store.softline.ru/order/123", false)]
    [InlineData("https://store.softline.ru/login", false)]
    [InlineData("https://store.softline.ru/login/help", true)]
    [InlineData("https://store.softline.ru/basket-items", false)]
    [InlineData("https://store.softline.ru/index.php?x=1", false)]
    [InlineData("https://store.softline.ru/delivery_info/?select_delivery=1", true)] // Yandex-only rule
    public void Robots_rules_of_the_star_group_apply(string url, bool allowed)
    {
        var rules = RobotsRules.Parse(StoreRobots, Agent);

        Assert.Equal(allowed, rules.IsAllowed(new Uri(url)));
    }

    [Fact]
    public void Own_group_overrides_star_and_longest_allow_wins()
    {
        var rules = RobotsRules.Parse("""
            User-agent: *
            Disallow: /

            User-agent: aikustnitsa
            Disallow: /private
            Allow: /private/public
            """, Agent);

        Assert.True(rules.IsAllowed(new Uri("https://x.ru/docs")));
        Assert.False(rules.IsAllowed(new Uri("https://x.ru/private/a")));
        Assert.True(rules.IsAllowed(new Uri("https://x.ru/private/public/a")));
    }

    [Theory]
    [InlineData("https://docs.softline.com/ru-ru/lk/fulfillment", true)]
    [InlineData("https://docs.softline.com/ru-ru", true)]
    [InlineData("https://docs.softline.com/ru-ru/", true)]
    [InlineData("https://docs.softline.com/ru-ruX", false)]
    [InlineData("https://docs.softline.com/en-us/lk", false)]
    [InlineData("https://softline.ru/ru-ru/lk", false)]
    public void Scope_is_host_and_path_prefix(string url, bool inScope)
    {
        Assert.Equal(inScope, UrlScope.IsInScope(new Uri(url), new Uri("https://docs.softline.com/ru-ru")));
    }

    [Fact]
    public void Normalize_drops_query_fragment_and_trailing_slash()
    {
        Assert.Equal(
            new Uri("https://docs.softline.com/ru-ru/lk"),
            UrlScope.Normalize(new Uri("https://DOCS.softline.com/ru-ru/lk/?a=1#top")));
    }

    [Fact]
    public void Snapshot_file_name_is_safe()
    {
        Assert.Equal("store.softline.ru_delivery_info.md", KbSnapshot.FileNameFor(new Uri("https://store.softline.ru/delivery_info/")));
    }

    [Theory]
    [InlineData("Можно ли купить физлицу?", "можно | ли | купить | приобретать | физлицу | (физическое <-> лицо)")]
    [InlineData("Счёт на ИП", "счет | на | ип | (индивидуальный <-> предприниматель)")]
    [InlineData("  ", null)]
    [InlineData("Windows 11 & 'pro'", "windows | 11 | pro")]
    public void Full_text_query_joins_words_with_or(string query, string? expected)
    {
        Assert.Equal(expected, KnowledgeSearch.OrQuery(query));
    }
}
