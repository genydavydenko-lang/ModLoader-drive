using System.Net;
using System.Net.Http.Headers;
using ModLoader.Core.Models;

namespace ModLoader.Automation;

/// <summary>
/// HTTP-only fallback resolver used when no Playwright browser is available.
/// It follows HTML pages, respects timers, skips ad redirects and returns the file URL.
/// CAPTCHA and Cloudflare are reported for manual verification, never bypassed.
/// </summary>
public sealed class HttpDownloadResolver
{
    private readonly HttpClient _http;

    public HttpDownloadResolver(HttpClient? http = null)
    {
        _http = http ?? new HttpClient(new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 10,
            UseCookies = true,
            CookieContainer = new CookieContainer(),
            ConnectTimeout = TimeSpan.FromSeconds(10)
        })
        {
            Timeout = TimeSpan.FromSeconds(20)
        };

        if (!_http.DefaultRequestHeaders.UserAgent.Any())
        {
            _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Safari/537.36");
            _http.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", "ru-RU,ru;q=0.9,en-US;q=0.8,en;q=0.7");
        }
    }

    public async Task<DownloadAutomationOutcome> ResolveAsync(
        DownloadAutomationRequest request,
        IProgress<DownloadAutomationStatus>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var log = new List<string>();
        try
        {
            var current = request.StartUrl;
            var referer = request.PageUrl;

            for (var step = 1; step <= Math.Min(request.MaxSteps, 6); step++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report(new DownloadAutomationStatus
                {
                    Status = DownloadStatus.ProcessingPage,
                    Message = "Обработка страницы загрузки…",
                    CurrentUrl = current,
                    Step = step
                });

                using var message = new HttpRequestMessage(HttpMethod.Get, current);
                if (!string.IsNullOrWhiteSpace(referer))
                {
                    message.Headers.Referrer = new Uri(referer);
                }

                using var response = await _http.SendAsync(message, HttpCompletionOption.ResponseContentRead, cancellationToken).ConfigureAwait(false);
                var finalUrl = response.RequestMessage?.RequestUri?.AbsoluteUri ?? current;
                var contentType = response.Content.Headers.ContentType?.MediaType;
                var disposition = response.Content.Headers.ContentDisposition?.ToString();

                if (DownloadPageAnalyzer.IsFileResponse(finalUrl, contentType, disposition))
                {
                    log.Add($"Шаг {step}: файл — {finalUrl}");
                    return new DownloadAutomationOutcome
                    {
                        Success = true,
                        FinalStatus = DownloadStatus.ProcessingPage,
                        Message = "Найдена прямая ссылка на файл.",
                        Resolution = new DownloadResolution
                        {
                            Url = finalUrl,
                            Referer = referer,
                            Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                            {
                                ["Accept-Language"] = "ru-RU,ru;q=0.9,en-US;q=0.8,en;q=0.7"
                            },
                            IsDirectFile = true,
                            Message = "Ссылка получена без браузера (HTTP)."
                        },
                        Log = log
                    };
                }

                var html = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                var analysis = DownloadPageAnalyzer.Analyze(html, finalUrl, request.SourceId, contentType, disposition);
                log.Add($"Шаг {step}: {analysis.Kind} — {finalUrl}");

                if (analysis.Kind is DownloadPageKind.Cloudflare or DownloadPageKind.Captcha)
                {
                    return new DownloadAutomationOutcome
                    {
                        Success = false,
                        FinalStatus = DownloadStatus.NeedsUserVerification,
                        ErrorKind = analysis.Kind == DownloadPageKind.Cloudflare ? DiagnosticErrorKind.Cloudflare : DiagnosticErrorKind.Captcha,
                        RequiresManualVerification = true,
                        Message = analysis.ChallengeReason ?? "Требуется ручная проверка на сайте.",
                        Log = log
                    };
                }

                if (analysis.Kind == DownloadPageKind.AdPage)
                {
                    if (!string.IsNullOrWhiteSpace(referer))
                    {
                        current = referer;
                        continue;
                    }

                    return new DownloadAutomationOutcome
                    {
                        Success = false,
                        FinalStatus = DownloadStatus.Failed,
                        ErrorKind = DiagnosticErrorKind.AdPage,
                        Message = "Страница перенаправила на рекламу.",
                        Log = log
                    };
                }

                if (analysis.DirectFileUrl is { } direct && DownloadPageAnalyzer.IsFileUrl(direct))
                {
                    return new DownloadAutomationOutcome
                    {
                        Success = true,
                        FinalStatus = DownloadStatus.ProcessingPage,
                        Message = "Найдена прямая ссылка на файл.",
                        Resolution = new DownloadResolution
                        {
                            Url = direct,
                            Referer = finalUrl,
                            IsDirectFile = true,
                            Message = "Ссылка получена со страницы загрузки."
                        },
                        Log = log
                    };
                }

                if (analysis.TimerSeconds > 0)
                {
                    var wait = Math.Min(analysis.TimerSeconds, 60);
                    progress?.Report(new DownloadAutomationStatus
                    {
                        Status = DownloadStatus.WaitingTimer,
                        Message = $"Ожидание таймера: {wait} с",
                        WaitSeconds = wait,
                        Step = step
                    });
                    await Task.Delay(TimeSpan.FromSeconds(wait), cancellationToken).ConfigureAwait(false);
                }

                var next = analysis.Candidates
                    .Where(c => !c.IsSkip && !c.IsAd)
                    .OrderByDescending(c => c.IsDirectFile)
                    .ThenByDescending(c => c.Priority)
                    .FirstOrDefault(c => !string.IsNullOrWhiteSpace(c.Href));

                if (next?.Href is null)
                {
                    return new DownloadAutomationOutcome
                    {
                        Success = false,
                        FinalStatus = DownloadStatus.Failed,
                        ErrorKind = DiagnosticErrorKind.NotFound,
                        Message = "На странице не найдена кнопка загрузки. Откройте страницу в браузере вручную.",
                        Log = log
                    };
                }

                referer = finalUrl;
                current = next.Href;
            }

            return new DownloadAutomationOutcome
            {
                Success = false,
                FinalStatus = DownloadStatus.Failed,
                ErrorKind = DiagnosticErrorKind.Unknown,
                Message = "Превышено число шагов обработки страницы.",
                Log = log
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new DownloadAutomationOutcome
            {
                Success = false,
                FinalStatus = DownloadStatus.Failed,
                ErrorKind = ex is TaskCanceledException ? DiagnosticErrorKind.Timeout : DiagnosticErrorKind.Network,
                Message = $"Ошибка обработки страницы: {ex.Message}",
                Log = log
            };
        }
    }
}
