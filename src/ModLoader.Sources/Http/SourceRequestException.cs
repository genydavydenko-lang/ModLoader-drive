using ModLoader.Core.Models;

namespace ModLoader.Sources.Http;

/// <summary>Error raised by a source adapter with a classified health state.</summary>
public sealed class SourceRequestException : Exception
{
    public SourceRequestException(SourceHealth health, string message, Exception? inner = null)
        : base(message, inner)
    {
        Health = health;
    }

    public SourceHealth Health { get; }
}

/// <summary>Detects firewall and CAPTCHA pages that a site returns instead of content.</summary>
public static class BlockDetection
{
    private static readonly string[] ChallengeMarkers =
    {
        "cf-browser-verification",
        "cf-challenge",
        "Just a moment...",
        "Checking your browser before accessing",
        "Attention Required! | Cloudflare",
        "blocked by Cloudflare",
        "Cloudflare firewall",
        "captcha",
        "Вы не робот"
    };

    /// <summary>True when the response looks like a firewall block or a CAPTCHA page.</summary>
    public static bool IsBlocked(int statusCode, string? body)
    {
        if (statusCode is 403 or 429 or 503)
        {
            return true;
        }

        if (string.IsNullOrEmpty(body))
        {
            return false;
        }

        // Normal pages can mention the word "captcha" in a comment block, so a challenge marker
        // only counts for short responses or when the page has almost no content.
        foreach (var marker in ChallengeMarkers)
        {
            if (body.Contains(marker, StringComparison.OrdinalIgnoreCase))
            {
                return body.Length < 20_000 ||
                       statusCode is 403 or 429 or 503;
            }
        }

        return false;
    }
}
