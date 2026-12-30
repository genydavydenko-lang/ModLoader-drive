using ModLoader.Catalog;
using ModLoader.Core.Abstractions;
using ModLoader.Core.Models;
using ModLoader.Database;
using ModLoader.Sources;
using Xunit;

namespace ModLoader.Tests;

public class CatalogServiceTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly ModLoaderDatabase _db;
    private readonly SqliteCatalogRepository _catalog;
    private readonly SqliteSourceStateRepository _states;
    private readonly SourceRegistry _registry;

    public CatalogServiceTests()
    {
        _db = new ModLoaderDatabase(Path.Combine(_temp.Path, "test.db"));
        _db.InitializeAsync().GetAwaiter().GetResult();
        _catalog = new SqliteCatalogRepository(_db);
        _states = new SqliteSourceStateRepository(_db);
        _registry = new SourceRegistry(new[]
        {
            new SourceDefinition { Id = "alpha", Name = "Alpha Site", BaseUrl = "https://alpha.test/", CatalogUrl = "https://alpha.test/mods/" },
            new SourceDefinition { Id = "beta", Name = "Beta Site", BaseUrl = "https://beta.test/", CatalogUrl = "https://beta.test/mods/" },
            new SourceDefinition { Id = "gamma", Name = "Gamma Site", BaseUrl = "https://gamma.test/", CatalogUrl = "https://gamma.test/mods/" }
        });
    }

    public void Dispose() => _temp.Dispose();

    private sealed class FakeSource : IModSource
    {
        private readonly Func<int, CancellationToken, Task<SourceFetchResult>> _fetch;
        private readonly Func<ModItem, ModItem>? _enrich;

        public FakeSource(SourceDefinition definition, Func<int, CancellationToken, Task<SourceFetchResult>> fetch, Func<ModItem, ModItem>? enrich = null)
        {
            Definition = definition;
            _fetch = fetch;
            _enrich = enrich;
        }

        public SourceDefinition Definition { get; }

        public List<int> RequestedPages { get; } = new();

        public Task<SourceCheckResult> CheckAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new SourceCheckResult { SourceId = Definition.Id, Health = SourceHealth.Ok, Message = "ok" });

        public Task<SourceFetchResult> FetchCatalogAsync(int page, CancellationToken cancellationToken = default)
        {
            RequestedPages.Add(page);
            return _fetch(page, cancellationToken);
        }

        public Task<ModItem> EnrichAsync(ModItem item, CancellationToken cancellationToken = default) =>
            Task.FromResult(_enrich is null ? item : _enrich(item));

        public static SourceFetchResult Ok(string sourceId, int page, bool hasNext, params ModItem[] items) =>
            new() { SourceId = sourceId, Success = true, Health = SourceHealth.Ok, Items = items, Page = page, HasNextPage = hasNext };

        public static SourceFetchResult Fail(string sourceId) =>
            SourceFetchResult.Failed(sourceId, SourceHealth.Error, "Сайт недоступен");
    }

    private static ModItem Item(string sourceId, string externalId, string title, long? downloads = null) =>
        new()
        {
            SourceId = sourceId,
            ExternalId = externalId,
            Title = title,
            Url = $"https://{sourceId}.test/mods/{externalId}",
            ImageUrl = $"https://{sourceId}.test/img/{externalId}.jpg",
            Description = "Описание " + title,
            Downloads = downloads
        };

    private CatalogService CreateService(params IModSource[] adapters) =>
        new(_registry, adapters, _catalog, _states);

    private static AppSettings AllEnabled(int pages = 1) => new() { CatalogPagesPerSource = pages };

    [Fact]
    public async Task RefreshAsync_OneFailingSource_DoesNotStopOthers()
    {
        var alpha = new FakeSource(_registry.Find("alpha")!, (page, ct) =>
            Task.FromResult(FakeSource.Ok("alpha", page, false, Item("alpha", "1", "Alpha Mod 1"), Item("alpha", "2", "Alpha Mod 2"))));
        var beta = new FakeSource(_registry.Find("beta")!, (page, ct) =>
            Task.FromResult(FakeSource.Fail("beta")));
        var gamma = new FakeSource(_registry.Find("gamma")!, (page, ct) =>
            Task.FromResult(FakeSource.Ok("gamma", page, false, Item("gamma", "1", "Gamma Mod"))));
        var service = CreateService(alpha, beta, gamma);

        var summary = await service.RefreshAsync(AllEnabled());

        Assert.Equal(3, summary.Results.Count);
        Assert.Equal(2, summary.SucceededSources);
        Assert.Equal(1, summary.FailedSources);
        Assert.Equal(3, summary.TotalItems);

        var query = await service.QueryAsync(new CatalogQuery());
        Assert.Equal(3, query.Items.Count);
        Assert.Equal(3, query.TotalCached);

        var states = (await _states.GetAllAsync()).ToDictionary(s => s.SourceId);
        Assert.Equal(SourceHealth.Ok, states["alpha"].Health);
        Assert.Equal(2, states["alpha"].ItemCount);
        Assert.Equal(SourceHealth.Error, states["beta"].Health);
        Assert.Contains("недоступен", states["beta"].Message);
        Assert.Equal(SourceHealth.Ok, states["gamma"].Health);

        var overviews = await service.GetSourcesAsync(AllEnabled());
        Assert.Equal(2, overviews.Single(o => o.Definition.Id == "alpha").CachedItemCount);
        Assert.Equal(0, overviews.Single(o => o.Definition.Id == "beta").CachedItemCount);
    }

    [Fact]
    public async Task RefreshAsync_SameTitleFromDifferentSources_StaysSeparate()
    {
        var alpha = new FakeSource(_registry.Find("alpha")!, (page, ct) =>
            Task.FromResult(FakeSource.Ok("alpha", page, false, Item("alpha", "77", "Same Title"))));
        var beta = new FakeSource(_registry.Find("beta")!, (page, ct) =>
            Task.FromResult(FakeSource.Ok("beta", page, false, Item("beta", "77", "Same Title"))));
        var service = CreateService(alpha, beta);

        await service.RefreshAsync(AllEnabled());
        var query = await service.QueryAsync(new CatalogQuery());

        Assert.Equal(2, query.Items.Count);
        Assert.Equal(new[] { "alpha:77", "beta:77" }, query.Items.Select(i => i.Key).OrderBy(k => k).ToArray());
        Assert.Equal(2, query.CountBySource["alpha"] + query.CountBySource["beta"]);
    }

    [Fact]
    public async Task RefreshAsync_DisabledSource_IsNotRequested()
    {
        var betaCalls = 0;
        var alpha = new FakeSource(_registry.Find("alpha")!, (page, ct) =>
            Task.FromResult(FakeSource.Ok("alpha", page, false, Item("alpha", "1", "Alpha Mod"))));
        var beta = new FakeSource(_registry.Find("beta")!, (page, ct) =>
        {
            betaCalls++;
            return Task.FromResult(FakeSource.Ok("beta", page, false, Item("beta", "1", "Beta Mod")));
        });
        var service = CreateService(alpha, beta);

        var settings = AllEnabled();
        settings.SourceEnabled["beta"] = false;
        var summary = await service.RefreshAsync(settings);

        Assert.Equal(0, betaCalls);
        var onlyResult = Assert.Single(summary.Results);
        Assert.Equal("alpha", onlyResult.SourceId);
    }

    [Fact]
    public async Task RefreshAsync_LoadsConfiguredPages_AndStopsAtLastPage()
    {
        var alpha = new FakeSource(_registry.Find("alpha")!, (page, ct) => Task.FromResult(page switch
        {
            1 => FakeSource.Ok("alpha", 1, true, Item("alpha", "1", "Page 1 Mod")),
            2 => FakeSource.Ok("alpha", 2, true, Item("alpha", "2", "Page 2 Mod")),
            _ => FakeSource.Ok("alpha", page, false, Item("alpha", "3", "Page 3 Mod"))
        }));
        var service = CreateService(alpha);

        await service.RefreshAsync(AllEnabled(pages: 2));

        Assert.Equal(new[] { 1, 2 }, alpha.RequestedPages.ToArray());
        var query = await service.QueryAsync(new CatalogQuery());
        Assert.Equal(2, query.Items.Count);

        // The next refresh replaces the cache of the source instead of appending duplicates.
        alpha.RequestedPages.Clear();
        await service.RefreshAsync(AllEnabled(pages: 1));
        query = await service.QueryAsync(new CatalogQuery());
        Assert.Single(query.Items);
        Assert.Equal("1", query.Items[0].ExternalId);
    }

    [Fact]
    public async Task Query_SearchesFiltersAndSorts()
    {
        var alpha = new FakeSource(_registry.Find("alpha")!, (page, ct) => Task.FromResult(FakeSource.Ok("alpha", page, false,
            Item("alpha", "1", "Zebra Car", downloads: 50),
            Item("alpha", "2", "Alpha Car", downloads: 5))));
        var beta = new FakeSource(_registry.Find("beta")!, (page, ct) => Task.FromResult(FakeSource.Ok("beta", page, false,
            Item("beta", "1", "Beta Car", downloads: 100))));
        var service = CreateService(alpha, beta);
        await service.RefreshAsync(AllEnabled());

        var byTitleAsc = await service.QueryAsync(new CatalogQuery { Sort = CatalogSort.TitleAscending });
        Assert.Equal(new[] { "Alpha Car", "Beta Car", "Zebra Car" }, byTitleAsc.Items.Select(i => i.Title).ToArray());

        var byTitleDesc = await service.QueryAsync(new CatalogQuery { Sort = CatalogSort.TitleDescending });
        Assert.Equal(new[] { "Zebra Car", "Beta Car", "Alpha Car" }, byTitleDesc.Items.Select(i => i.Title).ToArray());

        var byDownloads = await service.QueryAsync(new CatalogQuery { Sort = CatalogSort.DownloadsDescending });
        Assert.Equal(new[] { "Beta Car", "Zebra Car", "Alpha Car" }, byDownloads.Items.Select(i => i.Title).ToArray());

        var bySource = await service.QueryAsync(new CatalogQuery { Sort = CatalogSort.Source });
        Assert.Equal(new[] { "Alpha Car", "Zebra Car", "Beta Car" }, bySource.Items.Select(i => i.Title).ToArray());

        var search = await service.QueryAsync(new CatalogQuery { SearchText = "zebra" });
        Assert.Equal("Zebra Car", Assert.Single(search.Items).Title);

        var filter = await service.QueryAsync(new CatalogQuery { SourceIds = new HashSet<string> { "beta" }, SearchText = "car" });
        Assert.Equal("Beta Car", Assert.Single(filter.Items).Title);
        Assert.Equal(3, filter.TotalCached);
    }

    [Fact]
    public async Task RefreshAsync_PropagatesCancellation()
    {
        using var cts = new CancellationTokenSource();
        var alpha = new FakeSource(_registry.Find("alpha")!, async (page, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(30), ct);
            return FakeSource.Ok("alpha", page, false);
        });
        var service = CreateService(alpha);

        var task = service.RefreshAsync(AllEnabled(), null, cts.Token);
        cts.CancelAfter(TimeSpan.FromMilliseconds(100));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
    }

    [Fact]
    public async Task EnrichAsync_StoresDownloadLinkInDatabase()
    {
        var alpha = new FakeSource(
            _registry.Find("alpha")!,
            (page, ct) => Task.FromResult(FakeSource.Ok("alpha", page, false, Item("alpha", "1", "Alpha Mod"))),
            enrich => enrich with { DownloadUrl = "https://alpha.test/download/1", Author = "Author" });
        var service = CreateService(alpha);
        await service.RefreshAsync(AllEnabled());

        var stored = Assert.Single((await service.QueryAsync(new CatalogQuery())).Items);
        Assert.Null(stored.DownloadUrl);

        var enriched = await service.EnrichAsync(stored);
        Assert.Equal("https://alpha.test/download/1", enriched.DownloadUrl);
        Assert.Equal("https://alpha.test/download/1", enriched.EffectiveDownloadUrl);
        Assert.Equal("Author", enriched.Author);

        var reloaded = await _catalog.FindAsync("alpha", "1");
        Assert.NotNull(reloaded);
        Assert.Equal("https://alpha.test/download/1", reloaded!.DownloadUrl);
    }

    [Fact]
    public async Task Items_SurviveRestart_BecauseCacheIsInDatabase()
    {
        var alpha = new FakeSource(_registry.Find("alpha")!, (page, ct) =>
            Task.FromResult(FakeSource.Ok("alpha", page, false, Item("alpha", "1", "Alpha Mod"))));
        await CreateService(alpha).RefreshAsync(AllEnabled());

        // New service instance on the same database file, like after an application restart.
        var db2 = new ModLoaderDatabase(_db.DatabasePath);
        var service2 = new CatalogService(_registry, Array.Empty<IModSource>(), new SqliteCatalogRepository(db2), new SqliteSourceStateRepository(db2));

        var query = await service2.QueryAsync(new CatalogQuery());
        Assert.Equal("Alpha Mod", Assert.Single(query.Items).Title);
    }
}
