using Sales.Api.Features.Catalog;

namespace Sales.Api.Features.StockAllocation;

internal static class StockLimits
{
    public const decimal MaxOnHand = 999_999_999m;
}

/// <summary>
///     Head Office's recorded warehouse stock figure for a product, in the product's Unit of Measure. Products without
///     a row are not tracked for shortfall unless they are oversold in Run-out.
/// </summary>
internal sealed class ProductStock
{
    public required Guid ProductId { get; init; }
    public CatalogItem Product { get; init; } = null!;

    public decimal OnHand { get; set; }

    public required DateTimeOffset UpdatedAtUtc { get; set; }

    public required string UpdatedById { get; set; }

    public int Revision { get; set; }
}
