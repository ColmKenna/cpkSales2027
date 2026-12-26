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

/// <summary>The price of one unit on a line with at least this quantity.</summary>
internal sealed record PriceStep(decimal FromQuantity, decimal Price)
{
    /// <summary>
    ///     Keeps the breaks that lower a price, smallest quantity first. Each one left is below the price and below the
    ///     ones before it, so the last one that a quantity reaches is the lowest price for it.
    /// </summary>
    public static IReadOnlyList<PriceStep> Below(decimal price, IEnumerable<PriceStep> breaks)
    {
        List<PriceStep> steps = [];
        foreach (PriceStep step in breaks.OrderBy(step => step.FromQuantity))
        {
            if (step.Price >= price)
                continue;
            steps.Add(step);
            price = step.Price;
        }

        // Most products have none, and the empty list is always the same one, so those stay equal when read again.
        if (steps.Count == 0)
            return [];
        return steps;
    }
}
