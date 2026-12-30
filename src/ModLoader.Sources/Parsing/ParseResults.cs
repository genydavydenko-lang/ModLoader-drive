using ModLoader.Core.Models;

namespace ModLoader.Sources.Parsing;

/// <summary>Result of parsing one catalog page.</summary>
public sealed record CatalogPage(IReadOnlyList<ModItem> Items, bool HasNextPage);

/// <summary>Fields that can be read only from the modification page.</summary>
public sealed record ModPageDetails
{
    public string? Author { get; init; }
    public string? DownloadUrl { get; init; }
    public string? Description { get; init; }
    public string? Category { get; init; }
    public DateTimeOffset? PublishedAt { get; init; }
    public IReadOnlyList<string> Tags { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> GalleryUrls { get; init; } = Array.Empty<string>();

    /// <summary>Returns the item with all known details applied. Empty values never erase catalog data.</summary>
    public ModItem Apply(ModItem item) =>
        item with
        {
            Author = Author ?? item.Author,
            DownloadUrl = DownloadUrl ?? item.DownloadUrl,
            Description = Description ?? item.Description,
            Category = Category ?? item.Category,
            PublishedAt = PublishedAt ?? item.PublishedAt,
            Tags = Tags.Count > 0 ? Tags : item.Tags,
            GalleryUrls = GalleryUrls.Count > 0 ? GalleryUrls : item.GalleryUrls
        };
}

/// <summary>Small wrapper around AngleSharp so parsers share one document creation call.</summary>
internal static class HtmlDocumentFactory
{
    private static readonly AngleSharp.Html.Parser.HtmlParser Parser = new();

    public static AngleSharp.Dom.IDocument Parse(string html) => Parser.ParseDocument(html ?? string.Empty);
}
