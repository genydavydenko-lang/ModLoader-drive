using System.Diagnostics;
using ModLoader.Core.Abstractions;
using ModLoader.Core.Models;
using ModLoader.Sources.Http;

namespace ModLoader.Sources.Adapters;

/// <summary>
/// Base class of all source adapters. It owns the HTTP call, error classification
/// and cancellation handling, so each adapter only contains site-specific code.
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
            if (BlockDetection.IsBlocked(status, body))
            {
                throw new SourceRequestException(
                    SourceHealth.Blocked,
                    $"Сайт отклонил автоматический запрос (HTTP {status}). Доступ ограничен защитой сайта; откройте сайт в браузере.");
            }

            throw new SourceRequestException(SourceHealth.Error, $"Сайт вернул ошибку HTTP {status}.");
        }

        if (BlockDetection.IsBlocked(status, body))
        {
            throw new SourceRequestException(
                SourceHealth.Blocked,
                "Сайт вернул страницу проверки браузера (CAPTCHA/Cloudflare). Автоматический доступ остановлен.");
        }

        return body;
    }
}
