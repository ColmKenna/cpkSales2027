using Sales.Api.Features.Catalog;

namespace Sales.Api.Features.Pricing;

/// <summary>
///     A price that a product has on a line from some quantity upwards, for the whole quantity and for every customer who
///     has no lower price. A tier takes nothing off it.
/// </summary>
internal sealed class QuantityBreak
{
    public required Guid ProductId { get; init; }
    public CatalogItem Product { get; init; } = null!;

    /// <summary>
    ///     The unit that the quantity and the price are for. The break does not apply while the product is sold by another
    ///     one.
    /// </summary>
    public required UnitOfMeasure Unit { get; init; }

    public required decimal FromQuantity { get; init; }

    /// <summary>The price of one unit, without tax.</summary>
    public required decimal Price { get; init; }
}
