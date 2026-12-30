using System.Text.RegularExpressions;
using ModLoader.Core.Models;

namespace ModLoader.Sources.Parsing;

/// <summary>
/// Parser for stmods.org. The catalog is a list of article.mod-card elements:
/// a[data-material-link] (link), .card-media img (image), h3 a b (title),
/// .card-description (excerpt), .card-byline a (author), .card-stats (statistics).
/// </summary>
public static partial class STModsParser
{
    public const string SourceId = "stmods";
    private static readonly Uri SiteRoot = new("https://stmods.org/");

    [GeneratedRegex(@"page=(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex PageQueryRegex();

    public static Uri BuildPageUrl(Uri firstPageUri, int page)
    {
        if (page <= 1)
        {
            return firstPageUri;
        }

        var builder = new UriBuilder(firstPageUri) { Query = $"page={page}" };
        return builder.Uri;
    }

    public static CatalogPage ParseCatalog(string html, Uri pageUri, DateTimeOffset fetchedAt)
    {
        var doc = HtmlDocumentFactory.Parse(html);
        var items = new List<ModItem>();

        foreach (var card in doc.QuerySelectorAll("article.mod-card"))
        {
            var externalId = card.GetAttribute("data-material-id");
            var link = card.QuerySelector("h3 a") ?? card.QuerySelector("a[data-material-link]");
            var url = HtmlHelpers.ResolveUrl(pageUri, link?.GetAttribute("href"));
            var titleElement = card.QuerySelector("h3 a b") ?? link;
            var title = HtmlHelpers.Normalize(titleElement?.TextContent);
            if (string.IsNullOrEmpty(externalId) || title.Length == 0 || url is null)
            {
                continue;
            }

            var imageElement = card.QuerySelector(".card-media img") ?? card.QuerySelector("img");
            var imageHref = imageElement?.GetAttribute("src") ?? imageElement?.GetAttribute("data-src");
            var description = HtmlHelpers.Normalize(card.QuerySelector(".card-description")?.TextContent);
            var author = HtmlHelpers.Normalize(card.QuerySelector(".card-byline a")?.TextContent);

            long? downloads = null;
            foreach (var stat in card.QuerySelectorAll(".card-stats span"))
            {
                if (stat.GetAttribute("title")?.Contains("Скачиван", StringComparison.OrdinalIgnoreCase) == true)
                {
                    downloads = HtmlHelpers.ParseLong(stat.TextContent);
                    break;
                }
            }

            items.Add(new ModItem
            {
                SourceId = SourceId,
                ExternalId = externalId,
                Title = title,
                Url = url,
                ImageUrl = HtmlHelpers.ResolveUrl(pageUri, imageHref),
                Description = HtmlHelpers.NullIfEmpty(description),
                Author = HtmlHelpers.NullIfEmpty(author),
                Downloads = downloads,
                FetchedAt = fetchedAt
            });
        }

        var currentPage = ReadPage(pageUri);
        var hasNext = doc.QuerySelectorAll("a[href]")
            .Select(a => a.GetAttribute("href"))
            .Where(h => !string.IsNullOrEmpty(h))
            .Select(h => PageQueryRegex().Match(h!))
            .Any(m => m.Success && int.TryParse(m.Groups[1].Value, out var p) && p > currentPage);

        return new CatalogPage(items, hasNext);
    }

    public static ModPageDetails ParseDetails(string html)
    {
        var doc = HtmlDocumentFactory.Parse(html);
        var download = HtmlHelpers.ResolveUrl(SiteRoot, doc.QuerySelector("a[href^='/download_file.php']")?.GetAttribute("href"));
        var author = HtmlHelpers.Normalize(doc.QuerySelector("a[href^='/author/']")?.TextContent);
        var description = HtmlHelpers.Normalize(doc.QuerySelector(".card-description")?.TextContent);

        var fullDescription = HtmlHelpers.Normalize(
            doc.QuerySelector(".mod-description, .full-description, .card-description, .description")?.TextContent);

        return new ModPageDetails
        {
            Author = HtmlHelpers.NullIfEmpty(author),
            DownloadUrl = download,
            Description = HtmlHelpers.NullIfEmpty(fullDescription.Length > description.Length ? fullDescription : description),
            Category = HtmlHelpers.NullIfEmpty(HtmlHelpers.Normalize(doc.QuerySelector(".breadcrumbs a:last-child, .category a")?.TextContent)),
            PublishedAt = HtmlHelpers.ExtractPublishedAt(doc),
            Tags = HtmlHelpers.ExtractTags(doc),
            GalleryUrls = HtmlHelpers.ExtractGalleryImages(SiteRoot, doc.Body)
        };
    }

    private static int ReadPage(Uri pageUri)
    {
        var match = PageQueryRegex().Match(pageUri.Query);
        return match.Success && int.TryParse(match.Groups[1].Value, out var page) ? page : 1;
    }
}
