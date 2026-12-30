using System.Text.RegularExpressions;
using ModLoader.Core.Models;

namespace ModLoader.Sources.Parsing;

/// <summary>
/// Parser for modland.net.
/// IMPORTANT: the site answers this project's build environment with "access blocked by Cloudflare firewall",
/// so the markup below could not be verified against a live page. The parser uses a conservative
/// link-based heuristic and skips anything it cannot classify. Refine the selectors once a real
/// page of modland.net is available (see docs/ARCHITECTURE.md, section "ModLand").
/// </summary>
public static partial class ModLandParser
{
    public const string SourceId = "modland";

    [GeneratedRegex(@"/beamng\.drive-mods/(?:[a-z0-9\-]+/)*(\d+)[-_][^/?#]+\.html?$", RegexOptions.IgnoreCase)]
    private static partial Regex ItemUrlRegex();

    [GeneratedRegex(@"(?:[?&]page=|/page/)(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex PageRegex();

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
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var anchor in doc.QuerySelectorAll("a[href]"))
        {
            var url = HtmlHelpers.ResolveUrl(pageUri, anchor.GetAttribute("href"));
            if (url is null)
            {
                continue;
            }

            var uri = new Uri(url);
            if (!uri.Host.Contains("modland.net", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var itemMatch = ItemUrlRegex().Match(uri.AbsolutePath);
            if (!itemMatch.Success || seen.Contains(url))
            {
                continue;
            }

            // The card is the closest block that contains the picture or the short text.
            var card = anchor.Closest("article, li, .mod-item, .item, .short, div") ?? anchor;
            var title = HtmlHelpers.Normalize(
                HtmlHelpers.NullIfEmpty(anchor.TextContent) ??
                HtmlHelpers.NullIfEmpty(anchor.QuerySelector("img")?.GetAttribute("alt")));
            if (title.Length < 3)
            {
                continue;
            }

            seen.Add(url);

            var image = anchor.QuerySelector("img") ?? card.QuerySelector("img");
            var imageHref = image?.GetAttribute("src") ?? image?.GetAttribute("data-src") ?? image?.GetAttribute("data-original");
            var description = HtmlHelpers.Normalize(
                card.QuerySelector(".description, .short-text, p")?.TextContent);
            if (description.Equals(title, StringComparison.OrdinalIgnoreCase))
            {
                description = string.Empty;
            }

            var author = HtmlHelpers.StripLabel(card.QuerySelector(".author, .autor")?.TextContent, "Автор");

            items.Add(new ModItem
            {
                SourceId = SourceId,
                ExternalId = itemMatch.Groups[1].Value,
                Title = title,
                Url = url,
                ImageUrl = HtmlHelpers.ResolveUrl(pageUri, imageHref),
                Description = HtmlHelpers.NullIfEmpty(description),
                Author = author,
                FetchedAt = fetchedAt
            });
        }

        if (doc.QuerySelector("a[rel='next'], link[rel='next']") is not null)
        {
            return new CatalogPage(items, true);
        }

        var currentPageMatch = PageRegex().Match(pageUri.ToString());
        var currentPage = currentPageMatch.Success && int.TryParse(currentPageMatch.Groups[1].Value, out var parsed) ? parsed : 1;
        var hasNext = doc.QuerySelectorAll("a[href]")
            .Select(a => HtmlHelpers.ResolveUrl(pageUri, a.GetAttribute("href")))
            .Where(h => h is not null)
            .Select(h => PageRegex().Match(h!))
            .Any(m => m.Success && int.TryParse(m.Groups[1].Value, out var p) && p > currentPage);

        return new CatalogPage(items, hasNext);
    }

    public static ModPageDetails ParseDetails(string html)
    {
        var doc = HtmlDocumentFactory.Parse(html);
        var downloadElement =
            doc.QuerySelector("a[href*='download'], a[href*='/go/'], a.download, .download a");
        var download = HtmlHelpers.ResolveUrl(new Uri("https://www.modland.net/"), downloadElement?.GetAttribute("href"));
        var author = HtmlHelpers.StripLabel(doc.QuerySelector(".author, .autor")?.TextContent, "Автор");

        var description = HtmlHelpers.Normalize(
            doc.QuerySelector(".description, .full-text, .file-description, article p")?.TextContent);

        return new ModPageDetails
        {
            Author = author,
            DownloadUrl = download,
            Description = HtmlHelpers.NullIfEmpty(description),
            Category = HtmlHelpers.NullIfEmpty(HtmlHelpers.Normalize(doc.QuerySelector(".category a, .breadcrumbs a:last-child")?.TextContent)),
            PublishedAt = HtmlHelpers.ExtractPublishedAt(doc),
            Tags = HtmlHelpers.ExtractTags(doc),
            GalleryUrls = HtmlHelpers.ExtractGalleryImages(new Uri("https://www.modland.net/"), doc.Body)
        };
    }
}
