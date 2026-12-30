namespace ModLoader.Core.Models;

/// <summary>User settings persisted in the local database.</summary>
public sealed class AppSettings
{
    public const int DefaultCatalogPagesPerSource = 1;
    public const int MaxCatalogPagesPerSource = 5;
    public const int DefaultMaxParallelDownloads = 3;
    public const int MaxParallelDownloadsLimit = 6;

    /// <summary>Manual or detected BeamNG.drive install directory.</summary>
    public string? GamePath { get; set; }

    /// <summary>Manual path to the BeamNG.drive mods folder. Null means automatic detection.</summary>
    public string? ModsPath { get; set; }

    /// <summary>Per-source enable flags. Missing ids fall back to the config default.</summary>
    public Dictionary<string, bool> SourceEnabled { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>How many catalog pages are loaded from each source during a full refresh.</summary>
    public int CatalogPagesPerSource { get; set; } = DefaultCatalogPagesPerSource;

    /// <summary>Maximum number of files downloaded at the same time.</summary>
    public int MaxParallelDownloads { get; set; } = DefaultMaxParallelDownloads;

    public bool IsSourceEnabled(string sourceId, bool defaultEnabled) =>
        SourceEnabled.TryGetValue(sourceId, out var value) ? value : defaultEnabled;
}
