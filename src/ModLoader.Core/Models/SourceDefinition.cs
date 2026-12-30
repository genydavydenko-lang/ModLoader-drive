namespace ModLoader.Core.Models;

/// <summary>Static description of a source site, loaded from config/sources.json.</summary>
public sealed record SourceDefinition
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string BaseUrl { get; init; }
    public string? CatalogUrl { get; init; }
    public bool Enabled { get; init; } = true;
    public string? Description { get; init; }

    /// <summary>Absolute catalog URL for the first page.</summary>
    public Uri FirstPageUri => new(string.IsNullOrWhiteSpace(CatalogUrl) ? BaseUrl : CatalogUrl);

    /// <summary>Absolute base URI used to resolve relative links.</summary>
    public Uri BaseUri => new(BaseUrl);
}
