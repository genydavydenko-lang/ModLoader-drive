using System.Runtime.Versioning;
using Microsoft.Win32;
using ModLoader.Core.Abstractions;
using ModLoader.Core.Models;

namespace ModLoader.GameDetection;

/// <summary>
/// Finds BeamNG.drive installations: the saved path, Steam library folders
/// (libraryfolders.vdf) and default Steam locations.
/// </summary>
public sealed class BeamNgGameDetector : IGameDetector
{
    public const string ExecutableName = "BeamNG.drive.exe";

    private readonly Func<string?> _savedGamePathProvider;
    private readonly Func<IEnumerable<string>> _candidateRootsProvider;

    public BeamNgGameDetector(Func<string?>? savedGamePathProvider = null, Func<IEnumerable<string>>? candidateRootsProvider = null)
    {
        _savedGamePathProvider = savedGamePathProvider ?? (() => null);
        _candidateRootsProvider = candidateRootsProvider ?? DefaultCandidatePaths;
    }

    public async Task<GameDetectionResult> DetectAsync(CancellationToken cancellationToken = default)
    {
        var candidates = new List<GameLocation>();
        var checkedPaths = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddCandidate(string path, string method, bool checkExists)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }

            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(path);
            }
            catch
            {
                return;
            }

            if (!seen.Add(fullPath))
            {
                return;
            }

            checkedPaths.Add(fullPath);
            if (checkExists && !Directory.Exists(fullPath))
            {
                return;
            }

            candidates.Add(Validate(fullPath, method));
        }

        var saved = _savedGamePathProvider();
        if (!string.IsNullOrWhiteSpace(saved))
        {
            AddCandidate(saved, "Сохранённый путь", checkExists: false);
        }

        await Task.Run(() =>
        {
            foreach (var root in _candidateRootsProvider())
            {
                cancellationToken.ThrowIfCancellationRequested();
                AddCandidate(root, "Автопоиск", checkExists: true);
            }
        }, cancellationToken).ConfigureAwait(false);

        return new GameDetectionResult
        {
            Candidates = candidates,
            CheckedPaths = checkedPaths
        };
    }

    public GameLocation Validate(string path, string? method = null)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return new GameLocation { Path = string.Empty, Method = method, IsValid = false, ValidationMessage = "Путь не задан." };
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path.Trim());
        }
        catch (Exception ex)
        {
            return new GameLocation { Path = path, Method = method, IsValid = false, ValidationMessage = $"Некорректный путь: {ex.Message}" };
        }

        if (!Directory.Exists(fullPath))
        {
            return new GameLocation { Path = fullPath, Method = method, IsValid = false, ValidationMessage = "Папка не найдена." };
        }

        var executable = Path.Combine(fullPath, ExecutableName);
        if (File.Exists(executable))
        {
            return new GameLocation
            {
                Path = fullPath,
                Method = method,
                IsValid = true,
                ValidationMessage = "BeamNG.drive.exe найден.",
                ExecutablePath = executable
            };
        }

        // Some installations expose only the game data folders, so check the content layout too.
        var contentVehicles = Path.Combine(fullPath, "content", "vehicles");
        var levels = Path.Combine(fullPath, "content", "levels");
        if (Directory.Exists(contentVehicles) || Directory.Exists(levels))
        {
            return new GameLocation
            {
                Path = fullPath,
                Method = method,
                IsValid = true,
                ValidationMessage = "Структура BeamNG.drive найдена (content), но BeamNG.drive.exe отсутствует."
            };
        }

        return new GameLocation
        {
            Path = fullPath,
            Method = method,
            IsValid = false,
            ValidationMessage = "В папке нет BeamNG.drive.exe и папки content. Это не папка игры?"
        };
    }

    private IEnumerable<string> DefaultCandidatePaths()
    {
        var roots = new List<string>();
        var steamRoots = new List<string>();

        if (OperatingSystem.IsWindows())
        {
            steamRoots.AddRange(ReadSteamRootsFromRegistry());
            steamRoots.Add(@"C:\Program Files (x86)\Steam");
            steamRoots.Add(@"C:\Program Files\Steam");
        }

        foreach (var steamRoot in steamRoots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            roots.Add(Path.Combine(steamRoot, "steamapps", "common", "BeamNG.drive"));

            var vdfPath = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
            if (!File.Exists(vdfPath))
            {
                continue;
            }

            try
            {
                var libraries = SteamLibraryParser.ParseLibraryFolders(File.ReadAllText(vdfPath));
                foreach (var library in libraries)
                {
                    roots.Add(SteamLibraryParser.GetBeamNgPath(library));
                }
            }
            catch
            {
                // An unreadable Steam file must not break the detection.
            }
        }

        return roots;
    }

    [SupportedOSPlatform("windows")]
    private static IEnumerable<string> ReadSteamRootsFromRegistry()
    {
        var roots = new List<string>();

        try
        {
            using var currentUser = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            if (currentUser?.GetValue("SteamPath") is string userPath && !string.IsNullOrWhiteSpace(userPath))
            {
                roots.Add(userPath.Replace('/', '\\'));
            }
        }
        catch
        {
            // Registry is not available or the key is missing.
        }

        try
        {
            using var localMachine = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Valve\Steam");
            if (localMachine?.GetValue("InstallPath") is string machinePath && !string.IsNullOrWhiteSpace(machinePath))
            {
                roots.Add(machinePath.Replace('/', '\\'));
            }
        }
        catch
        {
            // Registry is not available or the key is missing.
        }

        return roots;
    }
}
