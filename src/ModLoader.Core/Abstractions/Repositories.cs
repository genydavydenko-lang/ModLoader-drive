using ModLoader.Core.Models;

namespace ModLoader.Core.Abstractions;

/// <summary>Persistent storage of catalog items (local cache of fetched modifications).</summary>
public interface ICatalogRepository
{
    /// <summary>Replaces all cached items of one source in a single transaction.</summary>
    Task ReplaceSourceItemsAsync(string sourceId, IReadOnlyCollection<ModItem> items, CancellationToken cancellationToken = default);

    /// <summary>Inserts or updates items in a single transaction. Used by infinite pagination.</summary>
    Task<int> UpsertManyAsync(IReadOnlyCollection<ModItem> items, CancellationToken cancellationToken = default);

    Task<int> UpsertAsync(ModItem item, CancellationToken cancellationToken = default);

    Task<ModItem?> FindAsync(string sourceId, string externalId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ModItem>> GetAllAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ModItem>> GetRecentAsync(int count, CancellationToken cancellationToken = default);

    Task<IReadOnlyDictionary<string, int>> CountBySourceAsync(CancellationToken cancellationToken = default);
}

/// <summary>Persistent storage of the last known state of each source.</summary>
public interface ISourceStateRepository
{
    Task<SourceState?> GetAsync(string sourceId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<SourceState>> GetAllAsync(CancellationToken cancellationToken = default);

    Task SaveAsync(SourceState state, CancellationToken cancellationToken = default);
}

/// <summary>History of download button clicks.</summary>
public interface IDownloadRepository
{
    Task<DownloadRecord> AddAsync(string sourceId, string externalId, string title, string url, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DownloadRecord>> GetRecentAsync(int limit, CancellationToken cancellationToken = default);

    Task ClearAsync(CancellationToken cancellationToken = default);
}

/// <summary>Typed access to user settings.</summary>
public interface ISettingsService
{
    /// <summary>Settings currently in memory. Valid after <see cref="LoadAsync"/>.</summary>
    AppSettings Current { get; }

    Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default);

    Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default);

    Task SetGamePathAsync(string? gamePath, CancellationToken cancellationToken = default);
}
