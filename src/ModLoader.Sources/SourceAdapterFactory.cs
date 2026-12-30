using ModLoader.Automation;
using ModLoader.Core.Abstractions;
using ModLoader.Core.Models;
using ModLoader.Sources.Adapters;
using ModLoader.Sources.Http;

namespace ModLoader.Sources;

/// <summary>Builds one adapter per known source id. New sites are added here and in config/sources.json.</summary>
public static class SourceAdapterFactory
{
    /// <summary>Ids that have a built-in adapter.</summary>
    public static IReadOnlyList<string> SupportedIds { get; } = new[]
    {
        ModsGamingAdapter.Id,
        STModsAdapter.Id,
        ModLandAdapter.Id,
        VGTimesAdapter.Id
    };

    /// <summary>Creates adapters for all enabled definitions that have an implementation.</summary>
    public static IReadOnlyList<IModSource> CreateAll(
        ISourceRegistry registry,
        Func<string, bool>? isEnabled = null,
        Func<HttpClient>? httpClientFactory = null)
    {
        var factory = httpClientFactory ?? (() => SourceHttpClientFactory.Create());
        var adapters = new List<IModSource>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var definition in registry.Sources)
        {
            if (!seen.Add(definition.Id))
            {
                continue;
            }

            if (isEnabled is not null && !isEnabled(definition.Id))
            {
                continue;
            }

            var adapter = Create(definition, factory);
            if (adapter is not null)
            {
                adapters.Add(adapter);
            }
        }

        return adapters;
    }

    public static IModSource? Create(SourceDefinition definition, Func<HttpClient>? httpClientFactory = null)
    {
        var factory = httpClientFactory ?? (() => SourceHttpClientFactory.Create());
        return definition.Id.ToLowerInvariant() switch
        {
            ModsGamingAdapter.Id => new ModsGamingAdapter(definition, factory()),
            STModsAdapter.Id => new STModsAdapter(definition, factory()),
            ModLandAdapter.Id => new ModLandAdapter(definition, factory(), PlaywrightPageFetcher.FetchHtmlAsync),
            VGTimesAdapter.Id => new VGTimesAdapter(definition, factory()),
            _ => null
        };
    }
}
