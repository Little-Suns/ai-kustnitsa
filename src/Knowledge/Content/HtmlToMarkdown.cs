using System.Net;
using System.Text.RegularExpressions;
using HtmlAgilityPack;

namespace Knowledge.Content;

/// <summary>Result of converting one HTML page: title, main content as markdown, links for the crawler.</summary>
public sealed record ConvertedPage(string Title, string Markdown, IReadOnlyList<Uri> Links);

/// <summary>
/// Extracts the main content of a page (<c>article</c>, else <c>main</c>, else <c>body</c>), drops navigation,
/// header, footer, breadcrumbs, forms, images and in-page tables of contents, and converts it to markdown.
/// </summary>
public static partial class HtmlToMarkdown
{
    private static readonly string[] DroppedTags =
    [
        "script", "style", "noscript", "template", "nav", "header", "footer", "aside", "form", "svg", "iframe",
        "button", "img", "picture", "video", "audio", "input", "select", "textarea", "link", "meta",
    ];

    // Class tokens of blocks that are chrome, not content (docs.softline.com: breadcrumbs, image galleries).
    private static readonly string[] DroppedClassPrefixes = ["breadcrumbs", "breadcrumb", "pic", "b-breadcrumbs", "share"];

    private static readonly ReverseMarkdown.Converter Converter = new(CreateConfig());

    private static ReverseMarkdown.Config CreateConfig()
    {
        var config = new ReverseMarkdown.Config { GithubFlavored = true };
        config.Tags.Unknown = ReverseMarkdown.Config.UnknownTagsOption.Bypass;
        config.Formatting.RemoveComments = true;
        config.Links.SmartHref = true;
        return config;
    }

    public static ConvertedPage Convert(string html, Uri pageUrl)
    {
        var doc = new HtmlDocument();
        doc.LoadHtml(html);

        // Links are collected from the whole page: the section navigation lives outside the content block.
        var links = CollectLinks(doc.DocumentNode, pageUrl);

        // <title> is more specific than <h1> on docs.softline.com hub pages (all of them have h1 "Справочный центр").
        var title = StripSiteName(Clean(doc.DocumentNode.SelectSingleNode("//title")?.InnerText))
            ?? Clean(doc.DocumentNode.SelectSingleNode("//h1")?.InnerText)
            ?? pageUrl.AbsolutePath;

        var root = doc.DocumentNode.SelectSingleNode("//article")
            ?? doc.DocumentNode.SelectSingleNode("//main")
            ?? doc.DocumentNode.SelectSingleNode("//body")
            ?? doc.DocumentNode;

        RemoveChrome(root);
        RemoveAnchorOnlyLists(root);
        RewriteLinks(root, pageUrl);

        var markdown = Converter.Convert(root.InnerHtml);
        return new ConvertedPage(title, Normalize(markdown), links);
    }

    private static List<Uri> CollectLinks(HtmlNode node, Uri pageUrl)
    {
        var result = new List<Uri>();
        foreach (var a in node.SelectNodes("//a[@href]") ?? Enumerable.Empty<HtmlNode>())
        {
            if (TryResolve(a.GetAttributeValue("href", ""), pageUrl, out var uri))
            {
                result.Add(uri);
            }
        }

        return result;
    }

    private static void RemoveChrome(HtmlNode root)
    {
        var doomed = root.Descendants()
            .Where(n => n.NodeType == HtmlNodeType.Element
                && (DroppedTags.Contains(n.Name)
                    || n.GetAttributeValue("aria-hidden", "") == "true"
                    || n.GetAttributeValue("data-type", "") == "image"
                    || n.GetClasses().Any(c => DroppedClassPrefixes.Any(p =>
                        c.Equals(p, StringComparison.OrdinalIgnoreCase)
                        || c.StartsWith(p + "_", StringComparison.OrdinalIgnoreCase)
                        || c.StartsWith(p + "-", StringComparison.OrdinalIgnoreCase)))))
            .ToList();

        foreach (var node in doomed)
        {
            node.Remove();
        }

        foreach (var comment in root.Descendants().Where(n => n.NodeType == HtmlNodeType.Comment).ToList())
        {
            comment.Remove();
        }
    }

