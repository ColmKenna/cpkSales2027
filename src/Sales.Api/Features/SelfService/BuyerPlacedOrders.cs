using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Pricing;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.SelfService;

/// <summary>An order that waits for its cut-off, or that is on hold.</summary>
/// <param name="CutOffAt">When it is processed, in Irish time. Null when it is on hold.</param>
internal sealed record WaitingOrder(
    int Id, int LocationId, string Location, string Town, LocationOrderState State, DateTimeOffset? CutOffAt);

/// <summary>What was taken off an order at its cut-off. Product is null when it is not offered online any more.</summary>
internal sealed record BuyerNotSupplied(string? Product, decimal Quantity, UnitOfMeasure Unit);

/// <summary>An order for one of a buyer's locations, as it is now. The times are in Irish time.</summary>
/// <param name="Order">Its lines at their fixed prices, and its offers. Its CutOffAt is when it is or was processed.</param>
/// <param name="IsWaiting">Whether its cut-off is still to come.</param>
/// <param name="CanChange">Whether the buyer can change its products now.</param>
/// <param name="CanCancel">Whether the buyer can cancel it now.</param>
/// <param name="RejectionReason">Why we rejected it, or null.</param>
/// <param name="IsOwn">Whether the buyer placed it themselves. Only then can they change or cancel it.</param>
/// <param name="Colleague">The other buyer who placed it. Null for the buyer's own order and for one that a rep took.</param>
internal sealed record BuyerPlacedOrder(
    int Id,
    int LocationId,
    string Location,
    string Town,
    LocationOrderState State,
    DateTimeOffset PlacedAt,
    BuyerOrder Order,
    bool IsWaiting,
    bool CanChange,
    bool CanCancel,
    string? RejectionReason,
    IReadOnlyList<BuyerNotSupplied> NotSupplied,
    CompanyContact Contact,
    DespatchProgress Despatched,
    bool IsOwn,
    string? Colleague);

/// <summary>
///     Shows a customer's buyer the orders for their locations, and lets them change or cancel one that they placed until its
///     cut-off as far as <see cref="OnlineOrderOptions.ChangesBeforeCutOff" /> allows. An order that was placed for several branches is one
///     order for each of them here.
/// </summary>
internal static class BuyerPlacedOrders
{
    /// <summary>The prices of a product as the buyer saw them.</summary>
    private sealed record SeenPrices(decimal UnitPrice, PriceStep[]? Breaks);

    /// <param name="Unit">The one that the buyer saw.</param>
    /// <param name="Seen">Needed for a product that is not on the order yet, because that gets today's price.</param>
    private sealed record SetQuantity(decimal Quantity, UnitOfMeasure Unit = UnitOfMeasure.Each, SeenPrices? Seen = null);

    private sealed record ChangedOrder(int Id, IReadOnlyList<DraftOrderOffer> LostOffers);

    public static void MapBuyerPlacedOrders(this RouteGroupBuilder customer)
    {
        customer.MapGet("/orders/waiting", ListWaitingAsync);
        RouteGroupBuilder order = customer.MapGroup("/orders/{orderId:int}");
        order.MapGet("/", ReadAsync);
        order.MapPost("/lines/{productId:guid}", SetLineAsync);
        order.MapPost("/lines/{productId:guid}/removal", RemoveLineAsync);
        order.MapPost("/cancellation", CancelAsync);
    }

    private static async Task<IResult> ListWaitingAsync(HttpContext http, OrderingDbContext db, OrderCutOff cutOff,
        TimeProvider clock, CancellationToken token)
    {
        if (await CustomerAuthentication.CurrentAsync(http, db, clock, token) is not { } account)
            return Results.Unauthorized();
        DateTimeOffset due = cutOff.LatestUtc;
        var waiting = await PlacedBy(db, account)
            .Where(o => o.State == LocationOrderState.Held ||
                (o.State == LocationOrderState.Pending && o.SubmittedAtUtc >= due))
            .OrderByDescending(o => o.Id)
            .Select(o => new { o.Id, o.LocationId, o.Location.Name, Town = o.Location.Town.Name, o.State, o.SubmittedAtUtc })
            .ToListAsync(token);
        return Results.Ok(waiting.Select(o => new WaitingOrder(
            o.Id,
            o.LocationId,
            o.Name,
            o.Town,
            o.State,
            o.State == LocationOrderState.Held ? null : BusinessCalendar.ToLocal(cutOff.NextAfter(o.SubmittedAtUtc!.Value)))));
    }

