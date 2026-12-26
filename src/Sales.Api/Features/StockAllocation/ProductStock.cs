using Sales.Api.Features.Catalog;

namespace Sales.Api.Features.StockAllocation;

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

/// <summary>
///     A dated incoming warehouse delivery recorded by Head Office, in the product's Unit of Measure. Soft-removed via
///     <see cref="RemovedAtUtc" /> so future allocation references stay intact.
/// </summary>
internal sealed class IncomingStock
{
    public int Id { get; init; }
    public required Guid ProductId { get; init; }
    public CatalogItem Product { get; init; } = null!;

    public required decimal Quantity { get; set; }
    public required DateOnly ExpectedOn { get; set; }
    public string? Note { get; set; }

    public required DateTimeOffset RecordedAtUtc { get; set; }
    public required string RecordedById { get; set; }
    public DateTimeOffset? RemovedAtUtc { get; set; }
}
