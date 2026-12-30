using ModLoader.Core.Models;

namespace ModLoader.Automation;

/// <summary>Abstraction over a browser used to process download pages (real Playwright browser or a test fake).</summary>
public interface IDownloadPageDriver : IAsyncDisposable
{
    string CurrentUrl { get; }
    string UserAgent { get; }

    Task NavigateAsync(string url, CancellationToken cancellationToken);
    Task<string> GetHtmlAsync(CancellationToken cancellationToken);
    Task<string?> GetContentTypeAsync(CancellationToken cancellationToken);
    Task<string?> GetContentDispositionAsync(CancellationToken cancellationToken);
    Task ClickAsync(DownloadCandidate candidate, CancellationToken cancellationToken);
    Task<string?> WaitForFileUrlAsync(TimeSpan timeout, CancellationToken cancellationToken);
    Task WaitAsync(TimeSpan duration, Action<int>? onSecondsLeft, CancellationToken cancellationToken);
    Task WaitForManualVerificationAsync(string reason, CancellationToken cancellationToken);
    Task<IReadOnlyList<string>> GetCookieHeadersAsync(string url, CancellationToken cancellationToken);
    Task<IReadOnlyDictionary<string, string>> GetExtraHeadersAsync(CancellationToken cancellationToken);
}

/// <summary>Input of the automation engine.</summary>
public sealed record DownloadAutomationRequest
{
    public required string SourceId { get; init; }
    public required string StartUrl { get; init; }
    public string? PageUrl { get; init; }
    public string? FileNameHint { get; init; }
    public int MaxSteps { get; init; } = 8;
}

/// <summary>Result of the automation run.</summary>
public sealed record DownloadAutomationOutcome
{
    public bool Success { get; init; }
    public DownloadResolution? Resolution { get; init; }
    public DownloadStatus FinalStatus { get; init; } = DownloadStatus.Failed;
    public string Message { get; init; } = string.Empty;
    public DiagnosticErrorKind ErrorKind { get; init; }
    public bool RequiresManualVerification { get; init; }
    public IReadOnlyList<string> Log { get; init; } = Array.Empty<string>();
}

