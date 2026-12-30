using ModLoader.Core.Models;

namespace ModLoader.Core.Abstractions;

/// <summary>
/// Common contract for every source site. Each site has its own adapter;
/// the catalog and the UI work only with this contract.
/// </summary>
public interface IModSource
{
    SourceDefinition Definition { get; }

    /// <summary>Checks whether the site answers and returns usable catalog data.</summary>
    Task<SourceCheckResult> CheckAsync(CancellationToken cancellationToken = default);

    /// <summary>Fetches one catalog page (1-based).</summary>
    Task<SourceFetchResult> FetchCatalogAsync(int page, CancellationToken cancellationToken = default);

    /// <summary>
    /// Loads the modification page and fills additional fields (author, direct download link).
    /// On failure the original item is returned unchanged.
    /// </summary>
    Task<ModItem> EnrichAsync(ModItem item, CancellationToken cancellationToken = default);
}

/// <summary>Provides the configured source sites.</summary>
public interface ISourceRegistry
{
    IReadOnlyList<SourceDefinition> Sources { get; }

    SourceDefinition? Find(string sourceId);
}
