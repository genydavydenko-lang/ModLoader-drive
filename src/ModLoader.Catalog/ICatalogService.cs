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

/// <summary>The unified catalog: refresh from all sources, cache, search, filter, sort.</summary>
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

    /// <summary>Checks one source and stores its state.</summary>
    Task<SourceCheckResult> CheckSourceAsync(string sourceId, CancellationToken cancellationToken = default);

    /// <summary>Returns cached items after search, source filter and sort.</summary>
    Task<CatalogResult> QueryAsync(CatalogQuery query, CancellationToken cancellationToken = default);

    /// <summary>Returns all configured sources with their state and cached item counts.</summary>
    Task<IReadOnlyList<SourceOverview>> GetSourcesAsync(AppSettings settings, CancellationToken cancellationToken = default);

    /// <summary>Most recently fetched cached items.</summary>
    Task<IReadOnlyList<ModItem>> GetRecentAsync(int count, CancellationToken cancellationToken = default);

    /// <summary>
    /// Loads extra fields (author, direct download link) from the modification page and stores them.
    /// Returns the original item when the page cannot be read.
    /// </summary>
    Task<ModItem> EnrichAsync(ModItem item, CancellationToken cancellationToken = default);

    /// <summary>Returns the enabled adapters (sources available for refresh).</summary>
    IReadOnlyList<IModSource> GetAdapters();
}
