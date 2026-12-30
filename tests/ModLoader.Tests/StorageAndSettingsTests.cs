using ModLoader.Core.Models;
using ModLoader.Database;
using ModLoader.Settings;
using Xunit;

namespace ModLoader.Tests;

public class StorageAndSettingsTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly ModLoaderDatabase _db;

    public StorageAndSettingsTests()
    {
        _db = new ModLoaderDatabase(Path.Combine(_temp.Path, "data", "modloader.db"));
    }

    public void Dispose() => _temp.Dispose();

    [Fact]
    public async Task Initialize_CreatesDatabaseFile_AndCanRunTwice()
    {
        await _db.InitializeAsync();
        await _db.InitializeAsync();

        Assert.True(File.Exists(_db.DatabasePath));
    }

    [Fact]
    public async Task SettingsService_SavesAndLoadsValues()
    {
        await _db.InitializeAsync();
        var service = new SettingsService(new SqliteSettingsRepository(_db));

        var loadedEmpty = await service.LoadAsync();
        Assert.Null(loadedEmpty.GamePath);

        await service.SetGamePathAsync(@"D:\Games\BeamNG.drive");
        var settings = await service.LoadAsync();
        Assert.Equal(@"D:\Games\BeamNG.drive", settings.GamePath);

        settings.SourceEnabled["modland"] = false;
        settings.CatalogPagesPerSource = 2;
        await service.SaveAsync(settings);

        // New service instance, like after a restart.
        var service2 = new SettingsService(new SqliteSettingsRepository(_db));
        var reloaded = await service2.LoadAsync();

        Assert.Equal(@"D:\Games\BeamNG.drive", reloaded.GamePath);
        Assert.False(reloaded.SourceEnabled["modland"]);
        Assert.Equal(2, reloaded.CatalogPagesPerSource);
        Assert.True(reloaded.IsSourceEnabled("stmods", true));
    }

    [Fact]
    public async Task SettingsService_CorruptJson_FallsBackToDefaults()
    {
        await _db.InitializeAsync();
        var repository = new SqliteSettingsRepository(_db);
        await repository.SetAsync(SettingsService.SettingsKey, "{ not valid json");
        var service = new SettingsService(repository);

        var loaded = await service.LoadAsync();

        Assert.Null(loaded.GamePath);
        Assert.Equal(AppSettings.DefaultCatalogPagesPerSource, loaded.CatalogPagesPerSource);
    }

    [Fact]
    public async Task SettingsService_ClampsPageCount()
    {
        await _db.InitializeAsync();
        var service = new SettingsService(new SqliteSettingsRepository(_db));

        await service.SaveAsync(new AppSettings { CatalogPagesPerSource = 999 });
        Assert.Equal(AppSettings.MaxCatalogPagesPerSource, service.Current.CatalogPagesPerSource);

        await service.SaveAsync(new AppSettings { CatalogPagesPerSource = 0 });
        Assert.Equal(AppSettings.DefaultCatalogPagesPerSource, service.Current.CatalogPagesPerSource);
    }

    [Fact]
    public async Task DownloadRepository_AddsListsAndClears()
    {
        await _db.InitializeAsync();
        var repository = new SqliteDownloadRepository(_db);

        var first = await repository.AddAsync("stmods", "1", "Mod 1", "https://stmods.org/1");
        var second = await repository.AddAsync("vgtimes", "2", "Mod 2", "https://vgtimes.ru/2");

        Assert.True(first.Id > 0);
        Assert.True(second.Id > first.Id);

        var list = await repository.GetRecentAsync(10);
        Assert.Equal(2, list.Count);
        Assert.Equal("Mod 2", list[0].Title);
        Assert.Equal("https://stmods.org/1", list[1].Url);

        await repository.ClearAsync();
        Assert.Empty(await repository.GetRecentAsync(10));
    }

    [Fact]
    public async Task SourceStateRepository_SavesAndReads()
    {
        await _db.InitializeAsync();
        var repository = new SqliteSourceStateRepository(_db);
        Assert.Null(await repository.GetAsync("stmods"));

        var checkedAt = new DateTimeOffset(2026, 12, 30, 10, 30, 0, TimeSpan.Zero);
        await repository.SaveAsync(new SourceState
        {
            SourceId = "stmods",
            Health = SourceHealth.Ok,
            Message = "Загружено материалов: 9",
            LastCheckedAt = checkedAt,
            ItemCount = 9
        });

        var saved = await repository.GetAsync("stmods");
        Assert.NotNull(saved);
        Assert.Equal(SourceHealth.Ok, saved!.Health);
        Assert.Equal(9, saved.ItemCount);
        Assert.Equal("Загружено материалов: 9", saved.Message);
        Assert.Equal(checkedAt, saved.LastCheckedAt);
    }

    [Fact]
    public async Task CatalogRepository_RoundTripsAllFields()
    {
        await _db.InitializeAsync();
        var repository = new SqliteCatalogRepository(_db);
        var published = new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);
        var fetched = new DateTimeOffset(2026, 12, 30, 9, 0, 0, TimeSpan.Zero);
        var item = new ModItem
        {
            SourceId = "vgtimes",
            ExternalId = "103033",
            Title = "Mercedes-Benz GLS",
            Url = "https://vgtimes.ru/games/beamng.drive/files/103033-mercedes.html",
            ImageUrl = "https://files.vgtimes.ru/thumb.webp",
            Description = "Описание",
            Author = "Unlimited Mods",
            DownloadUrl = "https://vgtimes.ru/index.php?do=files&op=showfile&lid=103033",
            Downloads = 189,
            Category = "Автомобили",
            PublishedAt = published,
            FetchedAt = fetched
        };

        await repository.ReplaceSourceItemsAsync("vgtimes", new[] { item });
        var loaded = await repository.FindAsync("vgtimes", "103033");

        Assert.NotNull(loaded);
        Assert.Equal(item.Title, loaded!.Title);
        Assert.Equal(item.Url, loaded.Url);
        Assert.Equal(item.ImageUrl, loaded.ImageUrl);
        Assert.Equal(item.Description, loaded.Description);
        Assert.Equal(item.Author, loaded.Author);
        Assert.Equal(item.DownloadUrl, loaded.DownloadUrl);
        Assert.Equal(item.Downloads, loaded.Downloads);
        Assert.Equal(item.Category, loaded.Category);
        Assert.Equal(published, loaded.PublishedAt);
        Assert.Equal(fetched, loaded.FetchedAt);
        Assert.Null(await repository.FindAsync("vgtimes", "missing"));
    }
}
