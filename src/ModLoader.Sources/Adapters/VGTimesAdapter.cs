using ModLoader.Core.Models;
using ModLoader.Sources.Parsing;

namespace ModLoader.Sources.Adapters;

/// <summary>Adapter for https://vgtimes.ru/games/beamng.drive/files/mods-skins/.</summary>
public sealed class VGTimesAdapter : SourceAdapterBase
{
    public const string Id = VGTimesParser.SourceId;

    public VGTimesAdapter(SourceDefinition definition, HttpClient http)
        : base(definition, http)
    {
    }

    protected override async Task<SourceFetchResult> FetchCatalogCoreAsync(int page, CancellationToken cancellationToken)
    {
        var pageUri = VGTimesParser.BuildPageUrl(Definition.FirstPageUri, page);
        var html = await GetHtmlAsync(pageUri, cancellationToken).ConfigureAwait(false);
        var parsed = VGTimesParser.ParseCatalog(html, pageUri, DateTimeOffset.UtcNow);

        var message = parsed.Items.Count == 0
            ? "Страница загружена, но материалы не найдены. Возможно, изменилась структура сайта."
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
        var details = VGTimesParser.ParseDetails(html);

        return item with
        {
            Author = details.Author ?? item.Author,
            DownloadUrl = details.DownloadUrl ?? item.DownloadUrl
        };
    }
}
