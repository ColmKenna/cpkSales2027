using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.SelfService;

/// <summary>
///     A line on a buyer's order. Product is null when it is not offered online any more, and the line must then go before
///     the order can be placed. UnitPrice is today's price for the quantity, or null without a product. NeedsNewQuantity
///     says that how the product is sold has changed since. IsReward says that offers give it free.
/// </summary>
internal sealed record BuyerOrderLine(
    Guid ProductId,
    BuyerProduct? Product,
    decimal Quantity,
    UnitOfMeasure Unit,
    decimal? UnitPrice,
    bool NeedsNewQuantity,
    bool IsReward,
    IReadOnlyList<LineOffer> Offers)
{
    /// <summary>Whether a rep gave it free of charge.</summary>
    public bool IsFree { get; init; }

    /// <summary>What was sent of it, earliest first, with one entry for each day.</summary>
    public IReadOnlyList<LineDespatch> Sent { get; init; } = [];
}

/// <summary>
///     The order that a buyer is building for a location. Id is null until it has been started. CutOffAt is when it is
///     processed if they place it now, in Irish time.
/// </summary>
internal sealed record BuyerOrder(
    int? Id,
    DateTimeOffset CutOffAt,
    IReadOnlyList<BuyerOrderLine> Lines,
    IReadOnlyList<DraftOrderOffer> Offers,
    IReadOnlyList<DraftOfferWithinReach> WithinReach)
{
    /// <summary>
    ///     Takes only what a customer may know. A rep's page also has tiers, stock, allowances and what is usual at the
    ///     location, and says when the rep lowered a price and why.
    /// </summary>
    /// <param name="despatches">From <see cref="DespatchStore.ReadAsync" />, or null when nothing was sent.</param>
    internal static BuyerOrder From(DraftOrder order, ILookup<Guid, LineDespatch>? despatches = null)
    {
        OrderedLine[] ordered = [.. order.Lines.Select(Ordered)];
        return new BuyerOrder(
            order.Id,
            order.CutOffAt,
            [
                .. order.Lines.Select(line => new BuyerOrderLine(
                    line.ProductId,
                    line.Product is { } product ? BuyerProduct.From(product) : null,
                    line.Quantity,
                    line.Unit,
                    line.UnitPrice,
                    line.NeedsNewQuantity,
                    line.IsReward,
                    line.Offers)
                {
                    IsFree = line.IsFree,
                    Sent = despatches is null ? [] : DespatchStore.ShareOf(Ordered(line), ordered, despatches)
                })
            ],
            order.Offers,
            order.WithinReach);

        static OrderedLine Ordered(DraftOrderLine line) =>
            new(line.ProductId, line.IsFree, line.Quantity, line.Unit, line.UnitPrice, null, null) { IsReward = line.IsReward };
    }
}

/// <summary>
///     Lets a customer's buyer build an order for one of their locations and place it. The order then waits for the cut-off
///     like one that a rep submitted. A buyer has one order in progress for each location.
/// </summary>
internal static class BuyerOrders
{
    // Unit is the one that the buyer saw, so that a quantity never ends up in another unit than they meant.
    private sealed record SetQuantity(decimal Quantity, UnitOfMeasure Unit = UnitOfMeasure.Each);

    private sealed record AddedLine(Guid ProductId, decimal Quantity, UnitOfMeasure Unit = UnitOfMeasure.Each);

    private sealed record AddLines(AddedLine[]? Lines);

    // What the buyer saw. Lines leaves out the free rewards of offers, which Offers says.
    private sealed record PlaceOrder(ReviewedLine[]? Lines, ReviewedOffer[]? Offers = null);

    private sealed record ChangedOrder(int? Id, IReadOnlyList<DraftOrderOffer> LostOffers);

    private sealed record PlacedOrder(int Id, DateTimeOffset CutOffAt);

    public static void MapBuyerOrders(this RouteGroupBuilder customer)
    {
        RouteGroupBuilder order = customer.MapGroup("/locations/{locationId:int}/order");
        order.MapGet("/", ReadAsync);
        order.MapPost("/lines", AddLinesAsync);
        order.MapPost("/lines/{productId:guid}", SetLineAsync);
        order.MapPost("/lines/{productId:guid}/removal", RemoveLineAsync);
        order.MapPost("/{orderId:int}/placement", PlaceAsync);
    }

    private static async Task<IResult> ReadAsync(HttpContext http, int locationId, OrderingDbContext db,
        DraftOrderStore store, TimeProvider clock, CancellationToken token)
    {
        if (await CustomerAuthentication.CurrentAsync(http, db, clock, token) is not { } account)
            return Results.Unauthorized();
        if (!await IsInScopeAsync(db, account, locationId, token))
            return Results.NotFound();

        // The order can be placed from another page between the two reads, and there is then none in progress.
        int? orderId = await store.FindBuyerDraftAsync(locationId, account.ContactId, token);
        (DraftOrderStatus status, DraftOrder? order) =
            await store.ReadAsync(locationId, OrderTaker.From(account), orderId, token);
        if (order is null || order.State != LocationOrderState.Draft)
            (status, order) = await store.ReadAsync(locationId, OrderTaker.From(account), null, token);
        return order is null ? Describe(status) : Results.Ok(BuyerOrder.From(order));
    }