/// <summary>
/// State machine that processes a download page: classifies the page, clicks Download / Continue
/// buttons, handles timers, skips ad redirects where possible, stops on CAPTCHA/Cloudflare for
/// manual verification and returns the final file URL with the browser cookies and headers.
/// </summary>
public sealed class DownloadAutomationEngine
{
    public async Task<DownloadAutomationOutcome> ResolveAsync(
        DownloadAutomationRequest request,
        IDownloadPageDriver driver,
        IProgress<DownloadAutomationStatus>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var log = new List<string>();
        string? lastGoodUrl = request.PageUrl ?? request.StartUrl;
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Report(DownloadStatus status, string message, int step, int? waitSeconds = null, string? url = null, string? reason = null) =>
            progress?.Report(new DownloadAutomationStatus
            {
                Status = status,
                Message = message,
                Step = step,
                WaitSeconds = waitSeconds,
                CurrentUrl = url ?? driver.CurrentUrl,
                VerificationReason = reason
            });

        try
        {
            Report(DownloadStatus.ProcessingPage, "Открытие страницы загрузки…", 0);
            await driver.NavigateAsync(request.StartUrl, cancellationToken).ConfigureAwait(false);

            for (var step = 1; step <= request.MaxSteps; step++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var url = driver.CurrentUrl;
                var html = await driver.GetHtmlAsync(cancellationToken).ConfigureAwait(false);
                var contentType = await driver.GetContentTypeAsync(cancellationToken).ConfigureAwait(false);
                var disposition = await driver.GetContentDispositionAsync(cancellationToken).ConfigureAwait(false);

                var analysis = DownloadPageAnalyzer.Analyze(html, url, request.SourceId, contentType, disposition);
                log.Add($"Шаг {step}: {analysis.Kind} — {url}");
                Report(DownloadStatus.ProcessingPage, $"Определение страницы: {DescribeKind(analysis.Kind)}", step, url: url);

                if (analysis.Kind == DownloadPageKind.FileResponse)
                {
                    return await BuildSuccessAsync(driver, request, url, fileName: null, isDirect: false, log, cancellationToken).ConfigureAwait(false);
                }

                if (analysis.Kind is DownloadPageKind.Cloudflare or DownloadPageKind.Captcha)
                {
                    var reason = analysis.ChallengeReason ?? "Требуется проверка пользователя.";
                    Report(DownloadStatus.NeedsUserVerification, reason, step, url: url, reason: reason);
                    log.Add($"Остановка: {analysis.Kind}. Ожидание ручной проверки.");
                    await driver.WaitForManualVerificationAsync(reason, cancellationToken).ConfigureAwait(false);

                    // After the user passes the check, reload the page and analyze it again.
                    await driver.NavigateAsync(url, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                if (analysis.Kind == DownloadPageKind.AdPage)
                {
                    // Skip an advertising redirect without touching protections.
                    var backTo = lastGoodUrl ?? request.PageUrl;
                    log.Add($"Пропуск рекламного перехода: {url}");
                    Report(DownloadStatus.ProcessingPage, "Рекламный переход пропущен, возврат к странице загрузки.", step, url: url);
                    var skipCandidate = analysis.Candidates.FirstOrDefault(c => c.IsSkip && c.IsAd);
                    if (skipCandidate is not null && step < request.MaxSteps)
                    {
                        await driver.ClickAsync(skipCandidate, cancellationToken).ConfigureAwait(false);
                        await Task.Delay(500, cancellationToken).ConfigureAwait(false);
                        if (!string.Equals(driver.CurrentUrl, url, StringComparison.OrdinalIgnoreCase) &&
                            !DownloadPageAnalyzer.IsAdHost(driver.CurrentUrl))
                        {
                            continue;
                        }
                    }

                    if (!string.IsNullOrWhiteSpace(backTo))
                    {
                        await driver.NavigateAsync(backTo, cancellationToken).ConfigureAwait(false);
                        continue;
                    }

                    return Failure("Страница перенаправила на рекламу, вернуться к загрузке не удалось.", DiagnosticErrorKind.AdPage, log, DownloadStatus.Failed);
                }

                if (analysis.TimerSeconds > 0)
                {
                    var seconds = Math.Min(analysis.TimerSeconds, 180);
                    Report(DownloadStatus.WaitingTimer, $"Ожидание таймера: {seconds} с", step, waitSeconds: seconds, url: url);
                    log.Add($"Таймер {seconds} с на {url}");
                    await driver.WaitAsync(TimeSpan.FromSeconds(seconds), left =>
                    {
                        if (left > 0)
                        {
                            Report(DownloadStatus.WaitingTimer, $"Ожидание таймера: {left} с", step, waitSeconds: left, url: url);
                        }
                    }, cancellationToken).ConfigureAwait(false);

                    // Re-read the page: the button is usually enabled after the countdown.
                    html = await driver.GetHtmlAsync(cancellationToken).ConfigureAwait(false);
                    url = driver.CurrentUrl;
                    analysis = DownloadPageAnalyzer.Analyze(html, url, request.SourceId, contentType, disposition);
                    if (analysis.TimerSeconds > 0)
                    {
                        // The timer did not decrease; do not loop forever.
                        log.Add("Таймер всё ещё активен после ожидания; пробуем кнопки.");
                    }
                }

                // The timer is over: a direct file link may now be available.
                if (analysis.DirectFileUrl is { } directUrl && DownloadPageAnalyzer.IsFileUrl(directUrl))
                {
                    Report(DownloadStatus.ProcessingPage, "Найдена прямая ссылка на файл.", step, url: directUrl);
                    return await BuildSuccessAsync(driver, request, directUrl, FileNameFrom(directUrl), isDirect: true, log, cancellationToken).ConfigureAwait(false);
                }

                var candidates = analysis.Candidates
                    .Where(c => !c.IsSkip && !c.IsAd && (c.IsDirectFile || !string.IsNullOrWhiteSpace(c.Href) || !string.IsNullOrWhiteSpace(c.OnClick) || !string.IsNullOrWhiteSpace(c.ElementId) || c.Text.Length > 0))
                    .OrderByDescending(c => c.IsDirectFile)
                    .ThenByDescending(c => c.Priority)
                    .ToList();

                if (candidates.Count == 0)
                {
                    var found = await driver.WaitForFileUrlAsync(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false);
                    if (found is not null)
                    {
                        return await BuildSuccessAsync(driver, request, found, request.FileNameHint, isDirect: true, log, cancellationToken).ConfigureAwait(false);
                    }

                    var kind = analysis.Kind == DownloadPageKind.Unknown ? DiagnosticErrorKind.HtmlChanged : DiagnosticErrorKind.NotFound;
                    return Failure("На странице не найдена кнопка «Скачать» или ссылка на файл. Возможно, изменилась разметка сайта.", kind, log, DownloadStatus.Failed);
                }

                var clicked = false;
                var startUrl = url;
                foreach (var candidate in candidates)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    // A direct file link does not need a click: return it and let DownloadManager fetch it.
                    if (candidate.IsDirectFile && candidate.Href is not null)
                    {
                        return await BuildSuccessAsync(driver, request, candidate.Href, FileNameFrom(candidate.Href), isDirect: true, log, cancellationToken).ConfigureAwait(false);
                    }

                    Report(DownloadStatus.ProcessingPage, $"Нажатие кнопки: {Shorten(candidate.Text, 40)}", step, url: url);
                    log.Add($"Клик: '{candidate.Text}' href={candidate.Href} id={candidate.ElementId}");

                    try
                    {
                        await driver.ClickAsync(candidate, cancellationToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        log.Add($"Клик не удался: {ex.Message}");
                        continue;
                    }

                    clicked = true;

                    // The click may start a browser download or open a new page.
                    var fileUrl = await driver.WaitForFileUrlAsync(TimeSpan.FromSeconds(4), cancellationToken).ConfigureAwait(false);
                    if (fileUrl is not null)
                    {
                        return await BuildSuccessAsync(driver, request, fileUrl, FileNameFrom(fileUrl) ?? request.FileNameHint, isDirect: true, log, cancellationToken).ConfigureAwait(false);
                    }

                    await Task.Delay(400, cancellationToken).ConfigureAwait(false);

                    if (!string.Equals(driver.CurrentUrl, startUrl, StringComparison.OrdinalIgnoreCase))
                    {
                        if (DownloadPageAnalyzer.IsAdHost(driver.CurrentUrl))
                        {
                            log.Add($"Клик привёл на рекламный адрес: {driver.CurrentUrl}");
                            var avoid = lastGoodUrl ?? request.PageUrl;
                            if (!string.IsNullOrWhiteSpace(avoid))
                            {
                                await driver.NavigateAsync(avoid, cancellationToken).ConfigureAwait(false);
                            }

                            break;
                        }

                        lastGoodUrl = startUrl;
                        break;
                    }
                }

                if (!clicked)
                {
                    return Failure("Не удалось нажать ни одну кнопку загрузки.", DiagnosticErrorKind.HtmlChanged, log, DownloadStatus.Failed);
                }
            }

            return Failure("Превышено число шагов обработки страницы.", DiagnosticErrorKind.Unknown, log, DownloadStatus.Failed);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            log.Add($"Ошибка автоматизации: {ex.Message}");
            return Failure($"Ошибка обработки страницы: {ex.Message}", DiagnosticErrorKind.Network, log, DownloadStatus.Failed);
        }
    }

    private static async Task<DownloadAutomationOutcome> BuildSuccessAsync(
        IDownloadPageDriver driver,
        DownloadAutomationRequest request,
        string fileUrl,
        string? fileName,
        bool isDirect,
        List<string> log,
        CancellationToken cancellationToken)
    {
        var cookies = await driver.GetCookieHeadersAsync(fileUrl, cancellationToken).ConfigureAwait(false);
        var headers = await driver.GetExtraHeadersAsync(cancellationToken).ConfigureAwait(false);
        log.Add($"Найдена ссылка на файл: {fileUrl}");

        return new DownloadAutomationOutcome
        {
            Success = true,
            FinalStatus = DownloadStatus.ProcessingPage,
            Message = "Ссылка на файл найдена.",
            Resolution = new DownloadResolution
            {
                Url = fileUrl,
                FileName = fileName,
                Referer = request.PageUrl ?? driver.CurrentUrl,
                UserAgent = driver.UserAgent,
                CookieHeaders = cookies,
                Headers = headers,
                IsDirectFile = isDirect,
                Message = "Ссылка получена через обработку страницы."
            },
            Log = log.ToArray()
        };
    }

    private static DownloadAutomationOutcome Failure(string message, DiagnosticErrorKind kind, List<string> log, DownloadStatus status) =>
        new()
        {
            Success = false,
            FinalStatus = status,
            Message = message,
            ErrorKind = kind,
            Log = log.ToArray()
        };

    private static string DescribeKind(DownloadPageKind kind) => kind switch
    {
        DownloadPageKind.ModPage => "страница мода",
        DownloadPageKind.Intermediate => "промежуточная страница",
        DownloadPageKind.DownloadPage => "страница загрузки",
        DownloadPageKind.Captcha => "CAPTCHA",
        DownloadPageKind.Cloudflare => "Cloudflare",
        DownloadPageKind.AdPage => "рекламный переход",
        DownloadPageKind.FileResponse => "файл",
        _ => "неизвестная страница"
    };

    private static string? FileNameFrom(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return null;
        }

        var name = Path.GetFileName(uri.AbsolutePath);
        return string.IsNullOrWhiteSpace(name) ? null : Uri.UnescapeDataString(name);
    }

    private static string Shorten(string text, int max) =>
        text.Length <= max ? text : text[..max] + "…";
}
