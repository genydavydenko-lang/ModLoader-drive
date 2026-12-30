using ModLoader.GameDetection;
using Xunit;

namespace ModLoader.Tests;

public class GameDetectionTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void SteamLibraryParser_ReadsCurrentVdfFormat()
    {
        const string vdf = """
            "libraryfolders"
            {
                "0"
                {
                    "path"        "C:\\Program Files (x86)\\Steam"
                    "label"       ""
                    "contentid"   "1234567890"
                    "totalsize"   "0"
                }
                "1"
                {
                    "path"        "D:\\SteamLibrary"
                    "contentid"   "9876543210"
                }
            }
            """;

        var libraries = SteamLibraryParser.ParseLibraryFolders(vdf);

        Assert.Equal(new[] { @"C:\Program Files (x86)\Steam", @"D:\SteamLibrary" }, libraries.ToArray());
    }

    [Fact]
    public void SteamLibraryParser_ReadsOldVdfFormat()
    {
        const string vdf = """
            "LibraryFolders"
            {
                "TimeNextStatsReport"   "1690000000"
                "ContentStatsID"        "123456789"
                "1"                     "D:\\SteamLibrary"
                "2"                     "E:\\Games\\Steam"
            }
            """;

        var libraries = SteamLibraryParser.ParseLibraryFolders(vdf);

        Assert.Equal(new[] { @"D:\SteamLibrary", @"E:\Games\Steam" }, libraries.ToArray());
    }

    [Fact]
    public void SteamLibraryParser_EmptyContent_ReturnsEmptyList()
    {
        Assert.Empty(SteamLibraryParser.ParseLibraryFolders(string.Empty));
    }

    [Fact]
    public void Validate_WithExecutable_IsValid()
    {
        var gameDir = Path.Combine(_temp.Path, "BeamNG.drive");
        Directory.CreateDirectory(gameDir);
        var exe = Path.Combine(gameDir, "BeamNG.drive.exe");
        File.WriteAllText(exe, "stub");

        var detector = new BeamNgGameDetector();
        var location = detector.Validate(gameDir, "Ручной выбор");

        Assert.True(location.IsValid);
        Assert.Equal(exe, location.ExecutablePath);
        Assert.Equal("Ручной выбор", location.Method);
    }

    [Fact]
    public void Validate_WithContentFolderOnly_IsValid()
    {
        var gameDir = Path.Combine(_temp.Path, "BeamNG-data");
        Directory.CreateDirectory(Path.Combine(gameDir, "content", "vehicles"));

        var location = new BeamNgGameDetector().Validate(gameDir);

        Assert.True(location.IsValid);
        Assert.Null(location.ExecutablePath);
        Assert.Contains("content", location.ValidationMessage);
    }

    [Fact]
    public void Validate_EmptyFolder_IsInvalid()
    {
        var location = new BeamNgGameDetector().Validate(_temp.Path);
        Assert.False(location.IsValid);
        Assert.Contains("BeamNG.drive.exe", location.ValidationMessage);
    }

    [Fact]
    public void Validate_MissingFolder_IsInvalid()
    {
        var location = new BeamNgGameDetector().Validate(Path.Combine(_temp.Path, "missing"));
        Assert.False(location.IsValid);
        Assert.Equal("Папка не найдена.", location.ValidationMessage);
    }

    [Fact]
    public async Task DetectAsync_FindsGameInCandidateRoots()
    {
        var gameDir = Path.Combine(_temp.Path, "SteamLibrary", "steamapps", "common", "BeamNG.drive");
        Directory.CreateDirectory(gameDir);
        File.WriteAllText(Path.Combine(gameDir, "BeamNG.drive.exe"), "stub");
        var missing = Path.Combine(_temp.Path, "SteamLibrary2", "steamapps", "common", "BeamNG.drive");

        var detector = new BeamNgGameDetector(candidateRootsProvider: () => new[] { missing, gameDir });
        var result = await detector.DetectAsync();

        Assert.NotNull(result.Best);
        Assert.True(result.Best!.IsValid);
        Assert.Equal(gameDir, result.Best.Path, ignoreCase: true);
        Assert.Contains(missing, result.CheckedPaths);
        Assert.Contains(gameDir, result.CheckedPaths);
    }

    [Fact]
    public async Task DetectAsync_SavedPathComesFirst()
    {
        var savedDir = Path.Combine(_temp.Path, "SavedGame");
        Directory.CreateDirectory(savedDir);
        File.WriteAllText(Path.Combine(savedDir, "BeamNG.drive.exe"), "stub");

        var detector = new BeamNgGameDetector(savedGamePathProvider: () => savedDir, candidateRootsProvider: () => Array.Empty<string>());
        var result = await detector.DetectAsync();

        var best = Assert.Single(result.Candidates);
        Assert.Equal("Сохранённый путь", best.Method);
        Assert.True(best.IsValid);
    }

    [Fact]
    public async Task DetectAsync_NothingFound_ReturnsNullBest()
    {
        var detector = new BeamNgGameDetector(candidateRootsProvider: () => new[] { Path.Combine(_temp.Path, "nope") });
        var result = await detector.DetectAsync();

        Assert.Null(result.Best);
    }
}
