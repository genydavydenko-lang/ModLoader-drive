using System.Text.RegularExpressions;

namespace ModLoader.Automation;

/// <summary>Kind of page found during download automation.</summary>
public enum DownloadPageKind
{
    Unknown = 0,
    ModPage = 1,
    Intermediate = 2,
    DownloadPage = 3,
    Captcha = 4,
    Cloudflare = 5,
    AdPage = 6,
    FileResponse = 7
}

/// <summary>A clickable element that may start the download or move to the next step.</summary>
public sealed record DownloadCandidate
{
    public string Text { get; init; } = string.Empty;
    public string? Href { get; init; }
    public string? ElementId { get; init; }
    public string? OnClick { get; init; }
    public int Priority { get; init; }
    public bool IsDirectFile { get; init; }
    public bool IsAd { get; init; }
    public bool IsSkip { get; init; }
}

/// <summary>Result of analyzing a page (or HTTP response) during download processing.</summary>
public sealed record PageAnalysis
{
    public DownloadPageKind Kind { get; init; }
    public string Url { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public IReadOnlyList<DownloadCandidate> Candidates { get; init; } = Array.Empty<DownloadCandidate>();
    public int TimerSeconds { get; init; }
    public string? ChallengeReason { get; init; }
    public string? SkipToUrl { get; init; }
    public string? DirectFileUrl { get; init; }
}

/// <summary>
/// Pure HTML/URL analyzer: recognizes mod pages, intermediate pages, download pages,
/// CAPTCHA and Cloudflare challenges, ad pages, timers and Download buttons.
/// It never tries to solve or bypass a protection; it only reports it.
/// </summary>
public static partial class DownloadPageAnalyzer
{
    private static readonly string[] CloudflareMarkers =
    {
        "Just a moment...", "Checking your browser before accessing", "cf-browser-verification",
        "cf-challenge", "Attention Required! | Cloudflare", "blocked by Cloudflare", "Cloudflare firewall",
        "challenge-platform", "__cf_chl", "cloudflare.com/cdn-cgi"
    };

    private static readonly string[] CaptchaMarkers =
    {
        "g-recaptcha", "recaptcha/api", "recaptcha.net", "hcaptcha.com", "h-captcha",
        "cf-turnstile", "turnstile", "captcha", "Вы не робот", "verify you are human",
        "i'm not a robot", "я не робот"
    };

    private static readonly string[] AdHosts =
    {
        "adf.ly", "ouo.io", "sh.st", "linkshrink.net", "adshrink.it", "popads.net", "propellerads",
        "exoclick", "juicyads", "trafficjunky", "mgid.com", "adsterra", "clickadu", "onclickads"
    };

    private static readonly string[] FileExtensions = { ".zip", ".rar", ".7z", ".beamng", ".jbeam", ".tar", ".gz" };

    [GeneratedRegex(@"(?i)\b(download|скачать|загрузить|download now|скачать файл|скачать бесплатно|скачать мод|получить ссылку|продолжить|continue|перейти к загрузке|перейти к скачиванию|перейти на страницу загрузки|download mod|download file|получить файл)\b")]
    private static partial Regex DownloadTextRegex();

    [GeneratedRegex(@"(?i)\b(комментар|пожаловаться|похожие|другие моды|вернуться|назад|главная|каталог|войти|регистрац|поделиться|author|tags?)\b")]
    private static partial Regex SkipTextRegex();

    [GeneratedRegex(@"(?i)(пропустить рекламу|skip ad|пропустить|закрыть рекламу)")]
    private static partial Regex SkipAdRegex();

    [GeneratedRegex(@"(?i)(?:data-countdown|data-timer|data-seconds|data-wait)\s*=\s*[""']?(\d{1,4})")]
    private static partial Regex TimerAttributeRegex();

    [GeneratedRegex(@"(?i)(?:осталось|подождите|wait|осталось подождать|таймер|готово через)[^\d]{0,30}(\d{1,3})\s*(?:сек|sec|s\b|секунд)")]
    private static partial Regex TimerTextRegex();

    [GeneratedRegex(@"(?i)(?:id|class)\s*=\s*[""'][^""']*(?:countdown|timer|wait)[^""']*[""'][^>]*>\s*(\d{1,3})\s*(?:<|сек|sec|s)")]
    private static partial Regex TimerElementRegex();

    [GeneratedRegex(@"(?i)setTimeout\s*\([^,]{1,200},\s*(\d{3,6})\s*\)")]
    private static partial Regex SetTimeoutRegex();

    [GeneratedRegex(@"(?is)<meta[^>]+http-equiv\s*=\s*[""']?refresh[""']?[^>]*content\s*=\s*[""']\s*(\d+)\s*;\s*url\s*=\s*([^""'>\s]+)")]
    private static partial Regex MetaRefreshRegex();

