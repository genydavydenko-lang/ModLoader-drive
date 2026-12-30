using System.Diagnostics;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using ModLoader.Core.Abstractions;
using ModLoader.Core.Models;
using ModLoader.Sources.Http;

namespace ModLoader.Sources.Diagnostics;

/// <summary>
/// Runs a step-by-step diagnostic of one source: DNS, TLS, HTTP status and response time,
/// parser and item count, and accessibility of the download page. It never bypasses
/// Cloudflare or CAPTCHA: such pages are classified and reported.
/// </summary>
public sealed class SourceDiagnosticsService
{
    private static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(10);

    public async Task<SourceDiagnosticReport> DiagnoseAsync(
        SourceDefinition definition,
        IModSource? adapter,
        CancellationToken cancellationToken = default)
    {
        var steps = new List<DiagnosticStep>();
        var uri = definition.FirstPageUri;
        var host = uri.Host;

        bool dnsOk = false, tlsOk = false, httpOk = false, parserOk = false;
        int? statusCode = null;
        long elapsedMs = 0;
        var itemsFound = 0;
        var hasNext = false;
        var downloadChecked = false;
        var downloadReachable = false;
        string? downloadUrl = null;
        var errorKind = DiagnosticErrorKind.None;
        var summary = string.Empty;

        // 1. DNS
        try
        {
            using var dnsCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            dnsCts.CancelAfter(TimeSpan.FromSeconds(8));
            var addresses = await System.Net.Dns.GetHostAddressesAsync(host, dnsCts.Token).ConfigureAwait(false);
            dnsOk = addresses.Length > 0;
            steps.Add(new DiagnosticStep
            {
                Name = "DNS",
                Passed = dnsOk,
                Detail = dnsOk ? $"Найдено адресов: {addresses.Length} ({addresses[0]})" : "Адреса не найдены"
            });
            if (!dnsOk)
            {
                errorKind = DiagnosticErrorKind.Dns;
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            steps.Add(new DiagnosticStep { Name = "DNS", Passed = false, Detail = "Тайм-аут DNS" });
            errorKind = DiagnosticErrorKind.Dns;
        }
        catch (Exception ex)
        {
            steps.Add(new DiagnosticStep { Name = "DNS", Passed = false, Detail = ex.Message });
            errorKind = DiagnosticErrorKind.Dns;
        }

        // 2. TLS
        if (dnsOk)
        {
            try
            {
                using var tcp = new TcpClient();
                using var tlsCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                tlsCts.CancelAfter(StepTimeout);
                await tcp.ConnectAsync(host, uri.Port, tlsCts.Token).ConfigureAwait(false);
                await using var ssl = new SslStream(tcp.GetStream(), leaveInnerStreamOpen: false);
                await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                {
                    TargetHost = host,
                    EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13
                }, tlsCts.Token).ConfigureAwait(false);
                tlsOk = ssl.IsAuthenticated && ssl.IsEncrypted;
                steps.Add(new DiagnosticStep
                {
                    Name = "TLS",
                    Passed = tlsOk,
                    Detail = tlsOk ? $"Сертификат: {ssl.RemoteCertificate?.Subject}" : "Соединение не зашифровано"
                });
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                steps.Add(new DiagnosticStep { Name = "TLS", Passed = false, Detail = "Тайм-аут TLS-соединения" });
                errorKind = errorKind == DiagnosticErrorKind.None ? DiagnosticErrorKind.Timeout : errorKind;
            }
            catch (AuthenticationException ex)
            {
                steps.Add(new DiagnosticStep { Name = "TLS", Passed = false, Detail = ex.Message });
                errorKind = DiagnosticErrorKind.Tls;
            }
            catch (Exception ex)
            {
                steps.Add(new DiagnosticStep { Name = "TLS", Passed = false, Detail = ex.Message });
                if (errorKind == DiagnosticErrorKind.None)
                {
                    errorKind = DiagnosticErrorKind.Network;
                }
            }
        }
        else
        {
            steps.Add(new DiagnosticStep { Name = "TLS", Passed = false, Detail = "Пропущено: DNS не разрешён" });
        }

        // 3. HTTP status and response time
        if (dnsOk && tlsOk)
        {
            try
            {
                using var http = SourceHttpClientFactory.Create(TimeSpan.FromSeconds(12));
                var sw = Stopwatch.StartNew();
                using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseContentRead, cancellationToken).ConfigureAwait(false);
                sw.Stop();
                elapsedMs = (long)sw.Elapsed.TotalMilliseconds;
                statusCode = (int)response.StatusCode;
                var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                httpOk = response.IsSuccessStatusCode;

                var blockKind = BlockDetection.Classify(statusCode.Value, body);
                if (blockKind is DiagnosticErrorKind.Cloudflare or DiagnosticErrorKind.Captcha or DiagnosticErrorKind.Http403 or DiagnosticErrorKind.Http429)
                {
                    httpOk = false;
                    errorKind = blockKind;
                    steps.Add(new DiagnosticStep
                    {
                        Name = "HTTP",
                        Passed = false,
                        Detail = $"HTTP {statusCode} за {elapsedMs} мс — {BlockDetection.Describe(blockKind)}"
                    });
                }
                else
                {
                    steps.Add(new DiagnosticStep
                    {
                        Name = "HTTP",
                        Passed = httpOk,
                        Detail = $"HTTP {statusCode} за {elapsedMs} мс"
                    });
                    if (!httpOk && errorKind == DiagnosticErrorKind.None)
                    {
                        errorKind = DiagnosticErrorKind.HttpError;
                    }
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                steps.Add(new DiagnosticStep { Name = "HTTP", Passed = false, Detail = "Тайм-аут ответа сервера" });
                errorKind = errorKind == DiagnosticErrorKind.None ? DiagnosticErrorKind.Timeout : errorKind;
            }
            catch (HttpRequestException ex)
            {
                steps.Add(new DiagnosticStep { Name = "HTTP", Passed = false, Detail = $"Сетевая ошибка: {ex.Message}" });
                if (errorKind == DiagnosticErrorKind.None)
                {
                    errorKind = ex.InnerException is SocketException ? DiagnosticErrorKind.Network : DiagnosticErrorKind.HttpError;
                }
            }
            catch (Exception ex)
            {
                steps.Add(new DiagnosticStep { Name = "HTTP", Passed = false, Detail = ex.Message });
                if (errorKind == DiagnosticErrorKind.None)
                {
                    errorKind = DiagnosticErrorKind.Unknown;
                }
            }
        }
        else
        {
            steps.Add(new DiagnosticStep { Name = "HTTP", Passed = false, Detail = "Пропущено: нет соединения" });
        }

        // 4. Adapter, parser and item count
        if (adapter is not null && cancellationToken.IsCancellationRequested == false)
        {
            try
            {
                var fetch = await adapter.FetchCatalogAsync(1, cancellationToken).ConfigureAwait(false);
                itemsFound = fetch.Items.Count;
                hasNext = fetch.HasNextPage;
                parserOk = fetch.Success && itemsFound > 0;

                if (parserOk)
                {
                    steps.Add(new DiagnosticStep
                    {
                        Name = "HTML-парсер",
                        Passed = true,
                        Detail = $"Найдено модов: {itemsFound}; есть следующая страница: {(hasNext ? "да" : "нет")}"
                    });
                    if (errorKind is DiagnosticErrorKind.Http403 or DiagnosticErrorKind.Http429 or DiagnosticErrorKind.Cloudflare or DiagnosticErrorKind.Captcha)
                    {
                        errorKind = DiagnosticErrorKind.None;
                    }
                }
                else
                {
                    var kind = fetch.Health switch
                    {
                        SourceHealth.Blocked => GuessBlockKind(fetch.Message),
                        SourceHealth.Degraded => httpOk ? DiagnosticErrorKind.HtmlChanged : errorKind,
                        _ => errorKind == DiagnosticErrorKind.None ? DiagnosticErrorKind.ParserError : errorKind
                    };
                    if (kind == DiagnosticErrorKind.None)
                    {
                        kind = DiagnosticErrorKind.NoResults;
                    }

                    errorKind = kind;
                    steps.Add(new DiagnosticStep
                    {
                        Name = "HTML-парсер",
                        Passed = false,
                        Detail = fetch.Message ?? "Материалы не найдены"
                    });
                }

                // 5. Download page reachability of the first item.
                if (fetch.Items.Count > 0)
                {
                    downloadChecked = true;
                    var first = fetch.Items[0];
                    try
                    {
                        using var enrichCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                        enrichCts.CancelAfter(TimeSpan.FromSeconds(12));
                        var enriched = await adapter.EnrichAsync(first, enrichCts.Token).ConfigureAwait(false);
                        downloadUrl = enriched.DownloadUrl;
                        downloadReachable = !string.IsNullOrWhiteSpace(enriched.DownloadUrl) &&
                                            !string.Equals(enriched.DownloadUrl, enriched.Url, StringComparison.OrdinalIgnoreCase);
                        if (!downloadReachable && !string.IsNullOrWhiteSpace(first.Url))
                        {
                            // Fallback: the modification page itself starts the download flow.
                            downloadUrl = first.Url;
                            downloadReachable = true;
                        }

                        steps.Add(new DiagnosticStep
                        {
                            Name = "Переход к загрузке",
                            Passed = downloadReachable,
                            Detail = downloadReachable
                                ? $"Ссылка найдена: {downloadUrl}"
                                : "Прямая ссылка на скачивание не найдена"
                        });
                    }
                    catch (Exception ex)
                    {
                        steps.Add(new DiagnosticStep
                        {
                            Name = "Переход к загрузке",
                            Passed = false,
                            Detail = ex.Message
                        });
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                parserOk = false;
                errorKind = DiagnosticErrorKind.ParserError;
                steps.Add(new DiagnosticStep { Name = "HTML-парсер", Passed = false, Detail = $"Ошибка парсера: {ex.Message}" });
            }
        }
        else
        {
            steps.Add(new DiagnosticStep { Name = "HTML-парсер", Passed = false, Detail = "Для источника нет адаптера" });
            if (errorKind == DiagnosticErrorKind.None)
            {
                errorKind = DiagnosticErrorKind.ParserError;
            }
        }

        var success = errorKind == DiagnosticErrorKind.None && parserOk;
        summary = success
            ? $"Источник доступен. Найдено модов: {itemsFound}, ответ за {elapsedMs} мс."
            : BuildSummary(errorKind, steps, elapsedMs);

        return new SourceDiagnosticReport
        {
            SourceId = definition.Id,
            SourceName = definition.Name,
            CatalogUrl = uri.AbsoluteUri,
            Success = success,
            ErrorKind = errorKind,
            Summary = summary,
            StatusCode = statusCode,
            ElapsedMs = elapsedMs,
            DnsOk = dnsOk,
            TlsOk = tlsOk,
            HttpOk = httpOk,
            ParserOk = parserOk,
            DownloadPageChecked = downloadChecked,
            DownloadPageReachable = downloadReachable,
            DownloadPageUrl = downloadUrl,
            ItemsFound = itemsFound,
            HasNextPage = hasNext,
            Steps = steps,
            CheckedAt = DateTimeOffset.UtcNow
        };
    }

    private static string BuildSummary(DiagnosticErrorKind kind, List<DiagnosticStep> steps, long elapsedMs)
    {
        var title = kind switch
        {
            DiagnosticErrorKind.Timeout => "Тайм-аут",
            DiagnosticErrorKind.Dns => "Ошибка DNS",
            DiagnosticErrorKind.Tls => "Ошибка TLS",
            DiagnosticErrorKind.Http403 => "HTTP 403",
            DiagnosticErrorKind.Http429 => "HTTP 429",
            DiagnosticErrorKind.Captcha => "CAPTCHA",
            DiagnosticErrorKind.Cloudflare => "Cloudflare",
            DiagnosticErrorKind.HtmlChanged => "Изменение HTML-разметки",
            DiagnosticErrorKind.ParserError => "Ошибка парсера",
            DiagnosticErrorKind.NoResults => "Отсутствие результатов",
            DiagnosticErrorKind.Network => "Сетевая ошибка",
            DiagnosticErrorKind.HttpError => "Ошибка HTTP",
            _ => "Ошибка"
        };

        var failed = steps.LastOrDefault(s => !s.Passed);
        return failed is null
            ? title
            : $"{title}: {failed.Detail} (ответ {elapsedMs} мс)";
    }

    private static DiagnosticErrorKind GuessBlockKind(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return DiagnosticErrorKind.Http403;
        }

        if (message.Contains("Cloudflare", StringComparison.OrdinalIgnoreCase))
        {
            return DiagnosticErrorKind.Cloudflare;
        }

        if (message.Contains("CAPTCHA", StringComparison.OrdinalIgnoreCase))
        {
            return DiagnosticErrorKind.Captcha;
        }

        if (message.Contains("429", StringComparison.Ordinal))
        {
            return DiagnosticErrorKind.Http429;
        }

        return DiagnosticErrorKind.Http403;
    }
}