    private static async Task<IResult> SetLineAsync(HttpContext http, int locationId, Guid productId, SetQuantity request,
        OrderingDbContext db, DraftOrderStore store, TimeProvider clock, CancellationToken token)
    {
        if (await CustomerAuthentication.CurrentAsync(http, db, clock, token) is not { } account)
            return Results.Unauthorized();
        if (!await IsInScopeAsync(db, account, locationId, token))
            return Results.NotFound();
        return Describe(await store.StartAsync(
            locationId,
            OrderTaker.From(account),
            Guid.Empty,
            new OrderEntry(productId, request.Quantity, request.Unit),
            cancellationToken: token));
    }

    private static async Task<IResult> AddLinesAsync(HttpContext http, int locationId, AddLines request,
        OrderingDbContext db, DraftOrderStore store, TimeProvider clock, CancellationToken token)
    {
        if (await CustomerAuthentication.CurrentAsync(http, db, clock, token) is not { } account)
            return Results.Unauthorized();
        if (!await IsInScopeAsync(db, account, locationId, token))
            return Results.NotFound();
        if (request.Lines is not { Length: > 0 and <= CallLimits.MaxOrderLines } lines || lines.Any(line => line is null) ||
            lines.DistinctBy(line => line.ProductId).Count() != lines.Length)
            return ValidationProblems.SingleField(
                nameof(AddLines.Lines), $"Send 1 to {CallLimits.MaxOrderLines} different products.");
        return Describe(await store.AddLinesAsync(
            locationId,
            account,
            [.. lines.Select(line => new OrderEntry(line.ProductId, line.Quantity, line.Unit))],
            token));
    }

    private static async Task<IResult> RemoveLineAsync(HttpContext http, int locationId, Guid productId,
        OrderingDbContext db, DraftOrderStore store, TimeProvider clock, CancellationToken token)
    {
        if (await CustomerAuthentication.CurrentAsync(http, db, clock, token) is not { } account)
            return Results.Unauthorized();
        if (!await IsInScopeAsync(db, account, locationId, token))
            return Results.NotFound();
        return await store.FindBuyerDraftAsync(locationId, account.ContactId, token) is { } orderId
            ? Describe(await store.RemoveLineAsync(
                locationId, OrderTaker.From(account), orderId, productId, cancellationToken: token))
            : Results.Ok(new ChangedOrder(null, []));
    }

    private static async Task<IResult> PlaceAsync(HttpContext http, int locationId, int orderId, PlaceOrder request,
        OrderingDbContext db, DraftOrderStore store, OrderCutOff cutOff, TimeProvider clock, CancellationToken token)
    {
        if (await CustomerAuthentication.CurrentAsync(http, db, clock, token) is not { } account)
            return Results.Unauthorized();
        if (!await IsInScopeAsync(db, account, locationId, token))
            return Results.NotFound();
        if (request.Lines is not { Length: > 0 and <= CallLimits.MaxOrderLines } lines || lines.Any(line => line is null))
            return ValidationProblems.SingleField(
                nameof(PlaceOrder.Lines), $"Send 1 to {CallLimits.MaxOrderLines} lines.");

        DraftOrderResult result = await store.SubmitAsync(
            locationId, OrderTaker.From(account), orderId, lines, request.Offers, token);
        if (result.Status != DraftOrderStatus.Done)
            return Describe(result);
        DateTimeOffset? placedAt = await db.LocationOrders.Where(order => order.Id == orderId)
            .Select(order => order.SubmittedAtUtc).SingleAsync(token);
        return Results.Ok(new PlacedOrder(orderId, BusinessCalendar.ToLocal(cutOff.NextAfter(placedAt!.Value))));
    }

    private static Task<bool> IsInScopeAsync(
        OrderingDbContext db, CustomerAccess account, int locationId, CancellationToken token) =>
        BuyerLocations.Scope(db, account).AnyAsync(location => location.Id == locationId, token);

    private static IResult Describe(DraftOrderStatus status) => Describe(new DraftOrderResult(status));

    private static IResult Describe(DraftOrderResult result) => result.Status switch
    {
        DraftOrderStatus.Done => Results.Ok(new ChangedOrder(result.OrderId, result.LostOffers ?? [])),
        DraftOrderStatus.NotFound => Results.NotFound(),
        DraftOrderStatus.Closed => Results.Conflict(),
        DraftOrderStatus.Changed => Results.StatusCode(StatusCodes.Status412PreconditionFailed),
        DraftOrderStatus.QuantityNotAllowed => ValidationProblems.SingleField(
            nameof(SetQuantity.Quantity),
            $"Enter a quantity up to {CallLimits.MaxOrderQuantity} that fits the product's minimum and step."),
        DraftOrderStatus.Full => ValidationProblems.SingleField(
            nameof(PlaceOrder.Lines), $"An order can have up to {CallLimits.MaxOrderLines} products."),
        _ => Results.UnprocessableEntity()
    };
}
