using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.SelfService;

/// <summary>A product that was bought on an earlier order, as it is now.</summary>
/// <param name="Product">Null when it is not offered online any more.</param>
/// <param name="Quantity">What was ordered then, in <paramref name="Unit" />.</param>
/// <param name="UnitPrice">Today's price for the quantity. Null when that quantity can't be ordered now.</param>
internal sealed record RepeatLine(
    Guid ProductId, BuyerProduct? Product, decimal Quantity, UnitOfMeasure Unit, decimal? UnitPrice);

/// <summary>What a buyer can order again from an earlier order for one of their locations.</summary>
/// <param name="PlacedAt">In Irish time.</param>
internal sealed record RepeatOrder(
    int Id, int LocationId, string Location, string Town, DateTimeOffset PlacedAt, IReadOnlyList<RepeatLine> Lines);

/// <summary>
///     Shows a customer's buyer what an earlier order would be today. It can be any order that they may read, whoever took it.
///     They then put what they choose of it on their order in progress, with <see cref="BuyerOrders" />.
/// </summary>
internal static class BuyerRepeatOrders
{
    public static void MapBuyerRepeatOrders(this RouteGroupBuilder customer) =>
        customer.MapGet("/orders/{orderId:int}/repeat", ReadAsync);

    private static async Task<IResult> ReadAsync(HttpContext http, int orderId, OrderingDbContext db,
        RepProductStore products, TimeProvider clock, CancellationToken token)
    {
        if (await CustomerAuthentication.CurrentAsync(http, db, clock, token) is not { } account)
            return Results.Unauthorized();

        // What was taken off at the cut-off was ordered too. What was free then is not what the buyer chose to buy.
        var order = await BuyerOrderHistory.Visible(db, account).Where(o => o.Id == orderId)
            .Select(o => new
            {
                o.LocationId,
                o.Location.Name,
                Town = o.Location.Town.Name,
                o.SubmittedAtUtc,
                Lines = o.Lines.Where(line => !line.IsFree && !line.IsReward)
                    .Select(line => new { line.ProductId, line.Quantity, line.Unit }).ToList(),
                NotSupplied = o.NotSuppliedLines.Where(line => !line.IsFree && !line.IsReward)
                    .Select(line => new { line.ProductId, line.Quantity, line.Unit }).ToList()
            })
            .AsSplitQuery()
            .SingleOrDefaultAsync(token);
        if (order is null)
            return Results.NotFound();

        var lines = order.Lines.Concat(order.NotSupplied).DistinctBy(line => line.ProductId).ToArray();
        Dictionary<Guid, RepProduct> sold = (await products.ReadAtAsync(
                order.LocationId, null, [.. lines.Select(line => line.ProductId)], token))
            .ToDictionary(product => product.Id);
        return Results.Ok(new RepeatOrder(
            orderId,
            order.LocationId,
            order.Name,
            order.Town,
            BusinessCalendar.ToLocal(order.SubmittedAtUtc!.Value),
            [
                .. lines.Select(line =>
                    {
                        RepProduct? product = sold.GetValueOrDefault(line.ProductId);
                        bool fits = product is { IsOrderable: true } && product.Measure.Unit == line.Unit &&
                            product.Measure.Allows(line.Quantity);
                        return new RepeatLine(
                            line.ProductId,
                            product is null ? null : BuyerProduct.From(product),
                            line.Quantity,
                            line.Unit,
                            fits ? product!.PriceAt(line.Quantity) : null);
                    })
                    .OrderBy(line => line.Product is null)
                    .ThenBy(line => line.Product?.Name, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(line => line.Product?.Sku, StringComparer.Ordinal)
            ]));
    }
}
