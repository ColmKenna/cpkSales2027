using Sales.Api.Features.Catalog;

namespace Sales.Api.Features.Orders;

internal sealed class Order
{
    public const int MaxSubjectIdLength = 200;

    public long Sequence { get; init; }
    public Guid Id { get; init; }
    public required string CustomerSubjectId { get; init; }
    public Guid CatalogItemId { get; init; }
    public required string ItemName { get; init; }
    public decimal Quantity { get; init; }

    /// <summary>What the quantity and the price were in when the order was placed.</summary>
    public UnitOfMeasure Unit { get; init; }
    public decimal UnitPrice { get; init; }
    public decimal TotalPrice { get; init; }
    public DateTimeOffset CreatedAtUtc { get; init; }
}
