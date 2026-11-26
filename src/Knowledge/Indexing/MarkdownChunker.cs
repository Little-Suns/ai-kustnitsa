using System.Text.RegularExpressions;

namespace Knowledge.Indexing;

/// <summary>A fragment of a page: heading path ("H1 > H2 > H3") and markdown text.</summary>
public sealed record Chunk(int Ordinal, string HeadingPath, string Text);

public sealed record ChunkingOptions(int MinTokens = 500, int MaxTokens = 800, int OverlapTokens = 100);

/// <summary>
/// Splits a markdown page by headings. A section longer than <see cref="ChunkingOptions.MaxTokens"/> is cut by
/// paragraphs (then by sentences/words) with an overlap of about <see cref="ChunkingOptions.OverlapTokens"/>;
/// neighbouring short sections are merged while the result stays below <see cref="ChunkingOptions.MinTokens"/>.
/// </summary>
public static partial class MarkdownChunker
{
    public const string PathSeparator = " > ";

    /// <summary>
    /// Rough token count without a tokenizer: ~3 characters per token for Russian text in modern BPE vocabularies.
    /// Only the order of magnitude matters for chunk sizes.
    /// </summary>
    public static int EstimateTokens(string text) => (text.Length + 2) / 3;

    public static IReadOnlyList<Chunk> Split(string markdown, ChunkingOptions options)
    {
        var sections = ParseSections(markdown);
        var pieces = new List<Piece>();
        foreach (var section in sections)
        {
            var paragraphs = SplitLongParagraphs(section.Paragraphs, options.MaxTokens);
            var windows = Windows(paragraphs, options);
            pieces.AddRange(windows.Select(w => new Piece(section.Path, section.Heading, w, windows.Count == 1)));
        }

        var merged = Merge(pieces, options);
        return merged.Select((m, i) => new Chunk(i, m.Path, m.Text)).ToList();
    }

    private sealed record Section(string Path, string? Heading, List<string> Paragraphs);

    private sealed record Piece(string Path, string? Heading, string Text, bool WholeSection);

    private static List<Section> ParseSections(string markdown)
    {
        var sections = new List<Section>();
        var stack = new List<(int Level, string Title)>();
        var current = new Section("", null, []);
        var paragraph = new List<string>();
        var inFence = false;

        void FlushParagraph()
        {
            var text = string.Join('\n', paragraph).Trim();
            if (text.Length > 0)
            {
                current.Paragraphs.Add(text);
            }

            paragraph.Clear();
        }

        foreach (var line in markdown.Replace("\r\n", "\n").Split('\n'))
        {
            if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
            {
                inFence = !inFence;
                paragraph.Add(line);
                continue;
            }

            var heading = inFence ? null : HeadingLine().Match(line);
            if (heading is { Success: true })
            {
                FlushParagraph();
                if (current.Paragraphs.Count > 0)
                {
                    sections.Add(current);
                }

                var level = heading.Groups[1].Value.Length;
                var title = heading.Groups[2].Value.Replace("**", "").Trim().Trim('#').Trim();
                stack.RemoveAll(h => h.Level >= level);
                stack.Add((level, title));
                current = new Section(string.Join(PathSeparator, stack.Select(h => h.Title)), title, []);
                continue;
            }

            if (!inFence && line.Trim().Length == 0)
            {
                FlushParagraph();
                continue;
            }

            paragraph.Add(line);
        }

        FlushParagraph();
        if (current.Paragraphs.Count > 0)
        {
            sections.Add(current);
        }

        return sections;
    }

    // A single paragraph above the limit (a long list or table) is cut by lines, then by sentences, then by words.
    private static List<string> SplitLongParagraphs(List<string> paragraphs, int maxTokens)
    {
        var result = new List<string>();
        foreach (var p in paragraphs)
        {
            if (EstimateTokens(p) <= maxTokens)
            {
                result.Add(p);
                continue;
            }

            foreach (var unit in Pack(p.Split('\n'), "\n", maxTokens))
            {
                if (EstimateTokens(unit) <= maxTokens)
                {
                    result.Add(unit);
                    continue;
                }

                foreach (var sentencePack in Pack(SentenceEnd().Split(unit), " ", maxTokens))
                {
                    if (EstimateTokens(sentencePack) <= maxTokens)
                    {
                        result.Add(sentencePack);
                    }
                    else
                    {
                        result.AddRange(Pack(sentencePack.Split(' '), " ", maxTokens));
                    }
                }
            }
        }

        return result;
    }

