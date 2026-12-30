using ModLoader.Sources.Parsing;
using Xunit;

namespace ModLoader.Tests;

public class ModsGamingParserTests
{
    private static readonly Uri ListUri = new("https://modsgaming.ru/load/beamng_drive/35-3");
    private static readonly DateTimeOffset FetchedAt = new(2026, 12, 30, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void ParseCatalog_ExtractsRealItemsFromFixture()
    {
        var page = ModsGamingParser.ParseCatalog(Fixtures.Load("modsgaming_list.html"), ListUri, FetchedAt);

        Assert.Equal(10, page.Items.Count);
        Assert.True(page.HasNextPage);

        var first = page.Items[0];
        Assert.Equal("modsgaming", first.SourceId);
        Assert.Equal("162548", first.ExternalId);
        Assert.Equal("МОД Bmw E30 v2.8 (0.41.x) ДЛЯ BEAMNG.DRIVE", first.Title);
        Assert.Equal("https://modsgaming.ru/load/beamng_drive/mashiny/mod_bmw_e30_v2_8_0_41_x_dlja_beamng_drive/38-1-0-162548", first.Url);
        Assert.Equal("https://modsgaming.ru/_ld/1625/37298306.jpg", first.ImageUrl);
        Assert.Contains("В настоящее мод BMW E30", first.Description);
        Assert.Equal(1120, first.Downloads);
        Assert.Equal("BeamNG Машины", first.Category);
        Assert.All(page.Items, i =>
        {
            Assert.StartsWith("https://modsgaming.ru/", i.Url);
            Assert.False(string.IsNullOrWhiteSpace(i.Title));
            Assert.NotEqual(0, i.Downloads ?? 0);
        });
        Assert.Equal(page.Items.Count, page.Items.Select(i => i.Url).Distinct().Count());
    }

    [Fact]
    public void ParseDetails_ReadsDownloadLinkAndAuthor()
    {
        var details = ModsGamingParser.ParseDetails(Fixtures.Load("modsgaming_item.html"));

        Assert.Equal("https://modsgaming.ru/load/0-0-1-162548-20", details.DownloadUrl);
        Assert.Equal("Ugnius 00", details.Author);
    }

    [Theory]
    [InlineData(1, "https://modsgaming.ru/load/beamng_drive/35-3")]
    [InlineData(2, "https://modsgaming.ru/load/beamng_drive/35-2")]
    [InlineData(5, "https://modsgaming.ru/load/beamng_drive/35-5")]
    public void BuildPageUrl_UsesUcozPagination(int page, string expected)
    {
        Assert.Equal(expected, ModsGamingParser.BuildPageUrl(ListUri, page).AbsoluteUri);
    }
}

public class STModsParserTests
{
    private static readonly Uri ListUri = new("https://stmods.org/beamng_drive/mods/");
    private static readonly DateTimeOffset FetchedAt = new(2026, 12, 30, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void ParseCatalog_ExtractsRealItemsFromFixture()
    {
        var page = STModsParser.ParseCatalog(Fixtures.Load("stmods_list.html"), ListUri, FetchedAt);

        Assert.Equal(9, page.Items.Count);
        Assert.True(page.HasNextPage);

        var first = page.Items[0];
        Assert.Equal("stmods", first.SourceId);
        Assert.Equal("118272", first.ExternalId);
        Assert.Equal("BMW M135i (F40) (2023)", first.Title);
        Assert.Equal("https://stmods.org/beamng_drive/mods/bmw_m135i_f40_2023_by_dino12507_for_beamng/", first.Url);
        Assert.StartsWith("https://stmods.org/beamng_drive/mods/bmw_m135i_f40_2023_by_dino12507_for_beamng/bmw_m135i_f40_2023_by_dino12507_for_beamng_img1pre.jpg", first.ImageUrl);
        Assert.Contains("Качественная модель экстерьера", first.Description);
        Assert.Equal("Dino12507", first.Author);
        Assert.Equal(191, first.Downloads);
        Assert.All(page.Items, i =>
        {
            Assert.StartsWith("https://stmods.org/beamng_drive/mods/", i.Url);
            Assert.False(string.IsNullOrWhiteSpace(i.Author));
        });
    }

    [Fact]
    public void ParseDetails_ReadsDownloadLinkAndAuthor()
    {
        var details = STModsParser.ParseDetails(Fixtures.Load("stmods_item.html"));

        Assert.NotNull(details.DownloadUrl);
        Assert.StartsWith("https://stmods.org/download_file.php?update_id=", details.DownloadUrl);
        Assert.Equal("Dino12507", details.Author);
    }

    [Fact]
    public void BuildPageUrl_AddsPageQuery()
    {
        Assert.Equal("https://stmods.org/beamng_drive/mods/", STModsParser.BuildPageUrl(ListUri, 1).AbsoluteUri);
        Assert.Equal("https://stmods.org/beamng_drive/mods/?page=3", STModsParser.BuildPageUrl(ListUri, 3).AbsoluteUri);
    }
}

public class VGTimesParserTests
{
    private static readonly Uri ListUri = new("https://vgtimes.ru/games/beamng.drive/files/mods-skins/");
    private static readonly DateTimeOffset FetchedAt = new(2026, 12, 30, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void ParseCatalog_ExtractsRealItemsFromFixture()
    {
        var page = VGTimesParser.ParseCatalog(Fixtures.Load("vgtimes_list.html"), ListUri, FetchedAt);

        Assert.Equal(15, page.Items.Count);
        Assert.True(page.HasNextPage);

        var first = page.Items[0];
        Assert.Equal("vgtimes", first.SourceId);
        Assert.Equal("103033", first.ExternalId);
        Assert.Equal("Mercedes-Benz GLS (X167) / Maybach / AMG Pack v1.0 (0.41.x)", first.Title);
        Assert.Equal("https://vgtimes.ru/games/beamng.drive/files/103033-mercedes-benz-gls-x167-maybach-amg-pack.html", first.Url);
        Assert.StartsWith("https://files.vgtimes.ru/download/posts/2026-12/thumbs/mercedes-benz-gls-x167-maybach-amg-pack_", first.ImageUrl);
        Assert.StartsWith("Данный мод добавляет в BeamNG.drive", first.Description);
        Assert.DoesNotContain("Скачать", first.Description);
        Assert.Equal("Unlimited Mods, den1231", first.Author);
        Assert.Equal(189, first.Downloads);
        Assert.Equal("Автомобили", first.Category);
        Assert.All(page.Items, i =>
        {
            Assert.Matches(@"^\d+$", i.ExternalId);
            Assert.StartsWith("https://vgtimes.ru/games/beamng.drive/files/", i.Url);
        });
    }

    [Fact]
    public void ParseDetails_ReadsDownloadLink()
    {
        var details = VGTimesParser.ParseDetails(Fixtures.Load("vgtimes_item.html"));

        Assert.Equal("https://vgtimes.ru/index.php?do=files&op=showfile&v2=0&lid=103033", details.DownloadUrl);
    }

    [Fact]
    public void BuildPageUrl_UsesPagePath()
    {
        Assert.Equal("https://vgtimes.ru/games/beamng.drive/files/mods-skins/", VGTimesParser.BuildPageUrl(ListUri, 1).AbsoluteUri);
        Assert.Equal("https://vgtimes.ru/games/beamng.drive/files/mods-skins/page/2/", VGTimesParser.BuildPageUrl(ListUri, 2).AbsoluteUri);
    }
}

public class ModLandTests
{
    private static readonly Uri ListUri = new("https://www.modland.net/beamng.drive-mods/search/r/t");

