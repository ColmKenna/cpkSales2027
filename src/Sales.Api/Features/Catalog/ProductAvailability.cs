using System.Text.Json.Serialization;
using Sales.Api.Data;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Catalog;

/// <summary>Whether a product can be ordered now, and what to say about it. The numbers are stored, so they must not change.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ProductAvailability>))]
public enum ProductAvailability
{
    Active = 0,

    /// <summary>
    ///     No longer in an active range, or retired. It cannot be put on an order, but reps can still count it. A product
    ///     that is marked as this is retired, so it stays unavailable whatever ranges it is in.
    /// </summary>
    Unavailable = 1,

    /// <summary>Coming to an end. It can still be ordered, and says that it is ending.</summary>
    Discontinuing = 2,

    /// <summary>
    ///     Not restocked. It can still be ordered while some of the quantity that Head Office entered remains, and is
    ///     unavailable when none does.
    /// </summary>
    RunOut = 3,

    /// <summary>
    ///     Out of stock and coming back. It cannot be put on an order until Head Office marks it as something else, but
    ///     reps can still count it.
    /// </summary>
    TemporarilyUnavailable = 4
}

/// <summary>What is left of a product in run-out.</summary>
internal sealed class RunOutStock
{
    public required Guid ProductId { get; init; }

    /// <summary>In the product's unit. Below zero when more was ordered than there was.</summary>
    public required decimal Remaining { get; init; }
}

internal static class ProductAvailabilityQueries
{
    /// <summary>The products that can be ordered now: the listed ones, except those that are temporarily unavailable.</summary>
    public static IQueryable<CatalogItem> OrderableItems(this OrderingDbContext db) =>
        db.ListedItems().Where(item => item.MarkedAs != ProductAvailability.TemporarilyUnavailable);

    /// <summary>
    ///     The products that are in the state they are marked as. Every other product is unavailable: one that is not
    ///     <see cref="KeptItems">kept</see>, or that is in run-out with nothing left.
    /// </summary>
    public static IQueryable<CatalogItem> ListedItems(this OrderingDbContext db)
    {
        IQueryable<RunOutStock> runOut = db.RunOutStocks();
        return db.KeptItems().Where(item =>
            item.MarkedAs != ProductAvailability.RunOut ||
            runOut.Any(stock => stock.ProductId == item.Id && stock.Remaining > 0));
    }

    /// <summary>
    ///     The products that Head Office has not taken off sale for good. They are those in an active range, and those that
    ///     were never in any range. A product whose ranges are all archived, or that was taken out of its last one, is not
    ///     among them. Nor is a retired one. One in run-out is, even with nothing left, because the orders that took the
    ///     last of it must still get it.
    /// </summary>
    public static IQueryable<CatalogItem> KeptItems(this OrderingDbContext db) =>
        db.CatalogItems.Where(item =>
            item.MarkedAs != ProductAvailability.Unavailable &&
            (db.ProductRanges.Any(range => !range.IsArchived && range.Products.Any(link => link.ProductId == item.Id)) ||
             (!item.HasLeftRange && !db.RangeProducts.Any(link => link.ProductId == item.Id))));

    /// <summary>
    ///     What is left of each product in run-out: the quantity that Head Office entered, less what has been ordered
    ///     since on pending and accepted orders and by customers in the public catalogue. It is worked out each time, so
    ///     cancelling an order or lowering a quantity gives back what it took. A draft takes nothing.
    /// </summary>
    public static IQueryable<RunOutStock> RunOutStocks(this OrderingDbContext db) =>
        db.CatalogItems.Where(item => item.MarkedAs == ProductAvailability.RunOut)
            .Select(item => new RunOutStock
            {
                ProductId = item.Id,
                Remaining = item.RunOutQuantity!.Value -
                    db.LocationOrderLines
                        .Where(line => line.ProductId == item.Id && line.Unit == item.Unit &&
                            line.Quantity > line.QuantityBeforeRunOut &&
                            db.LocationOrders.Any(order => order.Id == line.OrderId &&
                                (order.State == LocationOrderState.Pending ||
                                 order.State == LocationOrderState.Held ||
                                 order.State == LocationOrderState.Accepted)))
                        .Sum(line => line.Quantity - line.QuantityBeforeRunOut) -
                    db.Orders
                        .Where(order => order.CatalogItemId == item.Id && order.Unit == item.Unit &&
                            order.CreatedAtUtc >= item.RunOutSinceUtc)
                        .Sum(order => order.Quantity)
            });
}
