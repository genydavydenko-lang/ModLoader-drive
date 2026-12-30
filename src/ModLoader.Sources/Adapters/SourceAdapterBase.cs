using System.Diagnostics;
using ModLoader.Core.Abstractions;
using ModLoader.Core.Models;
using ModLoader.Core.Search;
using ModLoader.Sources.Http;

namespace ModLoader.Sources.Adapters;

/// <summary>
/// Base class of all source adapters. It owns the HTTP call, error classification,
/// cancellation handling, default search and download info, so each adapter only
/// contains site-specific code.
/// </summary>
public abstract class SourceAdapterBase : IModSource
{
    protected HttpClient Http { get; }

    protected SourceAdapterBase(SourceDefinition definition, HttpClient http)
    {
        Definition = definition;
        Http = http;
    }

    public SourceDefinition Definition { get; }

    public async Task<SourceCheckResult> CheckAsync(CancellationToken cancellationToken = default)
    {
        var stopwatch = Stopwatch.StartNew();
        var result = await FetchCatalogAsync(1, cancellationToken).ConfigureAwait(false);
        stopwatch.Stop();

        var message = result.Success
            ? $"Доступен. Материалов на странице: {result.Items.Count}"
            : result.Message;

        return new SourceCheckResult
        {
            SourceId = Definition.Id,
            Health = result.Success ? SourceHealth.Ok : result.Health,
            Message = message,
            Elapsed = stopwatch.Elapsed
        };
    }

    public async Task<SourceFetchResult> FetchCatalogAsync(int page, CancellationToken cancellationToken = default)
    {
        if (page < 1)
        {
            page = 1;
        }

        try
        {
            return await FetchCatalogCoreAsync(page, cancellationToken).ConfigureAwait(false);
        }
        catch (SourceRequestException ex)
        {
            return SourceFetchResult.Failed(Definition.Id, ex.Health, ex.Message, page);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return SourceFetchResult.Failed(Definition.Id, SourceHealth.Error, "Истекло время ожидания ответа сайта.", page);
        }
        catch (HttpRequestException ex)
        {
            return SourceFetchResult.Failed(Definition.Id, SourceHealth.Error, $"Сетевая ошибка: {ex.Message}", page);
        }
        catch (Exception ex)
        {
            return SourceFetchResult.Failed(Definition.Id, SourceHealth.Error, $"Ошибка обработки данных: {ex.Message}", page);
        }
    }

    public async Task<ModItem> EnrichAsync(ModItem item, CancellationToken cancellationToken = default)
    {
        try
        {
            var enriched = await EnrichCoreAsync(item, cancellationToken).ConfigureAwait(false);
            return enriched ?? item;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // The page stays usable with the data from the catalog list.
            return item;
        }
    }

    /// <summary>
    /// Default remote search: reads the first catalog page and ranks it with the smart matcher.
    /// Sites with a dedicated search URL can override this method.
    /// </summary>
    public virtual async Task<SourceSearchResult> SearchAsync(string query, int limit = 30, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return new SourceSearchResult { SourceId = Definition.Id, Success = true, Supported = true, Items = Array.Empty<ModItem>() };
        }

        try
        {
            var page = await FetchCatalogAsync(1, cancellationToken).ConfigureAwait(false);
            if (!page.Success)
            {
                return new SourceSearchResult
                {
                    SourceId = Definition.Id,
                    Success = false,
                    Supported = true,
                    Message = page.Message,
                    Items = Array.Empty<ModItem>()
                };
            }

            var ranked = SmartMatcher.Rank(page.Items, query, limit).Select(s => s.Item).ToList();
            return new SourceSearchResult
            {
                SourceId = Definition.Id,
                Success = true,
                Supported = true,
                Message = ranked.Count == 0 ? "На первой странице сайта совпадений нет." : null,
                Items = ranked
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new SourceSearchResult
            {
                SourceId = Definition.Id,
                Success = false,
                Supported = true,
                Message = ex.Message,
                Items = Array.Empty<ModItem>()
            };
        }
    }

    /// <summary>Per-source download entry point. Direct file links are reported as such.</summary>
    public virtual SourceDownloadInfo GetDownloadInfo(ModItem item)
    {
        var startUrl = item.EffectiveDownloadUrl;
        return new SourceDownloadInfo
        {
            SourceId = Definition.Id,
            StartUrl = startUrl,
            PageUrl = item.Url,
            IsDirectFile = SourceHttpClientFactory.IsDirectFileUrl(startUrl),
            FileNameHint = FileNameFromUrl(startUrl) ?? FileNameFromUrl(item.Url)
        };
    }

    protected static string? FileNameFromUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return null;
        }

        var name = Path.GetFileName(uri.LocalPath);
        return string.IsNullOrWhiteSpace(name) ? null : Uri.UnescapeDataString(name);
    }

    protected abstract Task<SourceFetchResult> FetchCatalogCoreAsync(int page, CancellationToken cancellationToken);

    protected abstract Task<ModItem> EnrichCoreAsync(ModItem item, CancellationToken cancellationToken);

    /// <summary>Downloads a page and returns its HTML. Non-success responses become <see cref="SourceRequestException"/>.</summary>
    protected async Task<string> GetHtmlAsync(Uri uri, CancellationToken cancellationToken)
    {
        using var response = await Http.GetAsync(uri, HttpCompletionOption.ResponseContentRead, cancellationToken).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        var status = (int)response.StatusCode;

        if (!response.IsSuccessStatusCode)
        {
            var kind = BlockDetection.Classify(status, body);
            if (kind is DiagnosticErrorKind.Cloudflare or DiagnosticErrorKind.Captcha or DiagnosticErrorKind.Http403 or DiagnosticErrorKind.Http429)
            {
                var health = kind is DiagnosticErrorKind.Http429 or DiagnosticErrorKind.Http403 ? SourceHealth.Blocked : SourceHealth.Blocked;
                var message = kind is DiagnosticErrorKind.Http403 or DiagnosticErrorKind.Http429
                    ? $"Сайт отклонил автоматический запрос (HTTP {status}). {BlockDetection.Describe(kind)} Откройте сайт в браузере."
                    : $"Сайт вернул страницу проверки браузера (HTTP {status}, CAPTCHA/Cloudflare). Автоматический доступ остановлен.";
                throw new SourceRequestException(health, message, errorKind: kind);
            }

            throw new SourceRequestException(SourceHealth.Error, $"Сайт вернул ошибку HTTP {status}.", errorKind: DiagnosticErrorKind.HttpError);
        }

        var blockedKind = BlockDetection.Classify(status, body);
        if (blockedKind is DiagnosticErrorKind.Cloudflare or DiagnosticErrorKind.Captcha)
        {
            throw new SourceRequestException(
                SourceHealth.Blocked,
                BlockDetection.Describe(blockedKind) + " Автоматический доступ остановлен.",
                errorKind: blockedKind);
        }

        return body;
    }
}
