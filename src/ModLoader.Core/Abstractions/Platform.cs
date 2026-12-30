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

/// <summary>Opens pages in the system browser.</summary>
public interface IBrowserLauncher
{
    /// <summary>Opens the URL in a separate new browser window. Returns false when the request could not be started.</summary>
    bool Open(string url);

    /// <summary>Opens the URL in a separate new window (same contract as <see cref="Open"/>, kept for clarity).</summary>
    bool OpenNewWindow(string url) => Open(url);
}

/// <summary>Resolves the BeamNG.drive user folder and mods folder (INI file, default path, manual override).</summary>
public interface IBeamNgPathResolver
{
    /// <summary>Resolves paths. <paramref name="manualModsPath"/> overrides the automatic mods folder.</summary>
    BeamNgPaths Resolve(string? manualModsPath = null);

    /// <summary>Creates the mods folder inside the resolved user folder. Returns null on success, otherwise an error text.</summary>
    string? CreateModsFolder(BeamNgPaths paths);

    /// <summary>Checks that the mods folder exists and is writable.</summary>
    ModsFolderCheck Check(string modsPath);

    /// <summary>Default BeamNG.drive.ini location for the current user.</summary>
    string DefaultIniPath { get; }
}

/// <summary>Shows confirmation and information dialogs to the user.</summary>
public interface IUserPromptService
{
    bool Confirm(string title, string message);
    void Info(string title, string message);
}
