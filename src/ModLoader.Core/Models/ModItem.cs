namespace ModLoader.Core.Models;

/// <summary>
/// A single modification found on one source site.
/// Identity is the pair (<see cref="SourceId"/>, <see cref="ExternalId"/>):
/// items with the same title from different sources stay separate.
/// </summary>
public sealed record ModItem
{
    /// <summary>Identifier of the source, e.g. "stmods".</summary>
    public required string SourceId { get; init; }

    /// <summary>Identifier of the modification inside the source, e.g. a numeric site id.</summary>
    public required string ExternalId { get; init; }

    /// <summary>Display title.</summary>
    public required string Title { get; init; }

    /// <summary>Link to the original modification page.</summary>
    public string? Url { get; init; }

    /// <summary>Absolute link to the preview image.</summary>
    public string? ImageUrl { get; init; }

    /// <summary>Short description (site excerpt).</summary>
    public string? Description { get; init; }

    /// <summary>Author name, when the source exposes it.</summary>
    public string? Author { get; init; }

    /// <summary>
    /// Link that starts the download. When it is unknown, the download button
    /// falls back to <see cref="Url"/>.
    /// </summary>
    public string? DownloadUrl { get; init; }

    /// <summary>Download counter, when the source exposes it.</summary>
    public long? Downloads { get; init; }

    /// <summary>Site category, when the source exposes it.</summary>
    public string? Category { get; init; }

    /// <summary>Tags, when the source exposes them.</summary>
    public IReadOnlyList<string>? Tags { get; init; }

    /// <summary>Additional gallery image URLs, when the source exposes them.</summary>
    public IReadOnlyList<string>? GalleryUrls { get; init; }

    /// <summary>Publication date, when the source exposes it in a machine-readable form.</summary>
    public DateTimeOffset? PublishedAt { get; init; }

    /// <summary>UTC time of the last successful fetch.</summary>
    public DateTimeOffset FetchedAt { get; init; } = DateTimeOffset.UtcNow;

    /// <summary>Unique catalog key: source id plus external id.</summary>
    public string Key => $"{SourceId}:{ExternalId}";

    /// <summary>URL that the "Open" button uses.</summary>
    public string? EffectivePageUrl => Url;

    /// <summary>URL that starts the download: direct download link or the original page.</summary>
    public string EffectiveDownloadUrl =>
        !string.IsNullOrWhiteSpace(DownloadUrl) ? DownloadUrl! : Url ?? string.Empty;
}
