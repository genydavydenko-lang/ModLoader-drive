using ModLoader.Core.Abstractions;
using ModLoader.Core.Models;

namespace ModLoader.Catalog;

/// <summary>
/// Aggregates modifications of all sources into one catalog.
/// Items are keyed by (source id, external id), so equal titles from different sites stay separate.
/// </summary>
public sealed class CatalogService : ICatalogService
{
    private readonly ISourceRegistry _registry;
    private readonly IReadOnlyList<IModSource> _adapters;
    private readonly ICatalogRepository _catalog;
    private readonly ISourceStateRepository _states;

    public CatalogService(
        ISourceRegistry registry,
        IEnumerable<IModSource> adapters,
        ICatalogRepository catalog,
        ISourceStateRepository states)
    {
        _registry = registry;
        _adapters = adapters.ToList();
        _catalog = catalog;
        _states = states;
    }

    public IReadOnlyList<IModSource> GetAdapters() => _adapters;

    public async Task<CatalogRefreshSummary> RefreshAsync(
        AppSettings settings,
        IProgress<SourceRefreshProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var pages = Math.Clamp(settings.CatalogPagesPerSource, 1, AppSettings.MaxCatalogPagesPerSource);
        var enabled = _adapters
            .Where(a => settings.IsSourceEnabled(a.Definition.Id, a.Definition.Enabled))
            .ToList();

        // Every source runs in its own task, so one slow or failing site does not stop the others.
        var tasks = enabled.Select(source => RefreshSourceAsync(source, pages, progress, cancellationToken));
        var results = await Task.WhenAll(tasks).ConfigureAwait(false);

        return new CatalogRefreshSummary
        {
            Results = results,
            CompletedAt = DateTimeOffset.UtcNow
        };
    }

