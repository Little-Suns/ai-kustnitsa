using Knowledge.Content;

namespace Knowledge.Tests;

public sealed class HtmlToMarkdownTests
{
    private static readonly Uri PageUrl = new("https://docs.softline.com/ru-ru/lk/fulfillment");

    private static ConvertedPage ConvertFixture() =>
        HtmlToMarkdown.Convert(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "docs-lk-fulfillment.html")), PageUrl);

    [Fact]
    public void Saved_docs_page_title_comes_from_title_tag()
    {
        Assert.Equal("Ключи и дистрибутивы — Личный кабинет «Софтлайн Цифровой Актив»", ConvertFixture().Title);
    }

    [Fact]
    public void Saved_docs_page_keeps_article_structure()
    {
        var md = ConvertFixture().Markdown;

        Assert.StartsWith("# Ключи и дистрибутивы", md);
        Assert.Contains("## Как найти лицензионную информацию по продукту", md);
        Assert.Contains("Перейдите в раздел **Дистрибутивы и ключи**.", md);
        Assert.Contains("Откройте личный кабинет (https://lk.softline.ru/)", md);
        Assert.Contains("| Ваша лицензия доставлена в личный кабинет Softline |", md); // table → GFM
    }

    [Fact]
    public void Saved_docs_page_drops_navigation_breadcrumbs_footer_and_images()
    {
        var md = ConvertFixture().Markdown;

        Assert.DoesNotContain("Восстановление пароля", md);         // sidebar navigation
        Assert.DoesNotContain("Политика конфиденциальности", md);    // footer
        Assert.DoesNotContain("По всей справке", md);                // search box
        Assert.DoesNotContain("storage/uploads", md);                // images and image links
        Assert.DoesNotContain("&nbsp;", md);
        Assert.Equal(1, md.Split('\n').Count(l => l.StartsWith("# ", StringComparison.Ordinal)));
    }

    [Fact]
    public void Relative_links_become_absolute()
    {
        var page = ConvertFixture();

        Assert.Contains("(https://docs.softline.com/ru-ru/lk/sea-about)", page.Markdown);
        Assert.Contains(new Uri("https://docs.softline.com/ru-ru/lk/renewal"), page.Links); // collected from the sidebar too
    }

    [Fact]
    public void Main_is_used_without_article_and_anchor_toc_is_removed()
    {
        var html = """
            <html><head><title>Оплата и доставка в Store.softline.ru – Лицензионное программное обеспечение и оборудование</title></head>
            <body><header>Шапка</header><nav><a href="/">Каталог</a></nav>
            <main>
              <ul><li><a href="#q1">Как оформить заказ?</a></li><li><a href="#q2">Сроки доставки</a></li></ul>
              <h2 id="q2">Виды и сроки доставки</h2><p>Электронные ключи&nbsp;— в течение 1 рабочего дня.</p>
            </main>
            <footer>Подвал</footer></body></html>
            """;

        var page = HtmlToMarkdown.Convert(html, new Uri("https://store.softline.ru/delivery_info/"));

        Assert.Equal("Оплата и доставка в Store.softline.ru", page.Title);
        Assert.Equal("## Виды и сроки доставки\n\nЭлектронные ключи — в течение 1 рабочего дня.\n", page.Markdown);
    }
}
