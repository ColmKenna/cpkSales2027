namespace Sales.Api.Features.Catalog;

/// <summary>
///     Public read model exposed by the Catalog feature.
/// </summary>
public sealed record CatalogItemSummary(Guid Id, string Sku, string Name, decimal UnitPrice, ProductMeasure Measure);

/// <summary>An item as the public catalog shows it to anyone. Only items that can be ordered now are in it.</summary>
/// <param name="Availability">Active, or Discontinuing for an item that is coming to an end.</param>
public sealed record PublicCatalogItem(
    Guid Id, string Sku, string Name, decimal UnitPrice, ProductMeasure Measure, ProductAvailability Availability);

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
    /// <summary>Finds an item that anyone may order, or returns null. A restricted or unavailable item is not found.</summary>
    Task<PublicCatalogItem?> FindByIdAsync(Guid id, CancellationToken cancellationToken = default);
}
