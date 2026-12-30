using ModLoader.Core.Abstractions;
using ModLoader.Core.Models;
using ModLoader.Core.Search;

namespace ModLoader.Catalog;

/// <summary>
/// Aggregates modifications of all sources into one catalog.
/// Items are keyed by (source id, external id), so equal titles from different sites stay separate
/// and repeated pages never create duplicates.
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
        var loadedPages = 0;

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
                        await SaveStateAsync(source, result.Health, result.Message, null, 0, false, cancellationToken).ConfigureAwait(false);
                        progress?.Report(new SourceRefreshProgress { SourceId = sourceId, SourceName = source.Definition.Name, Result = result });
                        return result;
                    }

                    break;
                }

                anySuccess = true;
                loadedPages = page;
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

            var canLoadMore = completedAllPages && last.HasNextPage;
            var message = completedAllPages
                ? $"Загружено материалов: {items.Count}"
                : $"Загружено материалов: {items.Count}. Не все страницы загружены: {last.Message}";
            await SaveStateAsync(source, SourceHealth.Ok, message, items.Count, loadedPages, canLoadMore, cancellationToken).ConfigureAwait(false);

            var final = new SourceFetchResult
            {
                SourceId = sourceId,
                Success = true,
                Health = SourceHealth.Ok,
                Message = message,
                Items = items,
                Page = last.Page,
                HasNextPage = canLoadMore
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
                await SaveStateAsync(source, SourceHealth.Error, failed.Message, null, 0, false, CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
                // State saving must not hide the original error.
            }

            progress?.Report(new SourceRefreshProgress { SourceId = sourceId, SourceName = source.Definition.Name, Result = failed });
            return failed;
        }
    }

    public async Task<CatalogNextPageResult> LoadNextPagesAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        var states = (await _states.GetAllAsync(cancellationToken).ConfigureAwait(false))
            .ToDictionary(s => s.SourceId, StringComparer.OrdinalIgnoreCase);

        var targets = new List<(IModSource Adapter, int NextPage)>();
        foreach (var adapter in _adapters)
        {
            var id = adapter.Definition.Id;
            if (!settings.IsSourceEnabled(id, adapter.Definition.Enabled))
            {
                continue;
            }

            if (!states.TryGetValue(id, out var state) || state.Health != SourceHealth.Ok)
            {
                continue;
            }

            if (state.LoadedPages <= 0)
            {
                // The cache was filled before paging existed: start from page 1.
                targets.Add((adapter, 1));
                continue;
            }

            if (!state.HasMorePages)
            {
                continue;
            }

            targets.Add((adapter, state.LoadedPages + 1));
        }

        if (targets.Count == 0)
        {
            return new CatalogNextPageResult
            {
                NewItems = 0,
                TotalCached = (await _catalog.CountBySourceAsync(cancellationToken).ConfigureAwait(false)).Values.Sum(),
                Message = "Все страницы источников загружены."
            };
        }

        var tasks = targets.Select(t => LoadPageForSourceAsync(t.Adapter, t.NextPage, cancellationToken));
        var results = await Task.WhenAll(tasks).ConfigureAwait(false);

        // Upsert all received items in one transaction; existing (source, id) keys stay single rows.
        var newItems = results.Where(r => r.Success).SelectMany(r => r.Items).ToList();
        if (newItems.Count > 0)
        {
            await _catalog.UpsertManyAsync(newItems, cancellationToken).ConfigureAwait(false);
        }

        var progressList = new List<SourcePageProgress>();
        foreach (var result in results)
        {
            var adapter = targets.First(t => t.Adapter.Definition.Id == result.SourceId).Adapter;
            var existing = await _states.GetAsync(result.SourceId, cancellationToken).ConfigureAwait(false);
            var counts = await _catalog.CountBySourceAsync(cancellationToken).ConfigureAwait(false);
            counts.TryGetValue(result.SourceId, out var cachedCount);

            if (result.Success)
            {
                await _states.SaveAsync(new SourceState
                {
                    SourceId = result.SourceId,
                    Health = SourceHealth.Ok,
                    Message = $"Страница {result.Page}: материалов — {result.Items.Count}",
                    LastCheckedAt = DateTimeOffset.UtcNow,
                    ItemCount = cachedCount,
                    LoadedPages = result.Page,
                    HasMorePages = result.HasNextPage
                }, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                // A failed page stops further scrolling for this source but keeps the loaded items.
                await _states.SaveAsync(new SourceState
                {
                    SourceId = result.SourceId,
                    Health = result.Health == SourceHealth.Ok ? SourceHealth.Error : result.Health,
                    Message = $"Ошибка загрузки страницы {result.Page}: {result.Message}",
                    LastCheckedAt = DateTimeOffset.UtcNow,
                    ItemCount = cachedCount,
                    LoadedPages = existing?.LoadedPages ?? 0,
                    HasMorePages = false
                }, cancellationToken).ConfigureAwait(false);
            }

            progressList.Add(new SourcePageProgress
            {
                SourceId = result.SourceId,
                SourceName = adapter.Definition.Name,
                Page = result.Page,
                Success = result.Success,
                HasNextPage = result.Success && result.HasNextPage,
                ItemsReceived = result.Items.Count,
                Message = result.Message,
                Health = result.Health
            });
        }

        var totalCached = (await _catalog.CountBySourceAsync(cancellationToken).ConfigureAwait(false)).Values.Sum();
        var failedPages = progressList.Where(p => !p.Success).ToList();

        return new CatalogNextPageResult
        {
            Results = progressList,
            NewItems = newItems.Count,
            TotalCached = totalCached,
            Message = progressList.Count == 0
                ? "Все страницы источников загружены."
                : failedPages.Count > 0
                    ? $"Не удалось загрузить страницы: {string.Join("; ", failedPages.Select(f => $"{f.SourceName}: {f.Message}"))}"
                    : $"Загружено страниц: {progressList.Count}; получено материалов: {newItems.Count}."
        };
    }

    private async Task<(string SourceId, int Page, bool Success, bool HasNextPage, SourceHealth Health, string? Message, IReadOnlyList<ModItem> Items)> LoadPageForSourceAsync(
        IModSource adapter,
        int page,
        CancellationToken cancellationToken)
    {
        try
        {
            var result = await adapter.FetchCatalogAsync(page, cancellationToken).ConfigureAwait(false);
            return (adapter.Definition.Id, page, result.Success, result.HasNextPage, result.Health, result.Message, result.Items);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return (adapter.Definition.Id, page, false, false, SourceHealth.Error, ex.Message, Array.Empty<ModItem>());
        }
    }

    private async Task SaveStateAsync(
        IModSource source,
        SourceHealth health,
        string? message,
        int? itemCount,
        int loadedPages,
        bool hasMore,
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
            ItemCount = cachedCount,
            LoadedPages = loadedPages,
            HasMorePages = hasMore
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
        var existing = await _states.GetAsync(sourceId, cancellationToken).ConfigureAwait(false);

        if (result.Health is SourceHealth.Ok or SourceHealth.Degraded)
        {
            await _states.SaveAsync(new SourceState
            {
                SourceId = sourceId,
                Health = result.Health,
                Message = result.Message,
                LastCheckedAt = DateTimeOffset.UtcNow,
                ItemCount = existing?.ItemCount ?? 0,
                LoadedPages = existing?.LoadedPages ?? 0,
                HasMorePages = existing?.HasMorePages ?? false
            }, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await SaveStateAsync(adapter, result.Health, result.Message, null, existing?.LoadedPages ?? 0, existing?.HasMorePages ?? false, cancellationToken).ConfigureAwait(false);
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
        List<ModItem> ordered;
        if (!string.IsNullOrEmpty(search))
        {
            // Smart search: normalization, token matching, fuzzy typo tolerance, exact matches first.
            var ranked = SmartMatcher.Rank(filtered, search);
            ordered = ranked.Select(s => s.Item).ToList();
        }
        else
        {
            ordered = (query.Sort switch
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
            }).ToList();
        }

        return new CatalogResult
        {
            Items = ordered,
            TotalCached = all.Count,
            CountBySource = countBySource
        };
    }

    public async Task<CatalogSearchResult> SearchAsync(
        AppSettings settings,
        string? searchText,
        IReadOnlySet<string>? sourceIds = null,
        CancellationToken cancellationToken = default)
    {
        var term = searchText?.Trim() ?? string.Empty;
        var enabled = _adapters
            .Where(a => settings.IsSourceEnabled(a.Definition.Id, a.Definition.Enabled))
            .Where(a => sourceIds is not { Count: > 0 } || sourceIds.Contains(a.Definition.Id))
            .ToList();

        var warnings = new List<string>();
        var remoteSearched = 0;
        var remoteFailed = 0;

        if (!string.IsNullOrEmpty(term) && enabled.Count > 0)
        {
            // Parallel search over all enabled sites; the caller cancels the previous search on new input.
            var tasks = enabled.Select(async adapter =>
            {
                try
                {
                    var result = await adapter.SearchAsync(term, 30, cancellationToken).ConfigureAwait(false);
                    return (Adapter: adapter, Result: result);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    return (Adapter: adapter, Result: new SourceSearchResult
                    {
                        SourceId = adapter.Definition.Id,
                        Success = false,
                        Supported = true,
                        Message = ex.Message
                    });
                }
            }).ToList();

            var results = await Task.WhenAll(tasks).ConfigureAwait(false);
            var toStore = new List<ModItem>();
            foreach (var (adapter, result) in results)
            {
                remoteSearched++;
                if (!result.Success)
                {
                    remoteFailed++;
                    warnings.Add($"{adapter.Definition.Name}: {result.Message ?? "поиск на сайте недоступен"}");
                    continue;
                }

                if (!result.Supported && !string.IsNullOrWhiteSpace(result.Message))
                {
                    warnings.Add($"{adapter.Definition.Name}: {result.Message}");
                }

                toStore.AddRange(result.Items);
            }

            if (toStore.Count > 0)
            {
                await _catalog.UpsertManyAsync(toStore, cancellationToken).ConfigureAwait(false);
            }
        }

        var all = await _catalog.GetAllAsync(cancellationToken).ConfigureAwait(false);
        IEnumerable<ModItem> candidates = all;
        if (sourceIds is { Count: > 0 })
        {
            candidates = candidates.Where(i => sourceIds.Contains(i.SourceId));
        }

        var rankedItems = string.IsNullOrEmpty(term)
            ? candidates.ToList()
            : SmartMatcher.Rank(candidates, term).Select(s => s.Item).ToList();

        var countBySource = all
            .GroupBy(i => i.SourceId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

        return new CatalogSearchResult
        {
            Items = rankedItems,
            TotalCached = all.Count,
            RemoteSourcesSearched = remoteSearched,
            RemoteSourcesFailed = remoteFailed,
            CountBySource = countBySource,
            Warnings = warnings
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
        var changed = !string.Equals(enriched.DownloadUrl, item.DownloadUrl, StringComparison.Ordinal) ||
                      !string.Equals(enriched.Author, item.Author, StringComparison.Ordinal) ||
                      !string.Equals(enriched.Description, item.Description, StringComparison.Ordinal) ||
                      !string.Equals(enriched.Category, item.Category, StringComparison.Ordinal) ||
                      enriched.PublishedAt != item.PublishedAt ||
                      (enriched.Tags?.Count ?? 0) != (item.Tags?.Count ?? 0) ||
                      (enriched.GalleryUrls?.Count ?? 0) != (item.GalleryUrls?.Count ?? 0);
        if (changed)
        {
            await _catalog.UpsertAsync(enriched, cancellationToken).ConfigureAwait(false);
        }

        return enriched;
    }

    private string SourceDisplayName(string sourceId) =>
        _registry.Find(sourceId)?.Name ?? sourceId;
}
