using ModLoader.Core.Models;

namespace ModLoader.Core.Abstractions;

/// <summary>Finds BeamNG.drive installations on the machine.</summary>
public interface IGameDetector
{
    /// <summary>Scans standard paths and Steam libraries. Never throws on missing paths.</summary>
    Task<GameDetectionResult> DetectAsync(CancellationToken cancellationToken = default);

    /// <summary>Checks one directory (manual path or saved path).</summary>
    GameLocation Validate(string path, string? method = null);
}

/// <summary>Opens pages in the system browser (new window or tab).</summary>
public interface IBrowserLauncher
{
    /// <summary>Opens the URL. Returns false when the request could not be started.</summary>
    bool Open(string url);
}
