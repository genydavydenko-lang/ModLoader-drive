using System.Net;
using System.Net.Sockets;
using System.Text;
using ModLoader.Core.Search;
using ModLoader.Core.Models;
using ModLoader.GameDetection;
using Xunit;

namespace ModLoader.Tests;

public class SmartSearchTests
{
    private static ModItem Item(string title, string? author = null, string? description = null, string? category = null, params string[] tags) =>
        new()
        {
            SourceId = "test",
            ExternalId = Guid.NewGuid().ToString("N"),
            Title = title,
            Author = author,
            Description = description,
            Category = category,
            Tags = tags.Length > 0 ? tags : null
        };

    [Theory]
    [InlineData("BMW M3", "bmw m3")]
    [InlineData("BMW_M3", "bmw m3")]
    [InlineData("BMW-M3", "bmw m3")]
    [InlineData("  BMW   M3  ", "bmw m3")]
    [InlineData("Böse Straße", "bose strasse")]
    [InlineData("Äpfel Öl Über", "apfel ol uber")]
    [InlineData("Café Crème", "cafe creme")]
    [InlineData("ПРИВЕТ Мир", "привет мир")]
    public void Normalize_HandlesCaseSeparatorsGermanAndDiacritics(string source, string expected)
    {
        Assert.Equal(expected, SearchNormalizer.Normalize(source));
    }

    [Fact]
    public void Normalize_DoesNotTransliterateCyrillicToLatin()
    {
        var normalized = SearchNormalizer.Normalize("Лада");
        Assert.Equal("лада", normalized);
        Assert.DoesNotContain("lada", normalized);
    }

    [Fact]
    public void Score_PrefersExactTitleOverPartialMatches()
    {
        var exact = Item("BMW M3");
        var partial = Item("BMW M3 GTR Widebody Pack");
        var unrelated = Item("Lada Priora");

        var ranked = SmartMatcher.Rank(new[] { unrelated, partial, exact }, "bmw m3");
        Assert.Equal(2, ranked.Count);
        Assert.Equal("BMW M3", ranked[0].Item.Title);
        Assert.Equal("BMW M3 GTR Widebody Pack", ranked[1].Item.Title);
        Assert.Equal(0, SmartMatcher.Score(unrelated, "bmw m3"));
    }

    [Theory]
    [InlineData("bmww", "BMW M3")]          // typo in first token
    [InlineData("beamng mod", "BeamNG Mod Pack")]
    [InlineData("mercedess", "Mercedes-Benz GLS")]
    public void Score_ToleratesTypos(string query, string title)
    {
        Assert.True(SmartMatcher.Score(Item(title), query) > 0);
    }

    [Fact]
    public void Score_FindsByAuthorTagsCategoryAndDescription()
    {
        var item = Item("Silver Sedan", author: "Dino12507", description: "A detailed drift car", category: "Автомобили", tags: new[] { "drift", "jbeam" });

        Assert.True(SmartMatcher.Score(item, "dino12507") > 0);
        Assert.True(SmartMatcher.Score(item, "drift") > 0);
        Assert.True(SmartMatcher.Score(item, "автомобили") > 0);
        Assert.True(SmartMatcher.Score(item, "detailed") > 0);
        Assert.Equal(0, SmartMatcher.Score(item, "spaceship"));
    }

    [Fact]
    public void Rank_EmptyQuery_NotFilteredByMatcher()
    {
        Assert.Equal(1, SmartMatcher.Score(Item("Anything"), ""));
    }
}

public class BeamNgPathResolverTests
{
    [Fact]
    public void Resolve_ReadsUserFolderFromIni()
    {
        using var temp = new TempDirectory();
        var beamngDir = Path.Combine(temp.Path, "BeamNG");
        Directory.CreateDirectory(beamngDir);
        var iniPath = Path.Combine(beamngDir, "BeamNG.drive.ini");
        var userFolder = Path.Combine(temp.Path, "CustomUser");
        File.WriteAllText(iniPath, $"; comment\nuserFolder = \"{userFolder}\"\nother = 1\n");

        var resolver = new BeamNgPathResolver(temp.Path);
        var paths = resolver.Resolve();

        Assert.Equal(userFolder, paths.UserFolder);
        Assert.Equal(Path.Combine(userFolder, "mods"), paths.ModsFolder);
        Assert.Equal("INI", paths.Source);
        Assert.Equal(userFolder, paths.UserFolderFromIni);
        Assert.False(paths.ModsFolderExists);
    }

    [Fact]
    public void Resolve_RelativeUserFolder_IsResolvedAgainstIniDirectory()
    {
        using var temp = new TempDirectory();
        var beamngDir = Path.Combine(temp.Path, "BeamNG");
        Directory.CreateDirectory(beamngDir);
        var iniPath = Path.Combine(beamngDir, "BeamNG.drive.ini");
        File.WriteAllText(iniPath, "userFolder = ./profiles/main\n");

        var resolver = new BeamNgPathResolver(temp.Path);
        var paths = resolver.Resolve();

        Assert.True(paths.WasRelative);
        Assert.Equal(Path.GetFullPath(Path.Combine(beamngDir, "profiles", "main")), paths.UserFolder);
        Assert.Equal(Path.Combine(paths.UserFolder, "mods"), paths.ModsFolder);
    }

