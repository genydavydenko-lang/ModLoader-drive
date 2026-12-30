using ModLoader.Automation;
using ModLoader.Core.Models;
using ModLoader.Sources.Http;
using ModLoader.Sources.Parsing;

namespace ModLoader.Sources.Adapters;

/// <summary>
/// Adapter for https://www.modland.net/beamng.drive-mods/search/r/t.
/// If plain HTTP is blocked, the adapter retries page retrieval in the app-managed Chromium.
/// CAPTCHA/Cloudflare challenges are reported as blocked and are never bypassed.
/// </summary>
public sealed class ModLandAdapter : SourceAdapterBase
{
    public const string Id = ModLandParser.SourceId;

    private readonly Func<Uri, CancellationToken, Task<string>>? _browserHtmlFetcher;

    public ModLandAdapter(
        SourceDefinition definition,
        HttpClient http,
        Func<Uri, CancellationToken, Task<string>>? browserHtmlFetcher = null)
        : base(definition, http)
    {
        _browserHtmlFetcher = browserHtmlFetcher;
    }

    protected override async Task<SourceFetchResult> FetchCatalogCoreAsync(int page, CancellationToken cancellationToken)
    {
        var pageUri = ModLandParser.BuildPageUrl(Definition.FirstPageUri, page);
        var html = await GetModLandHtmlAsync(pageUri, cancellationToken).ConfigureAwait(false);
        var parsed = ModLandParser.ParseCatalog(html, pageUri, DateTimeOffset.UtcNow);

        var message = parsed.Items.Count == 0
            ? "Страница загружена, но материалы не найдены: структура сайта отличается от ожидаемой."
            : null;

        return new SourceFetchResult
        {
            SourceId = Definition.Id,
            Success = parsed.Items.Count > 0,
            Health = parsed.Items.Count > 0 ? SourceHealth.Ok : SourceHealth.Degraded,
            Message = message,
            Items = parsed.Items,
            Page = page,
            HasNextPage = parsed.HasNextPage
        };
    }

    private async Task<string> GetModLandHtmlAsync(Uri uri, CancellationToken cancellationToken)
    {
        try
        {
            return await GetHtmlAsync(uri, cancellationToken).ConfigureAwait(false);
        }
        catch (SourceRequestException ex) when (ex.Health == SourceHealth.Blocked && _browserHtmlFetcher is not null)
        {
            try
            {
                return await _browserHtmlFetcher(uri, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception browserException)
            {
                throw new SourceRequestException(
                    SourceHealth.Blocked,
                    $"ModLand отклонил HTTP-запрос, а Chromium не смог получить страницу: {browserException.Message}",
                    errorKind: DiagnosticErrorKind.Cloudflare);
            }
        }
    }

    protected override async Task<ModItem> EnrichCoreAsync(ModItem item, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(item.Url))
        {
            return item;
        }

        var html = await GetModLandHtmlAsync(new Uri(item.Url), cancellationToken).ConfigureAwait(false);
        var details = ModLandParser.ParseDetails(html);

        return details.Apply(item);
    }
}
