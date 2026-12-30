using System.Text.RegularExpressions;

namespace ModLoader.GameDetection;

/// <summary>Reads Steam library folders from a libraryfolders.vdf file.</summary>
public static partial class SteamLibraryParser
{
    [GeneratedRegex("\"([^\"]+)\"\\s+\"([^\"]*)\"")]
    private static partial Regex PairRegex();

    /// <summary>
    /// Returns library root paths from the file content. Supports the current format
    /// ("path" "D:\\SteamLibrary") and the old format ("1" "D:\\SteamLibrary").
    /// </summary>
    public static IReadOnlyList<string> ParseLibraryFolders(string vdfContent)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(vdfContent))
        {
            return result;
        }

        foreach (Match match in PairRegex().Matches(vdfContent))
        {
            var key = match.Groups[1].Value;
            var value = match.Groups[2].Value;
            if (value.Length == 0)
            {
                continue;
            }

            var isPathKey = key.Equals("path", StringComparison.OrdinalIgnoreCase);
            var isNumberKey = int.TryParse(key, out _);
            if (!isPathKey && !isNumberKey)
            {
                continue;
            }

            // Skip numeric values such as "contentid" or "totalsize" entries.
            if (long.TryParse(value, out _))
            {
                continue;
            }

            var path = value.Replace("\\\\", "\\").Trim();
            if (path.Length == 0 || result.Any(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            result.Add(path);
        }

        return result;
    }

    /// <summary>Returns the BeamNG.drive folder for a Steam library root.</summary>
    public static string GetBeamNgPath(string libraryRoot) =>
        Path.Combine(libraryRoot, "steamapps", "common", "BeamNG.drive");
}
