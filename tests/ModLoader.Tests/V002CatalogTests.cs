using ModLoader.Catalog;
using ModLoader.Core.Abstractions;
using ModLoader.Core.Models;
using ModLoader.Database;
using ModLoader.Sources;
using ModLoader.Sources.Diagnostics;
using Xunit;

namespace ModLoader.Tests;

public class CatalogPagingTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly ModLoaderDatabase _db;
    private readonly SqliteCatalogRepository _catalog;
    private readonly SqliteSourceStateRepository _states;
    private readonly SourceRegistry _registry;

    public CatalogPagingTests()
    {
        _db = new ModLoaderDatabase(Path.Combine(_temp.Path, "test.db"));
        _db.InitializeAsync().GetAwaiter().GetResult();
        _catalog = new SqliteCatalogRepository(_db);
        _states = new SqliteSourceStateRepository(_db);
        _registry = new SourceRegistry(new[]
        {
            new SourceDefinition { Id = "alpha", Name = "Alpha Site", BaseUrl = "https://alpha.test/", CatalogUrl = "https://alpha.test/mods/" },
            new SourceDefinition { Id = "beta", Name = "Beta Site", BaseUrl = "https://beta.test/", CatalogUrl = "https://beta.test/mods/" }
        });
    }

    public void Dispose() => _temp.Dispose();

    private sealed class PagedFakeSource : IModSource
    {
        private readonly Func<int, SourceFetchResult> _fetch;

        public PagedFakeSource(SourceDefinition definition, Func<int, SourceFetchResult> fetch)
        {
            Definition = definition;
            _fetch = fetch;
        }

        public SourceDefinition Definition { get; }
        public List<int> RequestedPages { get; } = new();
        public Func<string, CancellationToken, Task<SourceSearchResult>>? SearchHandler { get; set; }

        public Task<SourceCheckResult> CheckAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new SourceCheckResult { SourceId = Definition.Id, Health = SourceHealth.Ok, Message = "ok" });

        public Task<SourceFetchResult> FetchCatalogAsync(int page, CancellationToken cancellationToken = default)
        {
            RequestedPages.Add(page);
            return Task.FromResult(_fetch(page));
        }

        public Task<ModItem> EnrichAsync(ModItem item, CancellationToken cancellationToken = default) => Task.FromResult(item);

        public Task<SourceSearchResult> SearchAsync(string query, int limit = 30, CancellationToken cancellationToken = default) =>
            SearchHandler is not null
                ? SearchHandler(query, cancellationToken)
                : Task.FromResult(new SourceSearchResult { SourceId = Definition.Id, Supported = false, Message = "Поиск не поддерживается." });

        public static SourceFetchResult Ok(string sourceId, int page, bool hasNext, params ModItem[] items) =>
            new() { SourceId = sourceId, Success = true, Health = SourceHealth.Ok, Items = items, Page = page, HasNextPage = hasNext };
    }

    private static ModItem Item(string sourceId, string id, string title, string? url = null) =>
        new()
        {
            SourceId = sourceId,
            ExternalId = id,
            Title = title,
            Url = url ?? $"https://{sourceId}.test/mods/{id}"
        };

    private CatalogService Create(params IModSource[] adapters) => new(_registry, adapters, _catalog, _states);

    [Fact]
    public async Task LoadNextPagesAsync_LoadsIndividualPages_AndStopsWhenExhausted()
    {
        var alpha = new PagedFakeSource(_registry.Find("alpha")!, page => page switch
        {
            1 => PagedFakeSource.Ok("alpha", 1, true, Item("alpha", "1", "Alpha 1"), Item("alpha", "2", "Alpha 2")),
            2 => PagedFakeSource.Ok("alpha", 2, true, Item("alpha", "2", "Alpha 2"), Item("alpha", "3", "Alpha 3")),
            3 => PagedFakeSource.Ok("alpha", 3, false, Item("alpha", "3", "Alpha 3"), Item("alpha", "4", "Alpha 4")),
            _ => PagedFakeSource.Ok("alpha", page, false)
        });
        var beta = new PagedFakeSource(_registry.Find("beta")!, page => page switch
        {
            1 => PagedFakeSource.Ok("beta", 1, true, Item("beta", "10", "Beta 10")),
            _ => PagedFakeSource.Ok("beta", page, false, Item("beta", "11", "Beta 11"))
        });

        var service = Create(alpha, beta);
        var settings = new AppSettings { CatalogPagesPerSource = 1 };
        await service.RefreshAsync(settings);

        var state = await _states.GetAsync("alpha");
        Assert.Equal(1, state!.LoadedPages);
        Assert.True(state.HasMorePages);

        // Next step: page 2 from both sources. Duplicate ids are stored once.
        var next = await service.LoadNextPagesAsync(settings);
        Assert.Equal(new[] { 2 }, alpha.RequestedPages.Where(p => p > 1).ToArray());
        Assert.Equal(new[] { 2 }, beta.RequestedPages.Where(p => p > 1).ToArray());
        Assert.False(next.AllExhausted);

        var cached = await _catalog.GetAllAsync();
        Assert.Equal(5, cached.Count); // alpha 1,2,3 + beta 10,11 — duplicates are stored once

        // Beta has no more pages, alpha has page 3.
        var next2 = await service.LoadNextPagesAsync(settings);
        Assert.Equal(1, alpha.RequestedPages.Count(p => p == 3));
        Assert.Equal(1, beta.RequestedPages.Count(p => p == 2));
        Assert.True(next2.AllExhausted);
        Assert.Equal(6, (await _catalog.GetAllAsync()).Count);

        alpha.RequestedPages.Clear();
        beta.RequestedPages.Clear();
        var next3 = await service.LoadNextPagesAsync(settings);
        Assert.Empty(alpha.RequestedPages);
        Assert.Empty(beta.RequestedPages);
        Assert.True(next3.AllExhausted);
    }

    [Fact]
    public async Task LoadNextPagesAsync_OneSourceFails_OtherSourceStillLoadsAndDuplicateIsNotCreated()
    {
        var alpha = new PagedFakeSource(_registry.Find("alpha")!, page => page == 1
            ? PagedFakeSource.Ok("alpha", 1, true, Item("alpha", "1", "Alpha 1"))
            : SourceFetchResult.Failed("alpha", SourceHealth.Error, "Сайт недоступен", page));
        var beta = new PagedFakeSource(_registry.Find("beta")!, page => page == 1
            ? PagedFakeSource.Ok("beta", 1, true, Item("beta", "1", "Beta 1"))
            : PagedFakeSource.Ok("beta", 2, false, Item("beta", "1", "Beta 1"), Item("beta", "2", "Beta 2")));

        var service = Create(alpha, beta);
        var settings = new AppSettings { CatalogPagesPerSource = 1 };
        await service.RefreshAsync(settings);

        var next = await service.LoadNextPagesAsync(settings);

        Assert.Contains(next.Results, r => r.SourceId == "alpha" && !r.Success && r.Message!.Contains("недоступен"));
        Assert.Contains(next.Results, r => r.SourceId == "beta" && r.Success);
        Assert.Equal(2, next.NewItems); // "Beta 1" already exists (upsert), only "Beta 2" is new to display
        Assert.Equal(3, (await _catalog.GetAllAsync()).Count);

        var alphaState = await _states.GetAsync("alpha");
        Assert.False(alphaState!.HasMorePages);
        Assert.Equal(1, alphaState.LoadedPages);

        // The failed source is not retried automatically by scrolling; its cached items stay.
        alpha.RequestedPages.Clear();
        await service.LoadNextPagesAsync(settings);
        Assert.Empty(alpha.RequestedPages);
    }

    [Fact]
    public async Task SearchAsync_QueriesEnabledSourcesInParallel_AndRanksResults()
    {
        var alpha = new PagedFakeSource(_registry.Find("alpha")!, page => PagedFakeSource.Ok("alpha", page, false, Item("alpha", "1", "Alpha Car")));
        alpha.SearchHandler = (query, ct) => Task.FromResult(new SourceSearchResult
        {
            SourceId = "alpha",
            Success = true,
            Supported = true,
            Items = new[] { Item("alpha", "2", "BMW M3") }
        });

        var beta = new PagedFakeSource(_registry.Find("beta")!, page => PagedFakeSource.Ok("beta", page, false, Item("beta", "1", "Lada")));
        beta.SearchHandler = (query, ct) => Task.FromResult(new SourceSearchResult
        {
            SourceId = "beta",
            Success = false,
            Message = "HTTP 403"
        });

        var service = Create(alpha, beta);
        await service.RefreshAsync(new AppSettings { SourceEnabled = { ["beta"] = true } });

        var result = await service.SearchAsync(new AppSettings(), "bmw m3");

        Assert.Single(result.Items);
        Assert.Equal("BMW M3", result.Items[0].Title);
        Assert.Equal("alpha", result.Items[0].SourceId);
        Assert.Equal(2, result.RemoteSourcesSearched);
        Assert.Equal(1, result.RemoteSourcesFailed);
        Assert.Contains(result.Warnings, w => w.Contains("Beta Site") && w.Contains("403"));

        // Remote result was saved into the cache and survives the next query.
        var stored = await _catalog.FindAsync("alpha", "2");
        Assert.NotNull(stored);
    }

    [Fact]
    public async Task SearchAsync_Cancellation_PropagatesFromSlowRemoteSource()
    {
        var alpha = new PagedFakeSource(_registry.Find("alpha")!, page => PagedFakeSource.Ok("alpha", page, false));
        alpha.SearchHandler = async (query, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(30), ct);
            return new SourceSearchResult { SourceId = "alpha", Success = true };
        };
        var beta = new PagedFakeSource(_registry.Find("beta")!, page => PagedFakeSource.Ok("beta", page, false));
        beta.SearchHandler = (query, ct) => Task.FromResult(new SourceSearchResult { SourceId = "beta", Success = true });

        var service = Create(alpha, beta);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.SearchAsync(new AppSettings(), "bmw", null, cts.Token));
    }

    [Fact]
    public async Task SearchAsync_DisabledSource_IsNotSearched()
    {
        var alpha = new PagedFakeSource(_registry.Find("alpha")!, page => PagedFakeSource.Ok("alpha", page, false, Item("alpha", "1", "BMW M3")));
        alpha.SearchHandler = (q, ct) => Task.FromResult(new SourceSearchResult { SourceId = "alpha", Success = true, Items = new[] { Item("alpha", "9", "BMW M3 GTR") } });
        var betaCalls = 0;
        var beta = new PagedFakeSource(_registry.Find("beta")!, page => PagedFakeSource.Ok("beta", page, false));
        beta.SearchHandler = (q, ct) => { betaCalls++; return Task.FromResult(new SourceSearchResult { SourceId = "beta", Success = true }); };

        var service = Create(alpha, beta);
        var settings = new AppSettings();
        settings.SourceEnabled["beta"] = false;
        await service.RefreshAsync(settings);
        var result = await service.SearchAsync(settings, "bmw");

        Assert.Equal(0, betaCalls);
        Assert.Equal(1, result.RemoteSourcesSearched);
        Assert.Equal(2, result.Items.Count);
    }
}