    private static async Task<IResult> ReadAsync(HttpContext http, int orderId, OrderingDbContext db, DraftOrderStore store,
        RepProductStore products, OrderCutOff cutOff, IOptions<OnlineOrderOptions> options, TimeProvider clock,
        CancellationToken token)
    {
        if (await CustomerAuthentication.CurrentAsync(http, db, clock, token) is not { } account)
            return Results.Unauthorized();
        var found = await BuyerOrderHistory.Visible(db, account).Where(o => o.Id == orderId)
            .Select(o => new
            {
                o.LocationId,
                o.Location.Name,
                Town = o.Location.Town.Name,
                o.SubmittedAtUtc,
                o.RejectionReason,
                o.Despatched,
                o.CustomerContactId,
                Buyer = o.CustomerContact!.Name,
                NotSupplied = o.NotSuppliedLines
                    .Select(line => new
                    {
                        Product = products.Unrestricted.Where(item => item.Id == line.ProductId)
                            .Select(item => item.Name).FirstOrDefault(),
                        line.Quantity,
                        line.Unit
                    })
                    .ToList()
            })
            .SingleOrDefaultAsync(token);
        if (found is null ||
            await store.ReadPlacedAsync(found.LocationId, OrderTaker.From(account), orderId, token) is not { } order)
            return Results.NotFound();

        bool isWaiting = order.State == LocationOrderState.Pending && found.SubmittedAtUtc >= cutOff.LatestUtc;
        bool isOwn = found.CustomerContactId == account.ContactId;
        OnlineOrderChanges allowed = isOwn ? options.Value.ChangesBeforeCutOff : OnlineOrderChanges.None;
        ILookup<Guid, LineDespatch>? despatches = found.Despatched == DespatchProgress.None
            ? null
            : await DespatchStore.ReadAsync(db, orderId, token);
        return Results.Ok(new BuyerPlacedOrder(
            orderId,
            found.LocationId,
            found.Name,
            found.Town,
            order.State,
            BusinessCalendar.ToLocal(found.SubmittedAtUtc!.Value),
            BuyerOrder.From(order, despatches),
            isWaiting,
            isWaiting && allowed == OnlineOrderChanges.ChangeAndCancel,
            isWaiting && allowed != OnlineOrderChanges.None,
            order.State == LocationOrderState.Rejected ? found.RejectionReason : null,
            [
                .. found.NotSupplied.OrderBy(line => line.Product is null)
                    .ThenBy(line => line.Product, StringComparer.OrdinalIgnoreCase)
                    .Select(line => new BuyerNotSupplied(line.Product, line.Quantity, line.Unit))
            ],
            options.Value.Contact,
            found.Despatched,
            isOwn,
            isOwn ? null : found.Buyer));
    }

    private static Task<IResult> SetLineAsync(HttpContext http, int orderId, Guid productId, SetQuantity request,
        OrderingDbContext db, DraftOrderStore store, RepProductStore products, IOptions<OnlineOrderOptions> options,
        TimeProvider clock, CancellationToken token) =>
        ChangeAsync(http, orderId, OnlineOrderChanges.ChangeAndCancel, db, options, clock, async (locationId, buyer) =>
        {
            // The price depends on the quantity, and the buyer saw every step of it. So the steps must still be the same.
            decimal? price = null;
            if (request.Seen is { } seen &&
                (await products.ReadAtAsync(locationId, null, [productId], token)).SingleOrDefault() is { } product)
            {
                BuyerProduct shown = BuyerProduct.From(product);
                if (seen.UnitPrice == shown.UnitPrice && (seen.Breaks ?? []).SequenceEqual(shown.Breaks))
                    price = product.PriceAt(request.Quantity);
            }

            return await store.SetLineAsync(
                new SetLineRequest(
                    locationId,
                    buyer,
                    orderId,
                    new OrderEntry(productId, request.Quantity, request.Unit),
                    LocationOrderState.Pending,
                    price),
                token);
        }, token);

    private static Task<IResult> RemoveLineAsync(HttpContext http, int orderId, Guid productId, OrderingDbContext db,
        DraftOrderStore store, IOptions<OnlineOrderOptions> options, TimeProvider clock, CancellationToken token) =>
        ChangeAsync(http, orderId, OnlineOrderChanges.ChangeAndCancel, db, options, clock, (locationId, buyer) =>
            store.RemoveLineAsync(locationId, buyer, orderId, productId, LocationOrderState.Pending, token), token);

    private static Task<IResult> CancelAsync(HttpContext http, int orderId, OrderingDbContext db, DraftOrderStore store,
        IOptions<OnlineOrderOptions> options, TimeProvider clock, CancellationToken token) =>
        ChangeAsync(http, orderId, OnlineOrderChanges.CancelOnly, db, options, clock, (locationId, buyer) =>
            store.CancelAsync(locationId, buyer, orderId, token), token);

    /// <param name="needed">The least that must be allowed for the change. More of it allows less too.</param>
    private static async Task<IResult> ChangeAsync(HttpContext http, int orderId, OnlineOrderChanges needed,
        OrderingDbContext db, IOptions<OnlineOrderOptions> options, TimeProvider clock,
        Func<int, OrderTaker, Task<DraftOrderResult>> changeAsync, CancellationToken token)
    {
        if (await CustomerAuthentication.CurrentAsync(http, db, clock, token) is not { } account)
            return Results.Unauthorized();
        if (await PlacedBy(db, account).Where(o => o.Id == orderId).Select(o => (int?)o.LocationId)
                .SingleOrDefaultAsync(token) is not { } locationId)
            return Results.NotFound();
        if (options.Value.ChangesBeforeCutOff < needed)
            return Results.Conflict();

        DraftOrderResult result = await changeAsync(locationId, OrderTaker.From(account));
        return result.Status switch
        {
            DraftOrderStatus.Done => Results.Ok(new ChangedOrder(orderId, result.LostOffers ?? [])),
            DraftOrderStatus.NotFound => Results.NotFound(),
            DraftOrderStatus.Closed => Results.Conflict(),
            DraftOrderStatus.Changed => Results.StatusCode(StatusCodes.Status412PreconditionFailed),
            DraftOrderStatus.LastLine or DraftOrderStatus.Full or DraftOrderStatus.QuantityNotAllowed => Results.BadRequest(),
            _ => Results.UnprocessableEntity()
        };
    }

    /// <summary>What a buyer placed themselves, for the locations that they may still order for.</summary>
    private static IQueryable<LocationOrder> PlacedBy(OrderingDbContext db, CustomerAccess account) =>
        BuyerOrderHistory.Visible(db, account).Where(o => o.CustomerContactId == account.ContactId);
}
