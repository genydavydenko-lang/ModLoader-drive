using ModLoader.Core.Abstractions;
using ModLoader.Core.Models;
using ModLoader.Sources;
using Xunit;
using Xunit.Abstractions;

namespace ModLoader.Tests;

/// <summary>Runs only with MODLOADER_INTEGRATION=1 because it contacts the real source sites.</summary>
public sealed class IntegrationTheoryAttribute : TheoryAttribute
{
    public IntegrationTheoryAttribute()
    {
        if (!string.Equals(Environment.GetEnvironmentVariable("MODLOADER_INTEGRATION"), "1", StringComparison.Ordinal))
        {
            Skip = "Интеграционный тест. Задайте MODLOADER_INTEGRATION=1, чтобы обращаться к реальным сайтам.";
        }
    }
}

public class LiveSourceTests
{
    private readonly ITestOutputHelper _output;

    public LiveSourceTests(ITestOutputHelper output) => _output = output;

    private static IModSource CreateAdapter(string sourceId)
    {
        var registry = SourceRegistry.FromFile(Path.Combine(AppContext.BaseDirectory, "sources.json"));
        return SourceAdapterFactory.CreateAll(registry).Single(a => a.Definition.Id == sourceId);
    }

    [IntegrationTheory]
    [InlineData("modsgaming")]
    [InlineData("stmods")]
    [InlineData("vgtimes")]
    public async Task LiveSource_ReturnsRealItems_AndResolvesDownloadPage(string sourceId)
    {
        var adapter = CreateAdapter(sourceId);

        var check = await adapter.CheckAsync();
        _output.WriteLine($"{sourceId} check: {check.Health} ({check.Elapsed.TotalMilliseconds:F0} ms) — {check.Message}");
        Assert.Equal(SourceHealth.Ok, check.Health);

        var page = await adapter.FetchCatalogAsync(1);
        _output.WriteLine($"{sourceId} page 1: items={page.Items.Count}, hasNext={page.HasNextPage}");
        Assert.True(page.Success, page.Message);
        Assert.True(page.Items.Count >= 5, $"Слишком мало материалов: {page.Items.Count}");

        foreach (var item in page.Items)
        {
            Assert.StartsWith("https://", item.Url);
            Assert.False(string.IsNullOrWhiteSpace(item.Title));
            Assert.False(string.IsNullOrWhiteSpace(item.ImageUrl));
        }

        var first = page.Items[0];
        var enriched = await adapter.EnrichAsync(first);
        _output.WriteLine($"{sourceId} enrich: title={enriched.Title}; download={enriched.DownloadUrl}; author={enriched.Author}");
        Assert.StartsWith("https://", enriched.EffectiveDownloadUrl!);
        Assert.NotEqual(first.Url, enriched.DownloadUrl);
        Assert.Equal(first.Title, enriched.Title);
    }

    [IntegrationFact]
    public async Task LiveSource_ModLand_ReportsStatusWithoutThrowing()
    {
        var adapter = CreateAdapter("modland");

        var result = await adapter.FetchCatalogAsync(1);
        _output.WriteLine($"modland: success={result.Success}; health={result.Health}; items={result.Items.Count}; message={result.Message}");

        if (result.Success)
        {
            Assert.NotEmpty(result.Items);
            Assert.All(result.Items, i => Assert.StartsWith("https://", i.Url));
        }
        else
        {
            Assert.True(result.Health is SourceHealth.Blocked or SourceHealth.Degraded or SourceHealth.Error);
            Assert.False(string.IsNullOrWhiteSpace(result.Message));
        }
    }
}
