using ModLoader.Core.Abstractions;
using ModLoader.Core.Models;

namespace ModLoader.Catalog;

/// <summary>State of one source as shown in the UI.</summary>
public sealed record SourceOverview
{
    public required SourceDefinition Definition { get; init; }
    public required SourceState State { get; init; }
    public bool Enabled { get; init; }
    public bool HasAdapter { get; init; }
    public int CachedItemCount { get; init; }
}

/// <summary>Result of loading one more catalog page from one source.</summary>
public sealed record SourcePageProgress
{
    public required string SourceId { get; init; }
    public required string SourceName { get; init; }
    public int Page { get; init; }
    public bool Success { get; init; }
    public bool HasNextPage { get; init; }
    public int ItemsReceived { get; init; }
    public string? Message { get; init; }
    public SourceHealth Health { get; init; }
}

/// <summary>Result of the infinite-catalog step: one next page per source that still has pages.</summary>
public sealed record CatalogNextPageResult
{
    public IReadOnlyList<SourcePageProgress> Results { get; init; } = Array.Empty<SourcePageProgress>();
    public int NewItems { get; init; }
    public int TotalCached { get; init; }
    public bool AllExhausted => Results.Count == 0 || Results.All(r => !r.Success || !r.HasNextPage);
    public string? Message { get; init; }
}

/// <summary>Result of a smart search across enabled sources and the local cache.</summary>
public sealed record CatalogSearchResult
{
    public IReadOnlyList<ModItem> Items { get; init; } = Array.Empty<ModItem>();
    public int TotalCached { get; init; }
    public int RemoteSourcesSearched { get; init; }
    public int RemoteSourcesFailed { get; init; }
    public IReadOnlyDictionary<string, int> CountBySource { get; init; } =
        new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
}

/// <summary>The unified catalog: refresh from all sources, cache, paging, smart search, filter, sort.</summary>
public interface ICatalogService
{
    /// <summary>
    /// Fetches the configured catalog pages from every enabled source in parallel.
    /// A failing source never blocks the others.
    /// </summary>
    Task<CatalogRefreshSummary> RefreshAsync(
        AppSettings settings,
        IProgress<SourceRefreshProgress>? progress = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Loads the next not-yet-loaded page from every enabled source that reported more pages.
    /// New items are upserted into SQLite; duplicates are ignored by the (source, id) key.
    /// </summary>
    Task<CatalogNextPageResult> LoadNextPagesAsync(AppSettings settings, CancellationToken cancellationToken = default);

    /// <summary>Checks one source and stores its state.</summary>
    Task<SourceCheckResult> CheckSourceAsync(string sourceId, CancellationToken cancellationToken = default);

    /// <summary>Returns cached items after search, source filter and sort.</summary>
    Task<CatalogResult> QueryAsync(CatalogQuery query, CancellationToken cancellationToken = default);

    /// <summary>
    /// Smart search: searches the local cache with normalization/fuzzy matching and, in parallel,
    /// asks every enabled source for results. Found items are stored in the cache.
    /// </summary>
    Task<CatalogSearchResult> SearchAsync(
        AppSettings settings,
        string? searchText,
        IReadOnlySet<string>? sourceIds = null,
        CancellationToken cancellationToken = default);

    /// <summary>Returns all configured sources with their state and cached item counts.</summary>
    Task<IReadOnlyList<SourceOverview>> GetSourcesAsync(AppSettings settings, CancellationToken cancellationToken = default);

    /// <summary>Most recently fetched cached items.</summary>
    Task<IReadOnlyList<ModItem>> GetRecentAsync(int count, CancellationToken cancellationToken = default);

    /// <summary>
    /// Loads extra fields (author, direct download link, gallery, tags) from the modification page and stores them.
    /// Returns the original item when the page cannot be read.
    /// </summary>
    Task<ModItem> EnrichAsync(ModItem item, CancellationToken cancellationToken = default);

    /// <summary>Returns the enabled adapters (sources available for refresh).</summary>
    IReadOnlyList<IModSource> GetAdapters();
}