    // Greedy packing of parts into strings of at most maxTokens (a single oversized part is returned as is).
    private static IEnumerable<string> Pack(IEnumerable<string> parts, string separator, int maxTokens)
    {
        var buffer = new List<string>();
        var size = 0;
        foreach (var part in parts.Where(p => p.Length > 0))
        {
            var partSize = EstimateTokens(part + separator);
            if (buffer.Count > 0 && size + partSize > maxTokens)
            {
                yield return string.Join(separator, buffer);
                buffer.Clear();
                size = 0;
            }

            buffer.Add(part);
            size += partSize;
        }

        if (buffer.Count > 0)
        {
            yield return string.Join(separator, buffer);
        }
    }

    // Packs paragraphs into windows of at most MaxTokens; each next window starts with the tail of the previous one.
    private static List<string> Windows(List<string> paragraphs, ChunkingOptions options)
    {
        var windows = new List<string>();
        var current = new List<string>();
        var size = 0;
        var hasNew = false;

        foreach (var p in paragraphs)
        {
            var tokens = EstimateTokens(p);
            if (hasNew && size + tokens > options.MaxTokens)
            {
                windows.Add(string.Join("\n\n", current));
                current = Overlap(current, options.OverlapTokens, options.MaxTokens - tokens);
                size = current.Sum(EstimateTokens);
                hasNew = false;
            }

            current.Add(p);
            size += tokens;
            hasNew = true;
        }

        if (hasNew)
        {
            windows.Add(string.Join("\n\n", current));
        }

        return windows;
    }

    private static List<string> Overlap(List<string> previous, int overlapTokens, int room)
    {
        var budget = Math.Min(overlapTokens, room);
        if (budget <= 0 || previous.Count == 0)
        {
            return [];
        }

        var tail = new List<string>();
        var size = 0;
        for (var i = previous.Count - 1; i >= 0; i--)
        {
            var tokens = EstimateTokens(previous[i]);
            if (size + tokens > budget)
            {
                break;
            }

            tail.Insert(0, previous[i]);
            size += tokens;
        }

        if (tail.Count > 0)
        {
            return tail;
        }

        // The last paragraph alone exceeds the budget: repeat its last words.
        var words = previous[^1].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var taken = new List<string>();
        for (var i = words.Length - 1; i >= 0 && EstimateTokens(string.Join(' ', taken.Prepend(words[i]))) <= budget; i--)
        {
            taken.Insert(0, words[i]);
        }

        return taken.Count > 0 ? ["…" + string.Join(' ', taken)] : [];
    }

    // Glues consecutive whole short sections while the chunk is below MinTokens and stays within MaxTokens.
    // A merged chunk gets the common parent of the sections as its heading path; their own headings go into the text.
    private static List<(string Path, string Text)> Merge(List<Piece> pieces, ChunkingOptions options)
    {
        var result = new List<(string Path, string Text)>();
        var group = new List<Piece>();
        var size = 0;

        foreach (var piece in pieces)
        {
            var tokens = EstimateTokens(piece.Text) + (piece.Heading is null ? 0 : EstimateTokens(piece.Heading) + 2);
            var canMerge = group.Count > 0 && group[^1].WholeSection && piece.WholeSection
                && size < options.MinTokens && size + tokens <= options.MaxTokens;
            if (!canMerge && group.Count > 0)
            {
                result.Add(Flush(group));
                group.Clear();
                size = 0;
            }

            group.Add(piece);
            size += tokens;
        }

        if (group.Count > 0)
        {
            result.Add(Flush(group));
        }

        return result;

        static (string Path, string Text) Flush(List<Piece> group)
        {
            if (group.Count == 1)
            {
                return (group[0].Path, group[0].Text);
            }

            var common = CommonParent(group.Select(p => p.Path).ToList());
            var parts = group.Select(p =>
                p.Path != common && p.Heading is not null ? $"**{p.Heading}**\n\n{p.Text}" : p.Text);
            return (common, string.Join("\n\n", parts));
        }
    }

    private static string CommonParent(List<string> paths)
    {
        var split = paths.Select(p => p.Length == 0 ? [] : p.Split(PathSeparator)).ToList();
        var common = new List<string>();
        for (var i = 0; split.All(s => s.Length > i) && split.All(s => s[i] == split[0][i]); i++)
        {
            common.Add(split[0][i]);
        }

        return string.Join(PathSeparator, common);
    }

    [GeneratedRegex(@"^(#{1,6})\s+(.+)$")]
    private static partial Regex HeadingLine();

    [GeneratedRegex(@"(?<=[.!?…])\s+")]
    private static partial Regex SentenceEnd();
}
