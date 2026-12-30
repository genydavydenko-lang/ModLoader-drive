namespace ModLoader.Core.Models;

/// <summary>User settings persisted in the local database.</summary>
public sealed class AppSettings
{
    public const int DefaultCatalogPagesPerSource = 1;
    public const int MaxCatalogPagesPerSource = 5;

    /// <summary>Manual or detected BeamNG.drive install directory.</summary>
    public string? GamePath { get; set; }

    /// <summary>Per-source enable flags. Missing ids fall back to the config default.</summary>
    public Dictionary<string, bool> SourceEnabled { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>How many catalog pages are loaded from each source during a refresh.</summary>
    public int CatalogPagesPerSource { get; set; } = DefaultCatalogPagesPerSource;

    public bool IsSourceEnabled(string sourceId, bool defaultEnabled) =>
        SourceEnabled.TryGetValue(sourceId, out var value) ? value : defaultEnabled;
}
