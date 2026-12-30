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
}