    private async Task<SourceFetchResult> RefreshSourceAsync(
        IModSource source,
        int pages,
        IProgress<SourceRefreshProgress>? progress,
        CancellationToken cancellationToken)
    {
        var sourceId = source.Definition.Id;
        SourceFetchResult last = SourceFetchResult.Failed(sourceId, SourceHealth.Error, "Источник не отвечает.");
        var collected = new Dictionary<string, ModItem>(StringComparer.OrdinalIgnoreCase);
        var anySuccess = false;
        var completedAllPages = true;

        try
        {
            for (var page = 1; page <= pages; page++)
            {
                var result = await source.FetchCatalogAsync(page, cancellationToken).ConfigureAwait(false);
                last = result;

                if (!result.Success)
                {
                    completedAllPages = false;
                    if (!anySuccess)
                    {
                        await SaveStateAsync(source, result.Health, result.Message, null, cancellationToken).ConfigureAwait(false);
                        progress?.Report(new SourceRefreshProgress { SourceId = sourceId, SourceName = source.Definition.Name, Result = result });
                        return result;
                    }

                    break;
                }

                anySuccess = true;
                foreach (var item in result.Items)
                {
                    collected.TryAdd(item.Key, item);
                }

                if (!result.HasNextPage)
                {
                    break;
                }
            }

            var items = collected.Values.ToList();
            await _catalog.ReplaceSourceItemsAsync(sourceId, items, cancellationToken).ConfigureAwait(false);

            var message = completedAllPages
                ? $"Загружено материалов: {items.Count}"
                : $"Загружено материалов: {items.Count}. Не все страницы загружены: {last.Message}";
            await SaveStateAsync(source, SourceHealth.Ok, message, items.Count, cancellationToken).ConfigureAwait(false);

            var final = new SourceFetchResult
            {
                SourceId = sourceId,
                Success = true,
                Health = SourceHealth.Ok,
                Message = message,
                Items = items,
                Page = last.Page,
                HasNextPage = last.HasNextPage
            };
            progress?.Report(new SourceRefreshProgress { SourceId = sourceId, SourceName = source.Definition.Name, Result = final });
            return final;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            var failed = SourceFetchResult.Failed(sourceId, SourceHealth.Error, $"Ошибка обновления: {ex.Message}");
            try
            {
                await SaveStateAsync(source, SourceHealth.Error, failed.Message, null, CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
                // State saving must not hide the original error.
            }

            progress?.Report(new SourceRefreshProgress { SourceId = sourceId, SourceName = source.Definition.Name, Result = failed });
            return failed;
        }
    }

    private async Task SaveStateAsync(
        IModSource source,
        SourceHealth health,
        string? message,
        int? itemCount,
        CancellationToken cancellationToken)
    {
        var existing = await _states.GetAsync(source.Definition.Id, cancellationToken).ConfigureAwait(false);
        var cachedCount = itemCount ?? existing?.ItemCount ?? 0;
        await _states.SaveAsync(new SourceState
        {
            SourceId = source.Definition.Id,
            Health = health,
            Message = message,
            LastCheckedAt = DateTimeOffset.UtcNow,
            ItemCount = cachedCount
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<SourceCheckResult> CheckSourceAsync(string sourceId, CancellationToken cancellationToken = default)
    {
        var adapter = _adapters.FirstOrDefault(a => string.Equals(a.Definition.Id, sourceId, StringComparison.OrdinalIgnoreCase));
        if (adapter is null)
        {
            return new SourceCheckResult
            {
                SourceId = sourceId,
                Health = SourceHealth.Error,
                Message = "Для этого источника нет адаптера."
            };
        }

        var result = await adapter.CheckAsync(cancellationToken).ConfigureAwait(false);

        if (result.Health is SourceHealth.Ok or SourceHealth.Degraded)
        {
            var existing = await _states.GetAsync(sourceId, cancellationToken).ConfigureAwait(false);
            await _states.SaveAsync(new SourceState
            {
                SourceId = sourceId,
                Health = result.Health,
                Message = result.Message,
                LastCheckedAt = DateTimeOffset.UtcNow,
                ItemCount = existing?.ItemCount ?? 0
            }, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await SaveStateAsync(adapter, result.Health, result.Message, null, cancellationToken).ConfigureAwait(false);
        }

        return result;
    }

    public async Task<CatalogResult> QueryAsync(CatalogQuery query, CancellationToken cancellationToken = default)
    {
        var all = await _catalog.GetAllAsync(cancellationToken).ConfigureAwait(false);
        var countBySource = all
            .GroupBy(i => i.SourceId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

        IEnumerable<ModItem> filtered = all;

        if (query.SourceIds is { Count: > 0 })
        {
            filtered = filtered.Where(i => query.SourceIds.Contains(i.SourceId));
        }

        var search = query.SearchText?.Trim();
        if (!string.IsNullOrEmpty(search))
        {
            filtered = filtered.Where(i =>
                i.Title.Contains(search, StringComparison.CurrentCultureIgnoreCase) ||
                (i.Author?.Contains(search, StringComparison.CurrentCultureIgnoreCase) ?? false) ||
                (i.Description?.Contains(search, StringComparison.CurrentCultureIgnoreCase) ?? false));
        }

        var ordered = query.Sort switch
        {
            CatalogSort.TitleDescending => filtered
                .OrderByDescending(i => i.Title, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(i => i.SourceId, StringComparer.OrdinalIgnoreCase),
            CatalogSort.Source => filtered
                .OrderBy(i => SourceDisplayName(i.SourceId), StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(i => i.Title, StringComparer.CurrentCultureIgnoreCase),
            CatalogSort.DownloadsDescending => filtered
                .OrderByDescending(i => i.Downloads ?? -1)
                .ThenBy(i => i.Title, StringComparer.CurrentCultureIgnoreCase),
            CatalogSort.RecentlyFetched => filtered
                .OrderByDescending(i => i.FetchedAt)
                .ThenBy(i => i.Title, StringComparer.CurrentCultureIgnoreCase),
            _ => filtered
                .OrderBy(i => i.Title, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(i => i.SourceId, StringComparer.OrdinalIgnoreCase)
        };

        return new CatalogResult
        {
            Items = ordered.ToList(),
            TotalCached = all.Count,
            CountBySource = countBySource
        };
    }

    public async Task<IReadOnlyList<SourceOverview>> GetSourcesAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        var states = (await _states.GetAllAsync(cancellationToken).ConfigureAwait(false))
            .ToDictionary(s => s.SourceId, StringComparer.OrdinalIgnoreCase);
        var counts = await _catalog.CountBySourceAsync(cancellationToken).ConfigureAwait(false);

        var list = new List<SourceOverview>();
        foreach (var definition in _registry.Sources)
        {
            var hasAdapter = _adapters.Any(a => string.Equals(a.Definition.Id, definition.Id, StringComparison.OrdinalIgnoreCase));
            states.TryGetValue(definition.Id, out var state);
            counts.TryGetValue(definition.Id, out var cachedCount);

            list.Add(new SourceOverview
            {
                Definition = definition,
                State = state ?? new SourceState { SourceId = definition.Id },
                Enabled = settings.IsSourceEnabled(definition.Id, definition.Enabled),
                HasAdapter = hasAdapter,
                CachedItemCount = cachedCount
            });
        }

        return list;
    }

    public Task<IReadOnlyList<ModItem>> GetRecentAsync(int count, CancellationToken cancellationToken = default) =>
        _catalog.GetRecentAsync(count, cancellationToken);

    public async Task<ModItem> EnrichAsync(ModItem item, CancellationToken cancellationToken = default)
    {
        var adapter = _adapters.FirstOrDefault(a => string.Equals(a.Definition.Id, item.SourceId, StringComparison.OrdinalIgnoreCase));
        if (adapter is null)
        {
            return item;
        }

        var enriched = await adapter.EnrichAsync(item, cancellationToken).ConfigureAwait(false);
        if (!string.Equals(enriched.DownloadUrl, item.DownloadUrl, StringComparison.Ordinal) ||
            !string.Equals(enriched.Author, item.Author, StringComparison.Ordinal))
        {
            await _catalog.UpsertAsync(enriched, cancellationToken).ConfigureAwait(false);
        }

        return enriched;
    }

    private string SourceDisplayName(string sourceId) =>
        _registry.Find(sourceId)?.Name ?? sourceId;
}
