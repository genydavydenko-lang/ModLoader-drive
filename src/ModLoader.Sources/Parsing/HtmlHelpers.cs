using System.Net;
using System.Text.RegularExpressions;

namespace ModLoader.Sources.Parsing;

/// <summary>Shared helpers for HTML parsing and URL handling.</summary>
public static partial class HtmlHelpers
{
    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();

    [GeneratedRegex(@"\d[\d\s\u00A0]*")]
    private static partial Regex NumberRegex();

    // Galery image URLs that are not thumbnails and not site chrome.
    [GeneratedRegex(@"(?:img|screen|screenshot|gallery|preview|photo)", RegexOptions.IgnoreCase)]
    private static partial Regex GalleryHintRegex();

    /// <summary>Collapses whitespace and decodes HTML entities.</summary>
    public static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var decoded = WebUtility.HtmlDecode(text);
        return WhitespaceRegex().Replace(decoded, " ").Trim();
    }

    /// <summary>Turns a relative href into an absolute URL. Returns null for empty, javascript: and mailto: links.</summary>
    public static string? ResolveUrl(Uri baseUri, string? href)
    {
        if (string.IsNullOrWhiteSpace(href))
        {
            return null;
        }

        var trimmed = href.Trim();
        if (trimmed.StartsWith('#') ||
            trimmed.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("tel:", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (!Uri.TryCreate(baseUri, trimmed, out var absolute) || !IsHttp(absolute))
        {
            return null;
        }

        return absolute.AbsoluteUri;
    }

    public static bool IsHttp(Uri uri) =>
        uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps;

    /// <summary>Reads the first number from a text like "1120" or "1 120".</summary>
    public static long? ParseLong(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var match = NumberRegex().Match(text);
        if (!match.Success)
        {
            return null;
        }

        var digits = new string(match.Value.Where(char.IsDigit).ToArray());
        return long.TryParse(digits, out var value) ? value : null;
    }

    /// <summary>Removes a label prefix like "Автор:" and returns the trimmed remainder.</summary>
    public static string? StripLabel(string? text, string label)
    {
        var normalized = Normalize(text);
        if (normalized.Length == 0)
        {
            return null;
        }

        var index = normalized.IndexOf(label, StringComparison.OrdinalIgnoreCase);
        if (index >= 0)
        {
            normalized = normalized[(index + label.Length)..].TrimStart(' ', ':', '-', '—');
        }

        return normalized.Length == 0 ? null : normalized;
    }

    public static string? NullIfEmpty(string? text) =>
        string.IsNullOrWhiteSpace(text) ? null : text;

    /// <summary>Collects unique gallery image URLs from common containers, skipping tiny icons and duplicates.</summary>
    public static IReadOnlyList<string> ExtractGalleryImages(Uri baseUri, AngleSharp.Dom.IElement? root, string? excludeUrl = null, int max = 12)
    {
        if (root is null)
        {
            return Array.Empty<string>();
        }

        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(excludeUrl))
        {
            seen.Add(excludeUrl);
        }

        string[] selectors =
        {
            ".screenshots img", ".gallery img", ".file_screens img", ".preview img",
            ".swiper-slide img", ".fotos img", "a.igm img", ".vgt-gallery img",
            "article img", ".content img", ".file_content img", ".detail img", ".mod-content img"
        };

        foreach (var selector in selectors)
        {
            foreach (var img in root.QuerySelectorAll(selector))
            {
                var raw = img.GetAttribute("data-src") ?? img.GetAttribute("data-original") ?? img.GetAttribute("src");
                var url = ResolveUrl(baseUri, raw);
                if (url is null || !seen.Add(url))
                {
                    continue;
                }

                var lower = url.ToLowerInvariant();
                if (lower.Contains("logo", StringComparison.Ordinal) ||
                    lower.Contains("icon", StringComparison.Ordinal) ||
                    lower.EndsWith(".svg", StringComparison.Ordinal) ||
                    lower.Contains("avatar", StringComparison.Ordinal))
                {
                    continue;
                }

                if (!GalleryHintRegex().IsMatch(lower) && !lower.Contains("upload", StringComparison.Ordinal))
                {
                    continue;
                }

                result.Add(url);
                if (result.Count >= max)
                {
                    return result;
                }
            }
        }

        return result;
    }

    /// <summary>Collects tags from elements whose href or class points to a tag page.</summary>
    public static IReadOnlyList<string> ExtractTags(AngleSharp.Dom.IDocument doc, int max = 15)
    {
        var tags = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var anchor in doc.QuerySelectorAll("a[href*='tag'], a[href*='/tags/'], .tags a, .tag-list a, .mod-tags a"))
        {
            var text = Normalize(anchor.TextContent);
            if (text.Length is >= 2 and <= 40 && seen.Add(text))
            {
                tags.Add(text);
                if (tags.Count >= max)
                {
                    break;
                }
            }
        }

        return tags;
    }

    /// <summary>Reads a publication date from time[datetime] or a meta tag.</summary>
    public static DateTimeOffset? ExtractPublishedAt(AngleSharp.Dom.IDocument doc)
    {
        var raw = doc.QuerySelector("time[datetime]")?.GetAttribute("datetime")
                  ?? doc.QuerySelector("meta[property='article:published_time']")?.GetAttribute("content")
                  ?? doc.QuerySelector("meta[itemprop='datePublished']")?.GetAttribute("content");

        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        return DateTimeOffset.TryParse(raw.Trim(), System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal,
            out var parsed)
            ? parsed
            : null;
    }
}
