using ModLoader.Core.Models;
using ModLoader.Sources.Parsing;

namespace ModLoader.Sources.Adapters;

/// <summary>
/// Adapter for https://www.modland.net/beamng.drive-mods/search/r/t.
/// The site can refuse automated access with a Cloudflare firewall (HTTP 403).
/// In that case the adapter reports <see cref="SourceHealth.Blocked"/> and does not try to bypass the protection.
/// </summary>
public sealed class ModLandAdapter : SourceAdapterBase
{
    public const string Id = ModLandParser.SourceId;

    public ModLandAdapter(SourceDefinition definition, HttpClient http)
        : base(definition, http)
    {
    }

    protected override async Task<SourceFetchResult> FetchCatalogCoreAsync(int page, CancellationToken cancellationToken)
    {
        var pageUri = ModLandParser.BuildPageUrl(Definition.FirstPageUri, page);
        var html = await GetHtmlAsync(pageUri, cancellationToken).ConfigureAwait(false);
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

    protected override async Task<ModItem> EnrichCoreAsync(ModItem item, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(item.Url))
        {
            return item;
        }

        var html = await GetHtmlAsync(new Uri(item.Url), cancellationToken).ConfigureAwait(false);
        var details = ModLandParser.ParseDetails(html);

        return item with
        {
            Author = details.Author ?? item.Author,
            DownloadUrl = details.DownloadUrl ?? item.DownloadUrl
        };
    }
}
