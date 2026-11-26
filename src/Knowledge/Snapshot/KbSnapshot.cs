using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Knowledge.Snapshot;

/// <summary>One crawled page in <c>index.json</c>; the markdown lives in <c>pages/{File}</c>.</summary>
public sealed record SnapshotPage(string Url, string Title, string File, DateTimeOffset FetchedAt);

/// <summary>Contents of <c>index.json</c>.</summary>
public sealed record SnapshotIndex(DateTimeOffset GeneratedAt, string UserAgent, IReadOnlyList<SnapshotPage> Pages);

/// <summary>Too many pages of <c>index.json</c> have no markdown file: the snapshot is not synced.</summary>
public sealed class SnapshotIncompleteException(string message) : Exception(message);

/// <summary>A page loaded from the snapshot together with its markdown.</summary>
public sealed record SnapshotDocument(string Url, string Title, string Markdown);

/// <summary>
/// The crawl snapshot committed to the repo (<c>materials/kb-snapshot</c>): <c>index.json</c> with url, title and
/// fetch date of every page plus one markdown file per page in <c>pages/</c>. The stand indexes it without network.
/// </summary>
public static partial class KbSnapshot
{
    public const string IndexFile = "index.json";
    public const string PagesDir = "pages";
    public const string DefaultRelativePath = "materials/kb-snapshot";

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // keep Cyrillic readable in diffs
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>
    /// Configured path, else the first <c>materials/kb-snapshot</c> found upwards from the current directory or
    /// from the application directory, else <c>materials/kb-snapshot</c> under the current directory.
    /// </summary>
    public static string ResolvePath(string? configured)
    {
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return Path.GetFullPath(configured);
        }

        foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
            {
                if (Directory.Exists(Path.Combine(dir.FullName, "materials")))
                {
                    return Path.Combine(dir.FullName, DefaultRelativePath);
                }
            }
        }

        return Path.GetFullPath(DefaultRelativePath);
    }

    public static bool Exists(string dir) => File.Exists(Path.Combine(dir, IndexFile));

    public static SnapshotIndex ReadIndex(string dir)
    {
        var json = File.ReadAllText(Path.Combine(dir, IndexFile));
        return JsonSerializer.Deserialize<SnapshotIndex>(json, Json)
            ?? throw new InvalidDataException($"{Path.Combine(dir, IndexFile)} is empty");
    }

    /// <summary>Pages listed in <c>index.json</c> and how many of them have no file in <c>pages/</c>.</summary>
    public static (int Listed, int Missing) CountMissing(string dir)
    {
        var pages = ReadIndex(dir).Pages;
        return (pages.Count, pages.Count(p => !File.Exists(Path.Combine(dir, PagesDir, p.File))));
    }

    public static IEnumerable<SnapshotDocument> ReadDocuments(string dir)
    {
        foreach (var page in ReadIndex(dir).Pages)
        {
            var path = Path.Combine(dir, PagesDir, page.File);
            if (File.Exists(path))
            {
                yield return new SnapshotDocument(page.Url, page.Title, File.ReadAllText(path));
            }
        }
    }

    /// <summary>Writes pages and index; removes markdown files of pages that are no longer in the snapshot.</summary>
    public static void Write(string dir, string userAgent, IReadOnlyList<(SnapshotPage Page, string Markdown)> pages)
    {
        var pagesDir = Path.Combine(dir, PagesDir);
        Directory.CreateDirectory(pagesDir);

        foreach (var (page, markdown) in pages)
        {
            File.WriteAllText(Path.Combine(pagesDir, page.File), markdown, new UTF8Encoding(false));
        }

        var keep = pages.Select(p => p.Page.File).ToHashSet(StringComparer.Ordinal);
        foreach (var stale in Directory.EnumerateFiles(pagesDir, "*.md").Where(f => !keep.Contains(Path.GetFileName(f))))
        {
            File.Delete(stale);
        }

        var index = new SnapshotIndex(DateTimeOffset.UtcNow, userAgent, pages.Select(p => p.Page).ToList());
        File.WriteAllText(Path.Combine(dir, IndexFile), JsonSerializer.Serialize(index, Json) + "\n", new UTF8Encoding(false));
    }

    /// <summary>File name of a page: host and path with every non [a-z0-9-] run replaced by "_".</summary>
    public static string FileNameFor(Uri url)
    {
        var raw = (url.Host + url.AbsolutePath).ToLowerInvariant();
        var name = NotSafe().Replace(raw, "_").Trim('_');
        if (name.Length > 150)
        {
            name = name[..150];
        }

        return name + ".md";
    }

    [GeneratedRegex("[^a-z0-9\\-.]+")]
    private static partial Regex NotSafe();
}
