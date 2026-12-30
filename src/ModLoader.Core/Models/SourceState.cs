namespace ModLoader.Core.Models;

/// <summary>Result of the last interaction with a source site.</summary>
public enum SourceHealth
{
    /// <summary>The source was never checked.</summary>
    Unknown = 0,

    /// <summary>The source answered and returned usable data.</summary>
    Ok = 1,

    /// <summary>The source answered but returned no items or unusable content.</summary>
    Degraded = 2,

    /// <summary>The site refused automated access (for example a firewall or CAPTCHA).</summary>
    Blocked = 3,

    /// <summary>Network error, timeout or unexpected response.</summary>
    Error = 4
}

/// <summary>Persisted state of one source.</summary>
public sealed record SourceState
{
    public required string SourceId { get; init; }
    public SourceHealth Health { get; init; } = SourceHealth.Unknown;
    public string? Message { get; init; }
    public DateTimeOffset? LastCheckedAt { get; init; }
    public int ItemCount { get; init; }

    /// <summary>Number of catalog pages already loaded into the cache by the infinite catalog.</summary>
    public int LoadedPages { get; init; }

    /// <summary>True when the source reported another catalog page after the last loaded one.</summary>
    public bool HasMorePages { get; init; }
}

/// <summary>Result of a source availability check.</summary>
public sealed record SourceCheckResult
{
    public required string SourceId { get; init; }
    public required SourceHealth Health { get; init; }
    public string? Message { get; init; }
    public int? StatusCode { get; init; }
    public TimeSpan Elapsed { get; init; }

    public bool IsAvailable => Health is SourceHealth.Ok or SourceHealth.Degraded;
}

/// <summary>Result of fetching a catalog page from a source.</summary>
public sealed record SourceFetchResult
{
    public required string SourceId { get; init; }
    public required bool Success { get; init; }
    public SourceHealth Health { get; init; } = SourceHealth.Ok;
    public string? Message { get; init; }
    public IReadOnlyList<ModItem> Items { get; init; } = Array.Empty<ModItem>();
    public int Page { get; init; } = 1;
    public bool HasNextPage { get; init; }

    public static SourceFetchResult Failed(string sourceId, SourceHealth health, string message, int page = 1) =>
        new()
        {
            SourceId = sourceId,
            Success = false,
            Health = health,
            Message = message,
            Page = page
        };
}