    [Fact]
    public void BlockDetection_RecognisesRealCloudflareBlockPage()
    {
        var body = Fixtures.Load("modland_blocked.html");
        Assert.True(ModLoader.Sources.Http.BlockDetection.IsBlocked(403, body));
    }

    [Fact]
    public void ParseCatalog_BlockedPage_ReturnsNoItemsWithoutThrowing()
    {
        var page = ModLandParser.ParseCatalog(Fixtures.Load("modland_blocked.html"), ListUri, DateTimeOffset.UtcNow);
        Assert.Empty(page.Items);
    }

    [Fact]
    public async Task Adapter_OnCloudflareBlock_ReportsBlocked()
    {
        var handler = new StubHttpHandler(403, Fixtures.Load("modland_blocked.html"));
        var definition = new ModLoader.Core.Models.SourceDefinition
        {
            Id = ModLandParser.SourceId,
            Name = "ModLand",
            BaseUrl = "https://www.modland.net/",
            CatalogUrl = ListUri.AbsoluteUri
        };
        var adapter = new ModLoader.Sources.Adapters.ModLandAdapter(definition, StubHttpHandler.CreateClient(handler));

        var result = await adapter.FetchCatalogAsync(1);

        Assert.False(result.Success);
        Assert.Equal(ModLoader.Core.Models.SourceHealth.Blocked, result.Health);
        Assert.Contains("403", result.Message);
        Assert.NotEmpty(handler.RequestedUris);
    }

