namespace ModLoader.Core.Models;

/// <summary>Sort order of the unified catalog.</summary>
public enum CatalogSort
{
    TitleAscending = 0,
    TitleDescending = 1,
    Source = 2,
    DownloadsDescending = 3,
    RecentlyFetched = 4
}

/// <summary>Search, filter and sort parameters of the unified catalog.</summary>
public sealed record CatalogQuery
{
    public string? SearchText { get; init; }

    /// <summary>When set, only items of these sources are returned. Null or empty means all sources.</summary>
    public IReadOnlySet<string>? SourceIds { get; init; }

    public CatalogSort Sort { get; init; } = CatalogSort.TitleAscending;
}

/// <summary>Catalog items after search, filter and sort.</summary>
public sealed record CatalogResult
{
    public IReadOnlyList<ModItem> Items { get; init; } = Array.Empty<ModItem>();

    /// <summary>Total number of items in the local cache before filtering.</summary>
    public int TotalCached { get; init; }

    /// <summary>Number of cached items per source id.</summary>
    public IReadOnlyDictionary<string, int> CountBySource { get; init; } =
        new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
}

/// <summary>Progress of one source during a catalog refresh.</summary>
public sealed record SourceRefreshProgress
{
    public required string SourceId { get; init; }
    public required string SourceName { get; init; }
    public required SourceFetchResult Result { get; init; }
}

/// <summary>Aggregated result of a catalog refresh over all enabled sources.</summary>
public sealed record CatalogRefreshSummary
{
    public IReadOnlyList<SourceFetchResult> Results { get; init; } = Array.Empty<SourceFetchResult>();
    public DateTimeOffset CompletedAt { get; init; } = DateTimeOffset.UtcNow;

    public int SucceededSources => Results.Count(r => r.Success);
    public int FailedSources => Results.Count(r => !r.Success);
    public int TotalItems => Results.Where(r => r.Success).Sum(r => r.Items.Count);
}

/// <summary>One recorded click on the "Download" button.</summary>
public sealed record DownloadRecord
{
    public long Id { get; init; }
    public required string SourceId { get; init; }
    public required string ExternalId { get; init; }
    public required string Title { get; init; }
    public required string Url { get; init; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
}