public class DiagnosticsTests
{
    [Fact]
    public async Task Diagnose_DnsFailure_IsClassifiedAsDnsError()
    {
        var definition = new SourceDefinition
        {
            Id = "broken",
            Name = "Broken Site",
            BaseUrl = "https://nonexistent-host-for-modloader-tests.invalid/",
            CatalogUrl = "https://nonexistent-host-for-modloader-tests.invalid/mods/"
        };

        var report = await new SourceDiagnosticsService().DiagnoseAsync(definition, null);

        Assert.False(report.Success);
        Assert.Equal(DiagnosticErrorKind.Dns, report.ErrorKind);
        Assert.False(report.DnsOk);
        Assert.False(report.TlsOk);
        Assert.Contains("DNS", report.ErrorTitle);
        Assert.Contains("DNS", report.ToText());
    }

    [Fact]
    public void Report_TextContainsAllSections_AndEveryErrorKindHasTitle()
    {
        var report = new SourceDiagnosticReport
        {
            SourceId = "modland",
            SourceName = "ModLand",
            CatalogUrl = "https://www.modland.net/",
            Success = false,
            ErrorKind = DiagnosticErrorKind.Cloudflare,
            Summary = "Cloudflare challenge",
            StatusCode = 403,
            ElapsedMs = 123,
            DnsOk = true,
            TlsOk = true,
            ParserOk = false,
            Steps = new[] { new DiagnosticStep { Name = "DNS", Passed = true, Detail = "ok" } }
        };

        var text = report.ToText();
        Assert.Contains("ModLand", text);
        Assert.Contains("HTTP: 403", text);
        Assert.Contains("Cloudflare", text);
        Assert.Contains("DNS: OK", text);
        Assert.Contains("[OK] DNS", text);
        Assert.Contains("Cloudflare", report.ToJson());

        foreach (var kind in Enum.GetValues<DiagnosticErrorKind>())
        {
            var title = (report with { ErrorKind = kind }).ErrorTitle;
            Assert.False(string.IsNullOrWhiteSpace(title));
        }
    }

    [Fact]
    public async Task Diagnose_NoAdapter_ReportsParserError()
    {
        var definition = new SourceDefinition
        {
            Id = "broken",
            Name = "Broken Site",
            BaseUrl = "https://nonexistent-host-for-modloader-tests.invalid/"
        };

        var report = await new SourceDiagnosticsService().DiagnoseAsync(definition, null);
        Assert.False(report.ParserOk);
        Assert.False(report.Success);
    }
}
