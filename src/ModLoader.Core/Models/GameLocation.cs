namespace ModLoader.Core.Models;

/// <summary>A BeamNG.drive installation found on disk.</summary>
public sealed record GameLocation
{
    /// <summary>Install directory, for example "C:\Program Files (x86)\Steam\steamapps\common\BeamNG.drive".</summary>
    public required string Path { get; init; }

    /// <summary>How the location was found: "Steam library", "Standard path", "Manual" or "Saved".</summary>
    public string? Method { get; init; }

    public bool IsValid { get; init; }

    public string? ValidationMessage { get; init; }

    /// <summary>Full path to BeamNG.drive.exe when it exists.</summary>
    public string? ExecutablePath { get; init; }
}

/// <summary>Result of scanning the machine for the game.</summary>
public sealed record GameDetectionResult
{
    public IReadOnlyList<GameLocation> Candidates { get; init; } = Array.Empty<GameLocation>();

    /// <summary>Paths that were checked, for diagnostics in the Settings page.</summary>
    public IReadOnlyList<string> CheckedPaths { get; init; } = Array.Empty<string>();

    /// <summary>First valid candidate, or null when the game was not found.</summary>
    public GameLocation? Best => Candidates.FirstOrDefault(c => c.IsValid);
}
