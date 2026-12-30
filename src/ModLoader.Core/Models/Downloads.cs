namespace ModLoader.Core.Models;

/// <summary>Lifecycle state of one download job.</summary>
public enum DownloadStatus
{
    Queued = 0,
    ProcessingPage = 1,
    WaitingTimer = 2,
    NeedsUserVerification = 3,
    Downloading = 4,
    Paused = 5,
    Completed = 6,
    Failed = 7,
    Canceled = 8
}

/// <summary>What the user asked to download.</summary>
public sealed record DownloadRequest
{
    public required string SourceId { get; init; }
    public required string ExternalId { get; init; }
    public required string Title { get; init; }

    /// <summary>Original modification page.</summary>
    public string? PageUrl { get; init; }

    /// <summary>Direct file link or page where the download starts.</summary>
    public string? StartUrl { get; init; }
}

/// <summary>Result of browser-side page processing: where the file really lives and how to request it.</summary>
public sealed record DownloadResolution
{
    public required string Url { get; init; }
    public string? FileName { get; init; }
    public string? Referer { get; init; }
    public string? UserAgent { get; init; }

    /// <summary>Cookie header values ("name=value; name2=value2") taken from the browser context.</summary>
    public IReadOnlyList<string> CookieHeaders { get; init; } = Array.Empty<string>();

    /// <summary>Extra request headers that the site requires.</summary>
    public IReadOnlyDictionary<string, string> Headers { get; init; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>True when the URL is already a file link and no browser step is needed.</summary>
    public bool IsDirectFile { get; init; }

    public string? Message { get; init; }
}

/// <summary>Immutable state snapshot of a download job, sent to the UI on every change.</summary>
public sealed record DownloadProgress
{
    public required Guid Id { get; init; }
    public required string SourceId { get; init; }
    public required string ExternalId { get; init; }
    public required string ModTitle { get; init; }
    public string? FileName { get; init; }
    public DownloadStatus Status { get; init; }
    public long BytesReceived { get; init; }

    /// <summary>Expected size in bytes; 0 when unknown.</summary>
    public long TotalBytes { get; init; }

    public double BytesPerSecond { get; init; }
    public TimeSpan? Eta { get; init; }
    public string? FilePath { get; init; }
    public string? Message { get; init; }
    public string? ErrorMessage { get; init; }
    public string? ResolvedUrl { get; init; }
    public bool ExistingFileKept { get; init; }
    public int Attempt { get; init; }
    public DateTimeOffset UpdatedAt { get; init; } = DateTimeOffset.UtcNow;

    /// <summary>Download percentage 0..100, or null when the total size is unknown.</summary>
    public double? Percent => TotalBytes > 0
        ? Math.Clamp(BytesReceived * 100.0 / TotalBytes, 0, 100)
        : null;
}

/// <summary>Progress messages from the page automation step.</summary>
public sealed record DownloadAutomationStatus
{
    public required DownloadStatus Status { get; init; }
    public string? Message { get; init; }
    public int? WaitSeconds { get; init; }
    public string? CurrentUrl { get; init; }
    public string? VerificationReason { get; init; }
    public int Step { get; init; }
}

/// <summary>Detailed information about a modification page, collected by the source adapter.</summary>
public sealed record ModDetails
{
    public string? Author { get; init; }
    public string? DownloadUrl { get; init; }
    public string? Description { get; init; }
    public string? Category { get; init; }
    public DateTimeOffset? PublishedAt { get; init; }
    public IReadOnlyList<string> Tags { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> GalleryUrls { get; init; } = Array.Empty<string>();
}
