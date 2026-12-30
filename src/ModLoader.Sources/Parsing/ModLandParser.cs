using System.Text.RegularExpressions;
using ModLoader.Core.Models;

namespace ModLoader.Sources.Parsing;

/// <summary>Parser for ModLand's BeamNG catalogue and detail pages.</summary>
public static partial class ModLandParser
{
    public const string SourceId = "modland";

    private static readonly HashSet<string> NonItemSegments = new(StringComparer.OrdinalIgnoreCase)
    {
        "search", "page", "category", "categories", "tag", "tags", "author", "authors",
        "download", "login", "register", "contact", "about", "privacy", "terms"
    };

    [GeneratedRegex(@"(?:^|/)(\d+)[-_][^/]+(?:\.html?)?$", RegexOptions.IgnoreCase)]
    private static partial Regex NumericItemIdRegex();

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
            if (url is null || !Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                !(uri.Host.Equals("modland.net", StringComparison.OrdinalIgnoreCase) ||
                  uri.Host.EndsWith(".modland.net", StringComparison.OrdinalIgnoreCase)) ||
                !TryGetItemId(uri, out var externalId) || seen.Contains(uri.GetLeftPart(UriPartial.Path)))
            {
                continue;
            }

            var card = anchor.Closest("article, li, .mod-item, .item, .short, .mod, .file, div") ?? anchor;
            var image = anchor.QuerySelector("img") ?? card.QuerySelector("img");
            var title = HtmlHelpers.Normalize(
                HtmlHelpers.NullIfEmpty(anchor.TextContent) ??
                HtmlHelpers.NullIfEmpty(card.QuerySelector(".title, .name, h2, h3")?.TextContent) ??
                HtmlHelpers.NullIfEmpty(image?.GetAttribute("alt")));

            if (title.Length < 3)
            {
                continue;
            }

            seen.Add(uri.GetLeftPart(UriPartial.Path));

            var imageHref = image?.GetAttribute("data-src") ??
                            image?.GetAttribute("data-original") ??
                            image?.GetAttribute("data-lazy-src") ??
                            image?.GetAttribute("src");

            var description = HtmlHelpers.Normalize(
                card.QuerySelector(".description, .short-text, .excerpt, .summary, p")?.TextContent);
            if (description.Equals(title, StringComparison.OrdinalIgnoreCase))
            {
                description = string.Empty;
            }

            var author = HtmlHelpers.StripLabel(
                card.QuerySelector(".author, .autor, [class*='author'], [class*='user']")?.TextContent,
                "Автор");

            items.Add(new ModItem
            {
                SourceId = SourceId,
                ExternalId = externalId,
                Title = title,
                Url = uri.GetLeftPart(UriPartial.Path),
                ImageUrl = HtmlHelpers.ResolveUrl(pageUri, imageHref),
                Description = HtmlHelpers.NullIfEmpty(description),
                Author = author,
                FetchedAt = fetchedAt
            });
        }

        var hasNext = doc.QuerySelector("a[rel='next'], link[rel='next'], a.next, .pagination a.next, .pager a.next") is not null;
        if (!hasNext)
        {
            var currentPageMatch = PageRegex().Match(pageUri.ToString());
            var currentPage = currentPageMatch.Success && int.TryParse(currentPageMatch.Groups[1].Value, out var parsed) ? parsed : 1;
            hasNext = doc.QuerySelectorAll(".pagination a[href], .pager a[href], a[href*='page='], a[href*='/page/']")
                .Select(a => HtmlHelpers.ResolveUrl(pageUri, a.GetAttribute("href")))
                .Where(h => h is not null)
                .Select(h => PageRegex().Match(h!))
                .Any(m => m.Success && int.TryParse(m.Groups[1].Value, out var p) && p > currentPage);
        }

        return new CatalogPage(items, hasNext);
    }

    private static bool TryGetItemId(Uri uri, out string externalId)
    {
        externalId = string.Empty;
        var path = uri.AbsolutePath.Trim('/');
        const string prefix = "beamng.drive-mods/";
        if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length < 2 || segments.Any(NonItemSegments.Contains))
        {
            return false;
        }

        var tail = segments[^1];
        var slug = Path.GetFileNameWithoutExtension(tail);
        if (string.IsNullOrWhiteSpace(slug) || slug.Length < 3 || NonItemSegments.Contains(slug))
        {
            return false;
        }

        var numeric = NumericItemIdRegex().Match(uri.AbsolutePath);
        if (numeric.Success)
        {
            externalId = numeric.Groups[1].Value;
            return true;
        }

        // Some ModLand item URLs use a slug rather than a numeric ID.
        // Keep the slug as a stable source-local key instead of dropping the item.
        var looksLikeItem = tail.Contains('-') ||
                            tail.Contains('_') ||
                            Path.HasExtension(tail);
        if (!looksLikeItem)
        {
            return false;
        }

        externalId = slug.ToLowerInvariant();
        return true;
    }

    public static ModPageDetails ParseDetails(string html)
    {
        var doc = HtmlDocumentFactory.Parse(html);
        var downloadElement = doc.QuerySelector(
            "a[href*='download'], a[href*='/go/'], a.download, .download a, a[class*='download'], button[data-href]");
        var downloadHref = downloadElement?.GetAttribute("href") ?? downloadElement?.GetAttribute("data-href");
        var download = HtmlHelpers.ResolveUrl(new Uri("https://www.modland.net/"), downloadHref);
        var author = HtmlHelpers.StripLabel(
            doc.QuerySelector(".author, .autor, [class*='author'], [class*='user']")?.TextContent,
            "Автор");

        var description = HtmlHelpers.Normalize(
            doc.QuerySelector(".description, .full-text, .file-description, .mod-description, article p")?.TextContent);

        return new ModPageDetails
        {
            Author = author,
            DownloadUrl = download,
            Description = HtmlHelpers.NullIfEmpty(description),
            Category = HtmlHelpers.NullIfEmpty(HtmlHelpers.Normalize(
                doc.QuerySelector(".category a, .breadcrumbs a:last-child, nav[aria-label='breadcrumb'] a:last-child")?.TextContent)),
            PublishedAt = HtmlHelpers.ExtractPublishedAt(doc),
            Tags = HtmlHelpers.ExtractTags(doc),
            GalleryUrls = HtmlHelpers.ExtractGalleryImages(new Uri("https://www.modland.net/"), doc.Body)
        };
    }
}