    /// <summary>
    /// The live markup of modland.net could not be checked (the site blocks this environment),
    /// so the heuristic parser is covered by a synthetic page only.
    /// </summary>
    [Fact]
    public void ParseCatalog_SyntheticMarkup_ExtractsNumberedItemLinks()
    {
        const string html = """
            <html><body>
              <div class="mod-item">
                <a href="/beamng.drive-mods/12345-cool-car-pack.html"><img src="/img/car.jpg" alt="">Cool Car Pack</a>
                <div class="description">Cars and parts for BeamNG</div>
                <span class="author">Автор: SomeUser</span>
              </div>
              <a href="/beamng.drive-mods/12345-cool-car-pack.html">Duplicate link</a>
              <a href="/beamng.drive-mods/page/2">Next</a>
            </body></html>
            """;

        var page = ModLandParser.ParseCatalog(html, ListUri, DateTimeOffset.UtcNow);

        var item = Assert.Single(page.Items);
        Assert.Equal("12345", item.ExternalId);
        Assert.Equal("https://www.modland.net/beamng.drive-mods/12345-cool-car-pack.html", item.Url);
        Assert.Equal("https://www.modland.net/img/car.jpg", item.ImageUrl);
        Assert.Equal("Cars and parts for BeamNG", item.Description);
        Assert.Equal("SomeUser", item.Author);
        Assert.True(page.HasNextPage);
    }

    [Fact]
    public async Task Adapter_OnHttp403_UsesInjectedBrowserFetcher()
    {
        const string html = """
            <html><body>
              <article class="mod-item">
                <a href="/beamng.drive-mods/vehicles/beamng-coupe.html">BeamNG Coupe</a>
              </article>
            </body></html>
            """;
        var handler = new StubHttpHandler(403, Fixtures.Load("modland_blocked.html"));
        var definition = new ModLoader.Core.Models.SourceDefinition
        {
            Id = ModLandParser.SourceId,
            Name = "ModLand",
            BaseUrl = "https://www.modland.net/",
            CatalogUrl = ListUri.AbsoluteUri
        };
        var browserCalls = 0;
        var adapter = new ModLoader.Sources.Adapters.ModLandAdapter(
            definition,
            StubHttpHandler.CreateClient(handler),
            (uri, ct) =>
            {
                browserCalls++;
                return Task.FromResult(html);
            });

        var result = await adapter.FetchCatalogAsync(1);

        Assert.True(result.Success);
        Assert.Equal(1, browserCalls);
        Assert.Single(result.Items);
        Assert.Equal("beamng-coupe", result.Items[0].ExternalId);
    }

    [Fact]
    public void ParseCatalog_SlugOnlyItemLinks_ExtractsMultipleItemsAndSkipsDuplicateAnchors()
    {
        const string html = """
            <html><body>
              <div class="mod-item">
                <a href="/beamng.drive-mods/vehicles/beamng-coupe"><img src="/img/coupe.jpg" alt=""></a>
                <a href="/beamng.drive-mods/vehicles/beamng-coupe">BeamNG Coupe</a>
              </div>
              <article class="mod-item">
                <a href="/beamng.drive-mods/trucks/modern-truck-pack.html">Modern Truck Pack</a>
              </article>
              <a class="next" href="/beamng.drive-mods/search/r/t?page=2">Next</a>
            </body></html>
            """;

        var page = ModLandParser.ParseCatalog(html, ListUri, DateTimeOffset.UtcNow);

        Assert.Equal(2, page.Items.Count);
        Assert.Equal(new[] { "beamng-coupe", "modern-truck-pack" }, page.Items.Select(i => i.ExternalId));
        Assert.Equal(2, page.Items.Select(i => i.Url).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.True(page.HasNextPage);
    }

    [Fact]
    public async Task Adapter_OnHttpError_ReportsError()
    {
        var handler = new StubHttpHandler(500, "<html><body>Server error</body></html>");
        var definition = new ModLoader.Core.Models.SourceDefinition
        {
            Id = ModLandParser.SourceId,
            Name = "ModLand",
            BaseUrl = "https://www.modland.net/",
            CatalogUrl = ListUri.AbsoluteUri
        };
        var adapter = new ModLoader.Sources.Adapters.ModLandAdapter(definition, StubHttpHandler.CreateClient(handler));

        var result = await adapter.FetchCatalogAsync(1);

        Assert.False(result.Success);
        Assert.Equal(ModLoader.Core.Models.SourceHealth.Error, result.Health);
        Assert.Contains("500", result.Message);
    }

    [Fact]
    public async Task Adapter_OnNetworkFailure_ReportsError()
    {
        var handler = new StubHttpHandler(new HttpRequestException("Нет соединения"));
        var definition = new ModLoader.Core.Models.SourceDefinition
        {
            Id = ModLandParser.SourceId,
            Name = "ModLand",
            BaseUrl = "https://www.modland.net/",
            CatalogUrl = ListUri.AbsoluteUri
        };
        var adapter = new ModLoader.Sources.Adapters.ModLandAdapter(definition, StubHttpHandler.CreateClient(handler));

        var result = await adapter.FetchCatalogAsync(1);

        Assert.False(result.Success);
        Assert.Equal(ModLoader.Core.Models.SourceHealth.Error, result.Health);
        Assert.Contains("Сетевая ошибка", result.Message);
    }
}
