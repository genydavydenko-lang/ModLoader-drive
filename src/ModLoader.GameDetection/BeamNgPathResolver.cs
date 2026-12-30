using System.Text.RegularExpressions;
using ModLoader.Core.Abstractions;
using ModLoader.Core.Models;

namespace ModLoader.GameDetection;

/// <summary>
/// Resolves BeamNG.drive user folders the same way the game launcher does:
/// reads %LOCALAPPDATA%\BeamNG\BeamNG.drive.ini and its userFolder parameter.
/// Relative userFolder values are resolved against the INI directory; when the parameter
/// or the INI file is missing, the standard path ...\BeamNG\BeamNG.drive\current is used.
/// The mods folder is &lt;userFolder&gt;\mods unless the user selects a folder manually.
/// </summary>
public partial class BeamNgPathResolver : IBeamNgPathResolver
{
    [GeneratedRegex(@"^\s*userFolder\s*=\s*(?<value>.*?)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex UserFolderLineRegex();

    private readonly string _defaultIniPath;
    private readonly string _defaultUserFolder;

    public BeamNgPathResolver(string? localAppDataOverride = null)
    {
        var localAppData = localAppDataOverride
            ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        _defaultIniPath = Path.Combine(localAppData, "BeamNG", "BeamNG.drive.ini");
        _defaultUserFolder = Path.Combine(localAppData, "BeamNG", "BeamNG.drive", "current");
    }

    public string DefaultIniPath => _defaultIniPath;

    public string DefaultUserFolder => _defaultUserFolder;

    public BeamNgPaths Resolve(string? manualModsPath = null)
    {
        var iniExists = File.Exists(_defaultIniPath);
        string? iniValue = null;
        string userFolder;
        string source;
        var wasRelative = false;

        if (iniExists)
        {
            try
            {
                iniValue = ReadUserFolder(File.ReadAllText(_defaultIniPath));
            }
            catch
            {
                iniValue = null;
            }
        }

        if (!string.IsNullOrWhiteSpace(iniValue))
        {
            var expanded = Environment.ExpandEnvironmentVariables(iniValue.Trim().Trim('"').Trim());
            var normalized = expanded.Replace('/', Path.DirectorySeparatorChar);

            if (Path.IsPathRooted(normalized))
            {
                userFolder = Path.GetFullPath(normalized);
                source = "INI";
            }
            else
            {
                // Relative to the folder that contains BeamNG.drive.ini.
                var iniDirectory = Path.GetDirectoryName(_defaultIniPath) ?? AppContext.BaseDirectory;
                userFolder = Path.GetFullPath(Path.Combine(iniDirectory, normalized));
                source = "INI (относительный путь)";
                wasRelative = true;
            }
        }
        else
        {
            userFolder = Path.GetFullPath(_defaultUserFolder);
            source = "Стандартный путь";
        }

        var modsFolder = string.IsNullOrWhiteSpace(manualModsPath)
            ? Path.Combine(userFolder, "mods")
            : Path.GetFullPath(manualModsPath.Trim());

        if (!string.IsNullOrWhiteSpace(manualModsPath))
        {
            source = "Путь указан вручную";
        }

        return new BeamNgPaths
        {
            IniPath = iniExists ? _defaultIniPath : null,
            UserFolderFromIni = iniValue,
            UserFolder = userFolder,
            ModsFolder = modsFolder,
            Source = source,
            UserFolderExists = Directory.Exists(userFolder),
            ModsFolderExists = Directory.Exists(modsFolder),
            WasRelative = wasRelative
        };
    }

    public string? CreateModsFolder(BeamNgPaths paths)
    {
        if (string.IsNullOrWhiteSpace(paths.ModsFolder))
        {
            return "Путь к папке модов не задан.";
        }

        try
        {
            Directory.CreateDirectory(paths.ModsFolder);
            return Directory.Exists(paths.ModsFolder) ? null : "Не удалось создать папку модов.";
        }
        catch (Exception ex)
        {
            return $"Не удалось создать папку модов: {ex.Message}";
        }
    }

    public ModsFolderCheck Check(string modsPath)
    {
        if (string.IsNullOrWhiteSpace(modsPath))
        {
            return new ModsFolderCheck { Path = string.Empty, Exists = false, IsWritable = false, Message = "Путь к папке модов не задан." };
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(modsPath.Trim());
        }
        catch (Exception ex)
        {
            return new ModsFolderCheck { Path = modsPath, Exists = false, IsWritable = false, Message = $"Некорректный путь: {ex.Message}" };
        }

        if (!Directory.Exists(fullPath))
        {
            return new ModsFolderCheck { Path = fullPath, Exists = false, IsWritable = false, Message = "Папка модов не найдена." };
        }

        try
        {
            var probe = Path.Combine(fullPath, ".modloader-write-test-" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(probe, "test");
            File.Delete(probe);
            return new ModsFolderCheck { Path = fullPath, Exists = true, IsWritable = true, Message = "Папка модов существует и доступна для записи." };
        }
        catch (Exception ex)
        {
            return new ModsFolderCheck { Path = fullPath, Exists = true, IsWritable = false, Message = $"Нет прав на запись: {ex.Message}" };
        }
    }

    /// <summary>Reads the userFolder parameter from BeamNG.drive.ini content.</summary>
    public static string? ReadUserFolder(string? iniContent)
    {
        if (string.IsNullOrWhiteSpace(iniContent))
        {
            return null;
        }

        foreach (var rawLine in iniContent.Split('\n'))
        {
            var line = rawLine.Trim().TrimStart('\uFEFF');
            if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#'))
            {
                continue;
            }

            var match = UserFolderLineRegex().Match(line);
            if (!match.Success)
            {
                continue;
            }

            var value = match.Groups["value"].Value.Trim().Trim('"').Trim();
            if (value.Length > 0)
            {
                return value;
            }
        }

        return null;
    }
}
