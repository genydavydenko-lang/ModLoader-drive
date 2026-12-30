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
}

/// <summary>Small wrapper around AngleSharp so parsers share one document creation call.</summary>
internal static class HtmlDocumentFactory
{
    private static readonly AngleSharp.Html.Parser.HtmlParser Parser = new();

    public static AngleSharp.Dom.IDocument Parse(string html) => Parser.ParseDocument(html ?? string.Empty);
}