    // A list whose every item is just a link to "#anchor" is an in-page table of contents: noise for search.
    private static void RemoveAnchorOnlyLists(HtmlNode root)
    {
        var lists = root.Descendants().Where(n => n.Name is "ul" or "ol").ToList();
        foreach (var list in lists)
        {
            var items = list.Elements("li").ToList();
            if (items.Count == 0)
            {
                continue;
            }

            var allAnchors = items.All(li =>
            {
                var links = li.Descendants("a").ToList();
                return links.Count > 0
                    && links.All(a => a.GetAttributeValue("href", "").StartsWith('#'))
                    && Clean(li.InnerText) == Clean(string.Concat(links.Select(a => a.InnerText + " ")));
            });

            if (allAnchors)
            {
                list.Remove();
            }
        }
    }

    private static void RewriteLinks(HtmlNode root, Uri pageUrl)
    {
        foreach (var a in root.Descendants("a").ToList())
        {
            if (string.IsNullOrWhiteSpace(a.InnerText))
            {
                a.Remove(); // icon-only links ("[](…#anchor)" next to docs.softline.com API parameters)
            }
            else if (TryResolve(a.GetAttributeValue("href", ""), pageUrl, out var uri))
            {
                a.SetAttributeValue("href", uri.ToString());
            }
            else
            {
                // In-page anchors and javascript: links carry no information outside the page: keep the text only.
                a.ParentNode.ReplaceChild(HtmlNode.CreateNode(WebUtility.HtmlEncode(WebUtility.HtmlDecode(a.InnerText))), a);
            }
        }
    }

    private static bool TryResolve(string href, Uri pageUrl, out Uri uri)
    {
        uri = null!;
        href = WebUtility.HtmlDecode(href).Trim();
        if (href.Length == 0 || href.StartsWith('#'))
        {
            return false;
        }

        if (!Uri.TryCreate(pageUrl, href, out var resolved) || (resolved.Scheme != Uri.UriSchemeHttp && resolved.Scheme != Uri.UriSchemeHttps))
        {
            return mailto(href, out uri);
        }

        uri = resolved;
        return true;

        static bool mailto(string href, out Uri uri)
        {
            uri = null!;
            return href.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) && Uri.TryCreate(href, UriKind.Absolute, out uri!);
        }
    }

    private static string? Clean(string? text)
    {
        if (text is null)
        {
            return null;
        }

        var cleaned = Spaces().Replace(WebUtility.HtmlDecode(text), " ").Trim();
        return cleaned.Length == 0 ? null : cleaned;
    }

    // "Ключи — База Знаний Softline" → "Ключи"; "Оплата и доставка – Лицензионное программное обеспечение ..." → "Оплата и доставка".
    private static string? StripSiteName(string? title)
    {
        if (title is null)
        {
            return null;
        }

        var stripped = SiteNameSuffix().Replace(title, "").Trim();
        return stripped.Length == 0 ? title : stripped;
    }

    [GeneratedRegex(@"\s+[—–|-]\s+[^—–|]*(Softline|Лицензионное программное обеспечение)[^—–|]*$")]
    private static partial Regex SiteNameSuffix();

    internal static string Normalize(string markdown)
    {
        var text = markdown
            .Replace(' ', ' ')
            .Replace("​", "")
            .Replace("﻿", "")
            .Replace("\r\n", "\n");

        var lines = text.Split('\n').Select(l => l.TrimEnd());
        text = string.Join('\n', lines);
        text = ManyBlankLines().Replace(text, "\n\n");
        return text.Trim() + "\n";
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex ManyBlankLines();
}