    [Fact]
    public void Resolve_MissingIniOrParameter_UsesStandardPath()
    {
        using var temp = new TempDirectory();
        var resolver = new BeamNgPathResolver(temp.Path);

        var paths = resolver.Resolve();

        Assert.Equal(Path.Combine(temp.Path, "BeamNG", "BeamNG.drive", "current"), paths.UserFolder);
        Assert.Equal(Path.Combine(temp.Path, "BeamNG", "BeamNG.drive", "current", "mods"), paths.ModsFolder);
        Assert.Equal("Стандартный путь", paths.Source);
        Assert.Null(paths.IniPath);

        var beamngDir = Path.Combine(temp.Path, "BeamNG");
        Directory.CreateDirectory(beamngDir);
        File.WriteAllText(Path.Combine(beamngDir, "BeamNG.drive.ini"), "somethingElse = 5\n");
        Assert.Equal("Стандартный путь", resolver.Resolve().Source);
    }

    [Fact]
    public void Resolve_ManualModsPathOverridesAutomaticFolder()
    {
        using var temp = new TempDirectory();
        var manual = Path.Combine(temp.Path, "MyMods");
        var paths = new BeamNgPathResolver(temp.Path).Resolve(manual);

        Assert.Equal(Path.GetFullPath(manual), paths.ModsFolder);
        Assert.Equal("Путь указан вручную", paths.Source);
    }

    [Fact]
    public void CreateModsFolder_CreatesMissingFolder_AndCheckReportsWritable()
    {
        using var temp = new TempDirectory();
        var resolver = new BeamNgPathResolver(temp.Path);
        var paths = resolver.Resolve();
        Assert.False(paths.ModsFolderExists);

        var error = resolver.CreateModsFolder(paths);
        Assert.Null(error);
        Assert.True(Directory.Exists(paths.ModsFolder));

        var check = resolver.Check(paths.ModsFolder);
        Assert.True(check.Exists);
        Assert.True(check.IsWritable);
    }

    [Fact]
    public void ReadUserFolder_EmptyOrComment_ReturnsNull()
    {
        Assert.Null(BeamNgPathResolver.ReadUserFolder("; userFolder = C:\\x\n"));
        Assert.Null(BeamNgPathResolver.ReadUserFolder("userFolder = \n"));
        Assert.Equal(@"D:\Games\BeamNG", BeamNgPathResolver.ReadUserFolder("userFolder=D:\\Games\\BeamNG\r\n"));
    }
}

/// <summary>Tiny in-process HTTP server for download and automation tests. No external network access.</summary>
internal sealed class TestHttpServer : IAsyncDisposable
{
    private readonly HttpListener _listener = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _loop;
    private int _active;
    private int _maxActive;

    public TestHttpServer()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        BaseUrl = $"http://127.0.0.1:{port}/";
        _listener.Prefixes.Add(BaseUrl);
        _listener.Start();
        _loop = Task.Run(LoopAsync);
    }

    public string BaseUrl { get; }

    public Func<HttpListenerContext, Task>? Handler { get; set; }

    public int MaxConcurrent => _maxActive;

    private async Task LoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            HttpListenerContext context;
            try
            {
                context = await _listener.GetContextAsync();
            }
            catch
            {
                break;
            }

            _ = Task.Run(async () =>
            {
                var active = Interlocked.Increment(ref _active);
                int max;
                do
                {
                    max = _maxActive;
                }
                while (active > max && Interlocked.CompareExchange(ref _maxActive, active, max) != max);

                try
                {
                    if (Handler is not null)
                    {
                        await Handler(context);
                    }
                    else
                    {
                        context.Response.StatusCode = 404;
                    }
                }
                catch
                {
                    try
                    {
                        context.Response.Abort();
                    }
                    catch
                    {
                        // ignored
                    }
                }
                finally
                {
                    Interlocked.Decrement(ref _active);
                    try
                    {
                        context.Response.Close();
                    }
                    catch
                    {
                        // ignored
                    }
                }
            });
        }
    }

    public static async Task WriteBytesAsync(HttpListenerContext context, byte[] data, string contentType = "application/zip", string? fileName = null, bool supportRange = true)
    {
        var request = context.Request;
        var response = context.Response;
        response.ContentType = contentType;
        if (!string.IsNullOrWhiteSpace(fileName))
        {
            response.AddHeader("Content-Disposition", $"attachment; filename=\"{fileName}\"");
        }

        var offset = 0;
        if (supportRange && request.Headers["Range"] is { } range && range.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
        {
            var part = range["bytes=".Length..].Split('-')[0];
            if (int.TryParse(part, out var start) && start < data.Length)
            {
                offset = start;
                response.StatusCode = 206;
                response.AddHeader("Content-Range", $"bytes {start}-{data.Length - 1}/{data.Length}");
            }
        }

        var length = data.Length - offset;
        response.ContentLength64 = length;
        await response.OutputStream.WriteAsync(data.AsMemory(offset, length));
        await response.OutputStream.FlushAsync();
    }

    public static async Task WriteTextAsync(HttpListenerContext context, string text, string contentType = "text/html; charset=utf-8", int status = 200)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        context.Response.StatusCode = status;
        await WriteBytesAsync(context, bytes, contentType, fileName: null, supportRange: false);
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        try
        {
            _listener.Stop();
            _listener.Close();
        }
        catch
        {
            // ignored
        }

        try
        {
            await _loop.WaitAsync(TimeSpan.FromSeconds(2));
        }
        catch
        {
            // ignored
        }

        _cts.Dispose();
    }
}
