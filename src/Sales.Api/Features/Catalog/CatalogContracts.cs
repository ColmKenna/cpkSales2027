namespace Sales.Api.Features.Catalog;

/// <summary>
///     Public read model exposed by the Catalog feature.
/// </summary>
public sealed record CatalogItemSummary(Guid Id, string Sku, string Name, decimal UnitPrice, ProductMeasure Measure);

/// <summary>An item as the public catalog shows it to anyone. Unavailable items are not in it.</summary>
/// <param name="Availability">
///     Active, Discontinuing for an item that is coming to an end, RunOut for one that is not restocked,
///     or TemporarilyUnavailable for one that cannot be ordered until it is back.
/// </param>
/// <param name="RunOutRemaining">How much is left of an item in run-out, in its unit. Null for any other.</param>
/// <param name="ExpectedBack">Around when a temporarily unavailable item should be back. Null when that is not known or has passed.</param>
public sealed record PublicCatalogItem(
    Guid Id,
    string Sku,
    string Name,
    decimal UnitPrice,
    ProductMeasure Measure,
    ProductAvailability Availability,
    decimal? RunOutRemaining = null,
    DateOnly? ExpectedBack = null)
{
    /// <summary>
    ///     The names of the items in the public catalog that replace this one. Empty while this one is active.
    /// </summary>
    public IReadOnlyList<string> ReplacedBy { get; init; } = [];
}

/// <param name="Measure">Each when it is left out.</param>
public sealed record CreateCatalogItemRequest(
    string Sku, string Name, decimal UnitPrice, ProductMeasureRequest? Measure = null);

/// <summary>
///     A single bounded page of catalog items along with an optional opaque cursor for the next page.
/// </summary>
public sealed record CatalogPage(IReadOnlyList<PublicCatalogItem> Items, string? NextCursor);

/// <summary>
///     Lookup seam for catalog items so Orders stays decoupled from the Catalog store implementation.
/// </summary>
public interface ICatalogItemLookup
{
    /// <summary>
    ///     Finds an item in the public catalog, or returns null. A restricted or unavailable item is not found, but one
    ///     that is temporarily unavailable is, and it cannot be ordered.
    /// </summary>
    Task<PublicCatalogItem?> FindByIdAsync(Guid id, CancellationToken cancellationToken = default);
}
