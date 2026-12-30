using ModLoader.Core.Models;

namespace ModLoader.Sources.Http;

/// <summary>Error raised by a source adapter with a classified health state.</summary>
public sealed class SourceRequestException : Exception
{
    public SourceRequestException(SourceHealth health, string message, Exception? inner = null, DiagnosticErrorKind errorKind = DiagnosticErrorKind.Unknown)
        : base(message, inner)
    {
        Health = health;
        ErrorKind = errorKind;
    }

    public SourceHealth Health { get; }

    public DiagnosticErrorKind ErrorKind { get; }
}

/// <summary>Detects firewall and CAPTCHA pages that a site returns instead of content.</summary>
public static class BlockDetection
{
    private static readonly string[] CloudflareMarkers =
    {
        "cf-browser-verification",
        "cf-challenge",
        "Just a moment...",
        "Checking your browser before accessing",
        "Attention Required! | Cloudflare",
        "blocked by Cloudflare",
        "Cloudflare firewall",
        "challenge-platform",
        "__cf_chl",
        "cf-turnstile",
        "cloudflare.com/cdn-cgi"
    };

    private static readonly string[] CaptchaMarkers =
    {
        "g-recaptcha",
        "recaptcha/api",
        "hcaptcha.com",
        "h-captcha",
        "captcha",
        "Вы не робот",
        "verify you are human",
        "подтвердите, что вы не робот"
    };

    /// <summary>True when the response looks like a firewall block or a CAPTCHA page.</summary>
    public static bool IsBlocked(int statusCode, string? body)
    {
        if (statusCode is 403 or 429 or 503)
        {
            return true;
        }

        return Classify(statusCode, body) is DiagnosticErrorKind.Cloudflare or DiagnosticErrorKind.Captcha;
    }

    /// <summary>Recognises challenge pages: Cloudflare, CAPTCHA or blocked status codes.</summary>
    public static DiagnosticErrorKind Classify(int statusCode, string? body)
    {
        if (!string.IsNullOrEmpty(body))
        {
            foreach (var marker in CloudflareMarkers)
            {
                if (body.Contains(marker, StringComparison.OrdinalIgnoreCase))
                {
                    return DiagnosticErrorKind.Cloudflare;
                }
            }
        }

        if (!string.IsNullOrEmpty(body))
        {
            foreach (var marker in CaptchaMarkers)
            {
                if (body.Contains(marker, StringComparison.OrdinalIgnoreCase))
                {
                    // Normal pages can mention the word "captcha" in a comment block, so a marker
                    // only counts for short responses or when the status code is not OK.
                    if (body.Length < 20_000 || statusCode is 403 or 429 or 503)
                    {
                        return DiagnosticErrorKind.Captcha;
                    }
                }
            }
        }

        return statusCode switch
        {
            403 => DiagnosticErrorKind.Http403,
            429 => DiagnosticErrorKind.Http429,
            503 => DiagnosticErrorKind.Cloudflare,
            _ => DiagnosticErrorKind.None
        };
    }

    public static string Describe(DiagnosticErrorKind kind) => kind switch
    {
        DiagnosticErrorKind.Cloudflare => "Сайт вернул проверку Cloudflare. Автоматический доступ остановлен.",
        DiagnosticErrorKind.Captcha => "Сайт требует CAPTCHA. Пройдите проверку вручную во встроенном браузере.",
        DiagnosticErrorKind.Http403 => "Сайт вернул HTTP 403 (доступ запрещён).",
        DiagnosticErrorKind.Http429 => "Сайт вернул HTTP 429 (слишком много запросов).",
        _ => "Ответ сайта заблокирован."
    };
}
