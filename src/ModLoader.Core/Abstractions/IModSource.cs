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
    /// Loads the modification page and fills additional fields (author, direct download link, gallery, tags).
    /// On failure the original item is returned unchanged.
    /// </summary>
    Task<ModItem> EnrichAsync(ModItem item, CancellationToken cancellationToken = default);

    /// <summary>Source-specific search entry point. Default implementations filter the first catalog page.</summary>
    Task<SourceSearchResult> SearchAsync(string query, int limit = 30, CancellationToken cancellationToken = default) =>
        Task.FromResult(new SourceSearchResult { SourceId = Definition.Id, Supported = false, Message = "Поиск на сайте не поддерживается." });

    /// <summary>Per-source download plan: direct link patterns and intermediate page expectations.</summary>
    SourceDownloadInfo GetDownloadInfo(ModItem item) =>
        new() { SourceId = Definition.Id, StartUrl = item.EffectiveDownloadUrl, PageUrl = item.Url, IsDirectFile = false };
}

/// <summary>Provides the configured source sites.</summary>
public interface ISourceRegistry
{
    IReadOnlyList<SourceDefinition> Sources { get; }

    SourceDefinition? Find(string sourceId);
}

/// <summary>Result of a remote search on one site.</summary>
public sealed record SourceSearchResult
{
    public required string SourceId { get; init; }
    public bool Success { get; init; }
    public bool Supported { get; init; } = true;
    public string? Message { get; init; }
    public IReadOnlyList<ModItem> Items { get; init; } = Array.Empty<ModItem>();
}

/// <summary>How the download of one item starts on a specific site.</summary>
public sealed record SourceDownloadInfo
{
    public required string SourceId { get; init; }
    public string? StartUrl { get; init; }
    public string? PageUrl { get; init; }
    public bool IsDirectFile { get; init; }
    public string? FileNameHint { get; init; }
}
