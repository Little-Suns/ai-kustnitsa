namespace Knowledge.Crawling;

/// <summary>URL normalisation and the "is this link inside the crawled section" check.</summary>
public static class UrlScope
{
    /// <summary>Lower-case scheme and host, no query, no fragment, no trailing slash (except the root).</summary>
    public static Uri Normalize(Uri url)
    {
        var path = url.AbsolutePath;
        if (path.Length > 1)
        {
            path = path.TrimEnd('/');
        }

        return new UriBuilder(url.Scheme.ToLowerInvariant(), url.Host.ToLowerInvariant(), url.IsDefaultPort ? -1 : url.Port, path)
            .Uri;
    }

    /// <summary>True when <paramref name="url"/> is on the scope host and its path is the scope path or below it.</summary>
    public static bool IsInScope(Uri url, Uri scope)
    {
        var u = Normalize(url);
        var s = Normalize(scope);
        if (!string.Equals(u.Host, s.Host, StringComparison.OrdinalIgnoreCase) || u.Scheme != s.Scheme)
        {
            return false;
        }

        var scopePath = s.AbsolutePath;
        return scopePath == "/"
            || string.Equals(u.AbsolutePath, scopePath, StringComparison.OrdinalIgnoreCase)
            || u.AbsolutePath.StartsWith(scopePath + "/", StringComparison.OrdinalIgnoreCase);
    }

    private static readonly HashSet<string> NonHtmlExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".gif", ".svg", ".webp", ".ico", ".pdf", ".zip", ".rar", ".7z", ".doc", ".docx",
        ".xls", ".xlsx", ".ppt", ".pptx", ".mp4", ".mp3", ".css", ".js", ".json", ".xml", ".txt", ".exe", ".msi",
    };

    /// <summary>Skips links that obviously point to files rather than pages.</summary>
    public static bool LooksLikePage(Uri url) => !NonHtmlExtensions.Contains(Path.GetExtension(url.AbsolutePath));
}
