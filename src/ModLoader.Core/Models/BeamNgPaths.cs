namespace ModLoader.Core.Models;

/// <summary>Resolved BeamNG.drive user folders and the mods folder that receives downloads.</summary>
public sealed record BeamNgPaths
{
    /// <summary>Path of %LOCALAPPDATA%\BeamNG\BeamNG.drive.ini, when present.</summary>
    public string? IniPath { get; init; }

    /// <summary>userFolder value read from the INI file, if the parameter exists.</summary>
    public string? UserFolderFromIni { get; init; }

    /// <summary>Absolute user folder, for example ...\BeamNG\BeamNG.drive\current.</summary>
    public required string UserFolder { get; init; }

    /// <summary>Absolute mods folder inside the user folder (or a manual override).</summary>
    public required string ModsFolder { get; init; }

    /// <summary>"INI", "Manual", "Default" or "Manual mods folder".</summary>
    public string Source { get; init; } = "Default";

    public bool UserFolderExists { get; init; }

    public bool ModsFolderExists { get; init; }

    /// <summary>True when the userFolder value in the INI was relative and was resolved against the INI directory.</summary>
    public bool WasRelative { get; init; }
}

/// <summary>Outcome of checking the mods folder.</summary>
public sealed record ModsFolderCheck
{
    public required string Path { get; init; }
    public bool Exists { get; init; }
    public bool IsWritable { get; init; }
    public string Message { get; init; } = string.Empty;
}