    public static bool IsHtmlResponse(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType))
        {
            return false;
        }

        var ct = contentType.ToLowerInvariant();
        return ct.StartsWith("text/html", StringComparison.Ordinal) ||
               ct.StartsWith("application/xhtml", StringComparison.Ordinal);
    }

    public static bool IsFileUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return false;
        }

        return FileExtensions.Any(ext => uri.AbsolutePath.EndsWith(ext, StringComparison.OrdinalIgnoreCase));
    }

    public static bool IsAdHost(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return false;
        }

        return AdHosts.Any(host => uri.Host.Contains(host, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Returns the direct file URL when the HTTP response is already a file.</summary>
    public static bool IsFileResponse(string? url, string? contentType, string? disposition)
    {
        if (IsFileUrl(url))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(disposition) && disposition.Contains("attachment", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(contentType))
        {
            return false;
        }

        var ct = contentType.ToLowerInvariant();
        return ct.StartsWith("application/zip", StringComparison.Ordinal) ||
               ct.StartsWith("application/x-zip", StringComparison.Ordinal) ||
               ct.StartsWith("application/x-rar", StringComparison.Ordinal) ||
               ct.StartsWith("application/x-7z", StringComparison.Ordinal) ||
               ct.StartsWith("application/octet-stream", StringComparison.Ordinal);
    }

    public static PageAnalysis Analyze(string? html, string url, string? sourceId = null, string? contentType = null, string? contentDisposition = null)
    {
        if (IsFileResponse(url, contentType, contentDisposition))
        {
            return new PageAnalysis { Kind = DownloadPageKind.FileResponse, Url = url, DirectFileUrl = url };
        }

        html ??= string.Empty;
        var doc = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(html);
        var title = doc.Title ?? string.Empty;

        // Protection pages: report and stop. Never attempt to bypass.
        foreach (var marker in CloudflareMarkers)
        {
            if (html.Contains(marker, StringComparison.OrdinalIgnoreCase))
            {
                return new PageAnalysis
                {
                    Kind = DownloadPageKind.Cloudflare,
                    Url = url,
                    Title = title,
                    ChallengeReason = "Сайт показывает проверку Cloudflare. Пройдите её вручную в окне браузера, затем нажмите «Продолжить»."
                };
            }
        }

        if (doc.QuerySelector("iframe[src*='recaptcha'], iframe[src*='hcaptcha'], .g-recaptcha, .h-captcha, .cf-turnstile, [data-sitekey]") is not null)
        {
            return new PageAnalysis
            {
                Kind = DownloadPageKind.Captcha,
                Url = url,
                Title = title,
                ChallengeReason = "Страница содержит CAPTCHA. Пройдите проверку вручную в окне браузера, затем нажмите «Продолжить»."
            };
        }

        foreach (var marker in CaptchaMarkers)
        {
            if (html.Contains(marker, StringComparison.OrdinalIgnoreCase) && html.Length < 120_000)
            {
                return new PageAnalysis
                {
                    Kind = DownloadPageKind.Captcha,
                    Url = url,
                    Title = title,
                    ChallengeReason = "Страница требует подтверждения «я не робот». Пройдите проверку вручную в окне браузера, затем нажмите «Продолжить»."
                };
            }
        }

        if (IsAdHost(url))
        {
            return new PageAnalysis { Kind = DownloadPageKind.AdPage, Url = url, Title = title };
        }

        // Meta refresh to an ad host: skip back to the known URL.
        var refresh = MetaRefreshRegex().Match(html);
        if (refresh.Success && Uri.TryCreate(new Uri(url), System.Net.WebUtility.HtmlDecode(refresh.Groups[2].Value), out var refreshUri))
        {
            if (IsAdHost(refreshUri.AbsoluteUri))
            {
                return new PageAnalysis { Kind = DownloadPageKind.AdPage, Url = url, Title = title, SkipToUrl = refreshUri.AbsoluteUri };
            }

            if (IsFileUrl(refreshUri.AbsoluteUri))
            {
                return new PageAnalysis
                {
                    Kind = DownloadPageKind.DownloadPage,
                    Url = url,
                    Title = title,
                    DirectFileUrl = refreshUri.AbsoluteUri,
                    TimerSeconds = int.TryParse(refresh.Groups[1].Value, out var delay) ? Math.Min(delay, 90) : 0
                };
            }
        }

        var timer = DetectTimerSeconds(html, doc);
        var candidates = FindCandidates(doc, url, sourceId);

        var direct = candidates.FirstOrDefault(c => c.IsDirectFile && !c.IsAd);
        var skipAd = candidates.FirstOrDefault(c => c.IsSkip && c.IsAd);
        var useful = candidates.Where(c => !c.IsSkip && !c.IsAd).ToList();

        if (useful.Count == 0)
        {
            if (skipAd is not null)
            {
                return new PageAnalysis { Kind = DownloadPageKind.AdPage, Url = url, Title = title, Candidates = new[] { skipAd } };
            }

            return new PageAnalysis
            {
                Kind = timer > 0 ? DownloadPageKind.Intermediate : DownloadPageKind.Unknown,
                Url = url,
                Title = title,
                TimerSeconds = timer,
                Candidates = candidates
            };
        }

        var urlLooksIntermediate = url.Contains("/go/", StringComparison.OrdinalIgnoreCase) ||
                                   url.Contains("download", StringComparison.OrdinalIgnoreCase) ||
                                   url.Contains("showfile", StringComparison.OrdinalIgnoreCase) ||
                                   url.Contains("file", StringComparison.OrdinalIgnoreCase);

        var kind = direct is not null
            ? DownloadPageKind.DownloadPage
            : urlLooksIntermediate || timer > 0 || useful.Any(c => IsDirectFileUrlText(c.Href))
                ? DownloadPageKind.DownloadPage
                : DownloadPageKind.ModPage;

        // Intermediate pages usually have a single "continue"/"get link" button without a file extension.
        if (direct is null && timer == 0 && useful.Count > 0 &&
            useful.All(c => !IsDirectFileUrlText(c.Href) && ContinueTextRegex().IsMatch(c.Text)))
        {
            kind = DownloadPageKind.Intermediate;
        }

        return new PageAnalysis
        {
            Kind = kind,
            Url = url,
            Title = title,
            TimerSeconds = timer,
            DirectFileUrl = direct?.Href,
            Candidates = candidates
        };
    }

    [GeneratedRegex(@"(?i)(продолжить|continue|получить ссылку|get link|перейти|следующ|далее|next)")]
    private static partial Regex ContinueTextRegex();

    private static bool IsDirectFileUrlText(string? href) => IsFileUrl(href);

    private static int DetectTimerSeconds(string html, AngleSharp.Dom.IDocument doc)
    {
        var best = 0;

        foreach (Match match in TimerAttributeRegex().Matches(html))
        {
            if (int.TryParse(match.Groups[1].Value, out var seconds) && seconds is > 0 and <= 300)
            {
                best = Math.Max(best, seconds);
            }
        }

        foreach (Match match in TimerTextRegex().Matches(StripTags(html)))
        {
            if (int.TryParse(match.Groups[1].Value, out var seconds) && seconds is > 0 and <= 300)
            {
                best = Math.Max(best, seconds);
            }
        }

        foreach (Match match in TimerElementRegex().Matches(html))
        {
            if (int.TryParse(match.Groups[1].Value, out var seconds) && seconds is > 0 and <= 300)
            {
                best = Math.Max(best, seconds);
            }
        }

        foreach (Match match in SetTimeoutRegex().Matches(html))
        {
            if (int.TryParse(match.Groups[1].Value, out var ms))
            {
                var seconds = ms / 1000;
                if (seconds is > 0 and <= 120)
                {
                    best = Math.Max(best, seconds);
                }
            }
        }

        // A disabled download button next to a visible countdown is a strong timer signal.
        if (best == 0 && doc.QuerySelector("[disabled], .disabled, [aria-disabled='true']") is not null)
        {
            var text = doc.QuerySelector(".countdown, .timer, #timer, #countdown, [id*='timer'], [class*='timer']")?.TextContent;
            if (!string.IsNullOrWhiteSpace(text))
            {
                var digits = new string(text.Where(char.IsDigit).ToArray());
                if (int.TryParse(digits, out var seconds) && seconds is > 0 and <= 120)
                {
                    best = seconds;
                }
            }
        }

        return best;
    }

    private static string StripTags(string html) => Regex.Replace(html, "<[^>]+>", " ");

    private static IReadOnlyList<DownloadCandidate> FindCandidates(AngleSharp.Dom.IDocument doc, string baseUrl, string? sourceId)
    {
        Uri.TryCreate(baseUrl, UriKind.Absolute, out var baseUri);
        var list = new List<DownloadCandidate>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var element in doc.QuerySelectorAll("a[href], button, input[type=submit], input[type=button], [role=button], [onclick]"))
        {
            var rawHref = element.GetAttribute("href") ?? element.GetAttribute("data-href") ?? element.GetAttribute("formaction");
            var absoluteHref = rawHref is not null && baseUri is not null
                ? HtmlResolution(baseUri, rawHref)
                : null;

            var text = NormalizeText(element.TextContent);
            if (text.Length == 0)
            {
                text = NormalizeText(element.GetAttribute("value") ?? element.GetAttribute("title") ?? element.GetAttribute("aria-label"));
            }

            var id = element.GetAttribute("id");
            var onClick = element.GetAttribute("onclick");
            var classes = element.GetAttribute("class") ?? string.Empty;
            var isSkip = SkipTextRegex().IsMatch(text);
            var isSkipAd = SkipAdRegex().IsMatch(text);
            var hrefIsFile = IsFileUrl(absoluteHref);
            var hrefIsAd = absoluteHref is not null && IsAdHost(absoluteHref);
            var textIsDownload = DownloadTextRegex().IsMatch(text);
            var idLooksDownload = !string.IsNullOrEmpty(id) && DownloadIdRegex().IsMatch(id);
            var classLooksDownload = DownloadIdRegex().IsMatch(classes) && !classes.Contains("ad", StringComparison.OrdinalIgnoreCase);
            var onClickLooksDownload = !string.IsNullOrEmpty(onClick) && DownloadIdRegex().IsMatch(onClick);
            var isDownloadFileHref = absoluteHref is not null && (
                absoluteHref.Contains("download_file", StringComparison.OrdinalIgnoreCase) ||
                absoluteHref.Contains("op=showfile", StringComparison.OrdinalIgnoreCase) ||
                absoluteHref.Contains("filedowl", StringComparison.OrdinalIgnoreCase) ||
                absoluteHref.Contains("/download", StringComparison.OrdinalIgnoreCase));

            if (!hrefIsFile && !isDownloadFileHref && !textIsDownload && !idLooksDownload && !classLooksDownload && !onClickLooksDownload && !isSkipAd)
            {
                continue;
            }

            var key = $"{absoluteHref}|{text}|{id}";
            if (!seen.Add(key))
            {
                continue;
            }

            var priority = 0;
            if (hrefIsFile) priority += 100;
            if (sourceId is not null && SourceHintMatches(sourceId, absoluteHref, classes, id)) priority += 30;
            if (isDownloadFileHref) priority += 40;
            if (idLooksDownload) priority += 35;
            if (classLooksDownload) priority += 25;
            if (textIsDownload) priority += 20;
            if (isSkipAd) priority += 60;
            if (isSkip) priority -= 40;

            list.Add(new DownloadCandidate
            {
                Text = text,
                Href = absoluteHref,
                ElementId = id,
                OnClick = onClick,
                Priority = priority,
                IsDirectFile = hrefIsFile,
                IsAd = hrefIsAd || element.GetAttribute("target") == "_blank" && (textIsDownload || hrefIsFile) && !(absoluteHref?.Contains("vgtimes", StringComparison.OrdinalIgnoreCase) ?? false),
                IsSkip = isSkip && !isSkipAd
            });
        }

        // Stable sort: higher priority first, direct files before intermediate buttons.
        return list.OrderByDescending(c => c.Priority).ThenByDescending(c => c.IsDirectFile).ToList();
    }

    [GeneratedRegex(@"(?i)(download|filedowl|showfile|скачать|dl-)")]
    private static partial Regex DownloadIdRegex();

    private static bool SourceHintMatches(string sourceId, string? href, string classes, string? id)
    {
        return sourceId.ToLowerInvariant() switch
        {
            "modsgaming" => (href?.Contains("filedowl", StringComparison.OrdinalIgnoreCase) ?? false) ||
                            (href?.Contains("/load/0-0-1-", StringComparison.OrdinalIgnoreCase) ?? false) ||
                            classes.Contains("filedowl", StringComparison.OrdinalIgnoreCase),
            "stmods" => href?.Contains("download_file.php", StringComparison.OrdinalIgnoreCase) ?? false,
            "vgtimes" => (href?.Contains("op=showfile", StringComparison.OrdinalIgnoreCase) ?? false) ||
                         (href?.Contains("do=files", StringComparison.OrdinalIgnoreCase) ?? false),
            "modland" => (href?.Contains("download", StringComparison.OrdinalIgnoreCase) ?? false) ||
                         classes.Contains("download", StringComparison.OrdinalIgnoreCase),
            _ => false
        };
    }

    private static string? HtmlResolution(Uri baseUri, string href)
    {
        var trimmed = href.Trim();
        if (trimmed.Length == 0 || trimmed.StartsWith('#') ||
            trimmed.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return Uri.TryCreate(baseUri, trimmed, out var absolute) &&
               (absolute.Scheme == Uri.UriSchemeHttp || absolute.Scheme == Uri.UriSchemeHttps)
            ? absolute.AbsoluteUri
            : null;
    }

    private static string NormalizeText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        return Regex.Replace(System.Net.WebUtility.HtmlDecode(text), @"\s+", " ").Trim();
    }
}
