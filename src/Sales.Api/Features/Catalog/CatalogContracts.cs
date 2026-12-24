namespace Sales.Api.Features.Catalog;

/// <summary>
///     Public read model exposed by the Catalog feature.
/// </summary>
public sealed record CatalogItemSummary(Guid Id, string Sku, string Name, decimal UnitPrice, ProductMeasure Measure);

/// <param name="Measure">Each when it is left out.</param>
public sealed record CreateCatalogItemRequest(
    string Sku, string Name, decimal UnitPrice, ProductMeasureRequest? Measure = null);

/// <summary>
///     A single bounded page of catalog items along with an optional opaque cursor for the next page.
/// </summary>
public sealed record CatalogPage(IReadOnlyList<CatalogItemSummary> Items, string? NextCursor);

/// <summary>
///     Lookup seam for catalog items so Orders stays decoupled from the Catalog store implementation.
/// </summary>
public interface ICatalogItemLookup
{
    /// <summary>Finds an item that anyone may order, or returns null. A restricted or unavailable item is not found.</summary>
    Task<CatalogItemSummary?> FindByIdAsync(Guid id, CancellationToken cancellationToken = default);
}
