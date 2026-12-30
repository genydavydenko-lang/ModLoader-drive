using System.Text.RegularExpressions;
using ModLoader.Core.Models;

namespace ModLoader.Sources.Parsing;

/// <summary>
/// Parser for vgtimes.ru. The catalog is a list of div.one_file_full elements:
/// a.file_title (title + link), a.igm img (image), .author, .downloads,
/// .category, .description (excerpt).
/// </summary>
public static partial class VGTimesParser
{
    public const string SourceId = "vgtimes";
    private static readonly Uri SiteRoot = new("https://vgtimes.ru/");

    [GeneratedRegex(@"/(\d+)-[^/]+\.html?(?:#.*)?$")]
    private static partial Regex ItemIdRegex();

    [GeneratedRegex(@"/page/(\d+)/?")]
    private static partial Regex PagePathRegex();

    public static Uri BuildPageUrl(Uri firstPageUri, int page)
    {
        if (page <= 1)
        {
            return firstPageUri;
        }

        var baseUri = firstPageUri.AbsoluteUri;
        if (!baseUri.EndsWith('/'))
        {
            baseUri += "/";
        }

        return new Uri($"{baseUri}page/{page}/");
    }

    public static CatalogPage ParseCatalog(string html, Uri pageUri, DateTimeOffset fetchedAt)
    {
        var doc = HtmlDocumentFactory.Parse(html);
        var items = new List<ModItem>();

        foreach (var card in doc.QuerySelectorAll("div.one_file_full"))
        {
            var link = card.QuerySelector("a.file_title") ?? card.QuerySelector("h3 a");
            var url = HtmlHelpers.ResolveUrl(pageUri, link?.GetAttribute("href"));
            if (url is null)
            {
                continue;
            }

            var idMatch = ItemIdRegex().Match(url);
            if (!idMatch.Success)
            {
                continue;
            }

            var title = HtmlHelpers.Normalize(link?.TextContent);
            if (title.Length == 0)
            {
                continue;
            }

            var imageElement = card.QuerySelector("a.igm img") ?? card.QuerySelector("img");
            var imageHref = imageElement?.GetAttribute("src") ?? imageElement?.GetAttribute("data-src");

            var description = HtmlHelpers.Normalize(card.QuerySelector(".description")?.TextContent);
            if (description.StartsWith("Скачать", StringComparison.OrdinalIgnoreCase))
            {
                description = description["Скачать".Length..].Trim();
            }

            var author = HtmlHelpers.StripLabel(card.QuerySelector(".author")?.TextContent, "Автор");
            long? downloads = HtmlHelpers.ParseLong(card.QuerySelector(".downloads")?.TextContent);
            var category = HtmlHelpers.Normalize(card.QuerySelector(".category a.l_ks:last-child")?.TextContent);

            items.Add(new ModItem
            {
                SourceId = SourceId,
                ExternalId = idMatch.Groups[1].Value,
                Title = title,
                Url = url,
                ImageUrl = HtmlHelpers.ResolveUrl(pageUri, imageHref),
                Description = HtmlHelpers.NullIfEmpty(description),
                Author = author,
                Downloads = downloads,
                Category = HtmlHelpers.NullIfEmpty(category),
                FetchedAt = fetchedAt
            });
        }

        var currentPage = ReadPage(pageUri);
        var nextMarker = $"/page/{currentPage + 1}";
        var hasNext = doc.QuerySelectorAll("a[href]")
            .Select(a => a.GetAttribute("href"))
            .Any(h => !string.IsNullOrEmpty(h) && h!.Contains(nextMarker, StringComparison.OrdinalIgnoreCase));

        return new CatalogPage(items, hasNext);
    }

    public static ModPageDetails ParseDetails(string html)
    {
        var doc = HtmlDocumentFactory.Parse(html);
        var downloadElement =
            doc.QuerySelector("a[data-href*='op=showfile']:not(.vgtmods)") ??
            doc.QuerySelector("a[data-href*='op=showfile']");
        var download = HtmlHelpers.ResolveUrl(SiteRoot, downloadElement?.GetAttribute("data-href"));
        var author = HtmlHelpers.StripLabel(
            doc.QuerySelector(".author")?.TextContent ?? doc.QuerySelector(".file_down_desc .author")?.TextContent,
            "Автор");

        var description = HtmlHelpers.Normalize(
            doc.QuerySelector(".file_full_desc, .file_description, .full-text, .description")?.TextContent);

        return new ModPageDetails
        {
            Author = author,
            DownloadUrl = download,
            Description = HtmlHelpers.NullIfEmpty(description),
            Category = HtmlHelpers.NullIfEmpty(HtmlHelpers.Normalize(doc.QuerySelector(".category a.l_ks:last-child, .category a")?.TextContent)),
            PublishedAt = HtmlHelpers.ExtractPublishedAt(doc),
            Tags = HtmlHelpers.ExtractTags(doc),
            GalleryUrls = HtmlHelpers.ExtractGalleryImages(SiteRoot, doc.Body)
        };
    }

    private static int ReadPage(Uri pageUri)
    {
        var match = PagePathRegex().Match(pageUri.AbsolutePath);
        return match.Success && int.TryParse(match.Groups[1].Value, out var page) ? page : 1;
    }
}
