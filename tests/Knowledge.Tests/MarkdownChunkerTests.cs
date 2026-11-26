using Knowledge.Indexing;

namespace Knowledge.Tests;

public sealed class MarkdownChunkerTests
{
    private static readonly ChunkingOptions Small = new(MinTokens: 50, MaxTokens: 100, OverlapTokens: 20);

    [Fact]
    public void Heading_path_follows_heading_levels()
    {
        var md = """
            # Доставка

            Вступление.

            ## Сроки

            Электронные ключи — в течение дня.

            ### Регионы

            Транспортной компанией.

            ## Оплата

            Картой или по счёту.
            """;

        var chunks = MarkdownChunker.Split(md, new ChunkingOptions(MinTokens: 1, MaxTokens: 100, OverlapTokens: 0));

        Assert.Equal(
            ["Доставка", "Доставка > Сроки", "Доставка > Сроки > Регионы", "Доставка > Оплата"],
            chunks.Select(c => c.HeadingPath));
        Assert.Equal([0, 1, 2, 3], chunks.Select(c => c.Ordinal));
        Assert.Equal("Транспортной компанией.", chunks[2].Text);
    }

    [Fact]
    public void Long_section_is_split_within_max_tokens_with_overlap()
    {
        var paragraphs = Enumerable.Range(1, 12).Select(i => $"Абзац номер {i}: " + string.Concat(Enumerable.Repeat("слово ", 6)).Trim());
        var md = "## Длинный раздел\n\n" + string.Join("\n\n", paragraphs);

        var chunks = MarkdownChunker.Split(md, Small);

        Assert.True(chunks.Count > 1);
        Assert.All(chunks, c => Assert.True(MarkdownChunker.EstimateTokens(c.Text) <= Small.MaxTokens, c.Text));
        Assert.All(chunks, c => Assert.Equal("Длинный раздел", c.HeadingPath));
        for (var i = 1; i < chunks.Count; i++)
        {
            var lastOfPrevious = chunks[i - 1].Text.Split("\n\n")[^1];
            Assert.StartsWith(lastOfPrevious, chunks[i].Text);
        }

        // Every paragraph survives the split.
        Assert.All(paragraphs, p => Assert.Contains(chunks, c => c.Text.Contains(p)));
    }

    [Fact]
    public void Oversized_paragraph_is_cut_by_sentences()
    {
        var sentence = "Это одно довольно длинное предложение про лицензии и ключи. ";
        var md = "# Раздел\n\n" + string.Concat(Enumerable.Repeat(sentence, 30));

        var chunks = MarkdownChunker.Split(md, Small);

        Assert.True(chunks.Count > 2);
        Assert.All(chunks, c => Assert.True(MarkdownChunker.EstimateTokens(c.Text) <= Small.MaxTokens));
    }

    [Fact]
    public void Short_neighbouring_sections_are_merged_up_to_min_tokens()
    {
        var md = """
            ## Первый

            Коротко.

            ## Второй

            Тоже коротко.

            ## Третий

            И ещё.
            """;

        var chunks = MarkdownChunker.Split(md, Small);

        var chunk = Assert.Single(chunks);
        Assert.Equal("", chunk.HeadingPath); // no common parent heading
        Assert.Contains("**Второй**", chunk.Text);
        Assert.Contains("И ещё.", chunk.Text);
    }

    [Fact]
    public void Merged_sections_get_their_common_parent_as_heading_path()
    {
        var md = "# Доставка\n\n## Оплата\n\nКартой.\n\n## Сроки\n\nОдин день.";

        var chunk = Assert.Single(MarkdownChunker.Split(md, Small));

        Assert.Equal("Доставка", chunk.HeadingPath);
        Assert.Equal("**Оплата**\n\nКартой.\n\n**Сроки**\n\nОдин день.", chunk.Text);
    }

    [Fact]
    public void Headings_inside_code_fences_are_text()
    {
        var md = "## Настройка\n\n```\n# not a heading\n```\n\nКонец.";

        var chunks = MarkdownChunker.Split(md, Small);

        var chunk = Assert.Single(chunks);
        Assert.Equal("Настройка", chunk.HeadingPath);
        Assert.Contains("# not a heading", chunk.Text);
    }

    [Fact]
    public void Bold_markers_are_removed_from_heading_path()
    {
        var chunks = MarkdownChunker.Split("### **Как оформить заказ?**\n\nТекст.", Small);

        Assert.Equal("Как оформить заказ?", Assert.Single(chunks).HeadingPath);
    }
}
