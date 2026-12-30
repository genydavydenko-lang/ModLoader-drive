using System.Text.RegularExpressions;
using ModLoader.Core.Models;

namespace ModLoader.Sources.Parsing;

/// <summary>
/// Parser for modsgaming.ru. The catalog is a uCoz "load" module: each entry is
/// div#entryID{id} with a.vidmattit (title + link), td[data-src] (image),
/// div.vidmatmes (excerpt) and #det-03 (download counter).
/// </summary>
public static partial class ModsGamingParser
{
    public const string SourceId = "modsgaming";
    private static readonly Uri SiteRoot = new("https://modsgaming.ru/");

    [GeneratedRegex(@"^(?<root>.*?)(?:-\d+)?$")]
    private static partial Regex PageSuffixRegex();

    [GeneratedRegex(@"Автор\s+мода\s*:\s*(?:<[^>]+>\s*)*([^<\r\n]{1,120})", RegexOptions.IgnoreCase)]
    private static partial Regex AuthorRegex();

    /// <summary>
    /// The first page URL is the configured catalog URL. uCoz pagination uses
    /// "&lt;category&gt;" for page 1 and "&lt;category&gt;-{page}" for later pages,
    /// for example /load/beamng_drive/35 and /load/beamng_drive/35-2.
    /// </summary>
    public static Uri BuildPageUrl(Uri firstPageUri, int page)
    {
        if (page <= 1)
        {
            return firstPageUri;
        }

        var builder = new UriBuilder(firstPageUri);
        var match = PageSuffixRegex().Match(builder.Path);
        var root = match.Success ? match.Groups["root"].Value : builder.Path.TrimEnd('/');
        builder.Path = $"{root}-{page}";
        return builder.Uri;
    }

    public static CatalogPage ParseCatalog(string html, Uri pageUri, DateTimeOffset fetchedAt)
    {
        var doc = HtmlDocumentFactory.Parse(html);
        var items = new List<ModItem>();

        foreach (var entry in doc.QuerySelectorAll("div[id^='entryID']"))
        {
            var rawId = entry.GetAttribute("id") ?? string.Empty;
            var externalId = rawId.StartsWith("entryID", StringComparison.OrdinalIgnoreCase)
                ? rawId["entryID".Length..]
                : rawId;

            var link = entry.QuerySelector("a.vidmattit") ?? entry.QuerySelector("a[href*='/load/']");
            var title = HtmlHelpers.Normalize(link?.TextContent);
            var url = HtmlHelpers.ResolveUrl(pageUri, link?.GetAttribute("href"));
            if (string.IsNullOrEmpty(externalId) || title.Length == 0 || url is null)
            {
                continue;
            }

            var imageElement = entry.QuerySelector("td[data-src]") ?? entry.QuerySelector("td.vidmattd img");
            var imageHref = imageElement?.GetAttribute("data-src") ?? entry.QuerySelector("td.vidmattd img")?.GetAttribute("src");
            var description = HtmlHelpers.Normalize(entry.QuerySelector(".vidmatmes")?.TextContent);
            var category = HtmlHelpers.Normalize(entry.QuerySelector(".vidmatcat")?.TextContent);
            var downloads = HtmlHelpers.ParseLong(entry.QuerySelector("#det-03")?.TextContent);

            items.Add(new ModItem
            {
                SourceId = SourceId,
                ExternalId = externalId,
                Title = title,
                Url = url,
                ImageUrl = HtmlHelpers.ResolveUrl(pageUri, imageHref),
                Description = HtmlHelpers.NullIfEmpty(description),
                Downloads = downloads,
                Category = HtmlHelpers.NullIfEmpty(category),
                FetchedAt = fetchedAt
            });
        }

        var hasNext = doc.QuerySelector("a.swchItem-next") is not null;
        return new CatalogPage(items, hasNext);
    }

    public static ModPageDetails ParseDetails(string html)
    {
        var doc = HtmlDocumentFactory.Parse(html);
        var download = HtmlHelpers.ResolveUrl(SiteRoot, doc.QuerySelector("a.filedowl-a")?.GetAttribute("href"));

        string? author = null;
        var authorMatch = AuthorRegex().Match(html ?? string.Empty);
        if (authorMatch.Success)
        {
            author = HtmlHelpers.NullIfEmpty(HtmlHelpers.Normalize(authorMatch.Groups[1].Value));
        }

        var description = HtmlHelpers.Normalize(
            doc.QuerySelector(".full-text, .fullstory, #entrybody, .matfull, .vidmattxt")?.TextContent);
        var gallery = HtmlHelpers.ExtractGalleryImages(
            SiteRoot,
            doc.QuerySelector(".full-text, .fullstory, #entrybody, .matfull, .vidmattxt, .screenshots, .gallery") ?? doc.Body);

        return new ModPageDetails
        {
            Author = author,
            DownloadUrl = download,
            Description = HtmlHelpers.NullIfEmpty(description),
            Category = HtmlHelpers.NullIfEmpty(HtmlHelpers.Normalize(doc.QuerySelector(".vidmatcat, .path a:last-child")?.TextContent)),
            PublishedAt = HtmlHelpers.ExtractPublishedAt(doc),
            Tags = HtmlHelpers.ExtractTags(doc),
            GalleryUrls = gallery
        };
    }
}
