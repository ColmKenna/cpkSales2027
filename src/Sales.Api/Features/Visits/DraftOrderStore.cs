using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Pricing;
using Sales.Api.Features.SelfService;

namespace Sales.Api.Features.Visits;

/// <summary>
///     Builds and submits the orders of a rep, or of a buyer who orders online, and changes or cancels them until they are accepted. Every change is stored
///     at once. A location that is closed for good takes no new orders, and its drafts can only be deleted until it is
///     reopened. A submitted order carries on there. It stays the business of the rep who took it, even when the location is assigned to
///     someone else, because nobody else can change it.
/// </summary>
internal sealed partial class DraftOrderStore(
    OrderingDbContext db,
    CoverageStore coverage,
    RepProductStore products,
    OrderCutOff cutOff,
    TimeProvider timeProvider)
{
    /// <summary>How many offers within reach an order shows at most, so that they stay a help.</summary>
    public const int MaxWithinReach = 5;

    /// <summary>When an order that is submitted at a moment is accepted, in the reps' local time.</summary>
    public DateTimeOffset CutOffAfter(DateTimeOffset submittedAt) => BusinessCalendar.ToLocal(cutOff.NextAfter(submittedAt));

    /// <summary>How many of a location's submitted orders decide what it usually orders.</summary>
    public const int UsualOrders = 20;

    private const int MaxAttempts = 5;

    /// <summary>
    ///     Starts an order without a call, with its first line. Starting it again with the same submission id
    ///     changes that line on the first one instead.
    /// </summary>
    /// <param name="replaces">The product that the rep orders this one instead of, if any.</param>
    public async Task<DraftOrderResult> StartAsync(
        int locationId,
        OrderTaker taker,
        Guid submissionId,
        OrderEntry line,
        Guid? replaces = null,
        CancellationToken cancellationToken = default)
    {
        if (await FindStartedAsync(locationId, taker, submissionId, cancellationToken) is { } started)
            return await SetLineAsync(
                new SetLineRequest(locationId, taker, started, line, Replaces: replaces), cancellationToken);
        if (!await CanDraftAsync(locationId, taker, cancellationToken))
            return new DraftOrderResult(DraftOrderStatus.Closed);

        (DraftOrderStatus status, LocationOrder? order) =
            await BuildDraftOrderAsync(locationId, taker, submissionId, line, replaces, cancellationToken);
        if (status != DraftOrderStatus.Done)
            return new DraftOrderResult(status);

        // Two copies of one request can arrive together. The index lets one in, and the other finds it.
        int? other = null;
        bool added = await db.TryInsertAsync(
            order!,
            async () => (other = await FindStartedAsync(locationId, taker, submissionId, cancellationToken)) is not null,
            cancellationToken);
        return added
            ? new DraftOrderResult(DraftOrderStatus.Done, order!.Id)
            : await SetLineAsync(
                new SetLineRequest(locationId, taker, other!.Value, line, Replaces: replaces), cancellationToken);
    }

    // A buyer has one order in progress for each location, whichever page or device they continue it on.
    private Task<int?> FindStartedAsync(
        int locationId, OrderTaker taker, Guid submissionId, CancellationToken cancellationToken) =>
        taker.Buyer is { } buyer
            ? FindBuyerDraftAsync(locationId, buyer.ContactId, cancellationToken)
            : FindStartedOrderAsync(taker.RepId!, submissionId, cancellationToken);

    private async Task<(DraftOrderStatus Status, LocationOrder? Order)> BuildDraftOrderAsync(
        int locationId,
        OrderTaker taker,
        Guid submissionId,
        OrderEntry line,
        Guid? replaces,
        CancellationToken cancellationToken)
    {
        RepProduct? product = await FindVisibleAsync(locationId, taker.RepId, line.ProductId, cancellationToken);
        if (product is not { IsOrderable: true })
            return (DraftOrderStatus.ProductUnavailable, null);
        if (CheckQuantity(line, product.Measure) is { } refusal)
            return (refusal, null);

        // The location is assigned to a rep, so they are saved already, because the assignment refers to them.
        var order = new LocationOrder
        {
            LocationId = locationId,
            RepId = taker.RepId,
            CustomerContactId = taker.Buyer?.ContactId,
            State = LocationOrderState.Draft,
            CapturedAtUtc = timeProvider.GetUtcNow(),
            SubmissionId = taker.Buyer is null ? submissionId : null,
            Lines =
            [
                new LocationOrderLine { ProductId = line.ProductId, Quantity = line.Quantity, Unit = line.Unit }
            ],
            Replacements = await FindReplacedAsync(taker.RepId, line.ProductId, replaces, cancellationToken) is { } replaced
                ? [replaced]
                : []
        };
        return (DraftOrderStatus.Done, order);
    }

    /// <summary>
    ///     Puts products on the order that a buyer has in progress for a location, and starts one when there is none. A
    ///     product that is on it already keeps its quantity, so doing this again changes nothing. When one of the others
    ///     can't be ordered like this, nothing is added.
    /// </summary>
    /// <param name="entries">Each for another product.</param>
    public async Task<DraftOrderResult> AddLinesAsync(
        int locationId, CustomerAccess buyer, IReadOnlyList<OrderEntry> entries, CancellationToken cancellationToken = default)
    {
        OrderTaker taker = OrderTaker.From(buyer);
        if (await FindBuyerDraftAsync(locationId, buyer.ContactId, cancellationToken) is { } started)
            return await AddToAsync(started);
        if (!await CanDraftAsync(locationId, taker, cancellationToken))
            return new DraftOrderResult(DraftOrderStatus.Closed);

        var order = new LocationOrder
        {
            LocationId = locationId,
            RepId = null,
            CustomerContactId = buyer.ContactId,
            State = LocationOrderState.Draft,
            CapturedAtUtc = timeProvider.GetUtcNow()
        };
        DraftOrderStatus status = await AddMissingLinesAsync(locationId, order, entries, cancellationToken);
        if (status != DraftOrderStatus.Done)
            return new DraftOrderResult(status);

        // Another page can start the order at the same time. The index lets one in, and the other adds to it.
        int? other = null;
        bool added = await db.TryInsertAsync(
            order,
            async () => (other = await FindBuyerDraftAsync(locationId, buyer.ContactId, cancellationToken)) is not null,
            cancellationToken);
        return added ? new DraftOrderResult(DraftOrderStatus.Done, order.Id) : await AddToAsync(other!.Value);

        Task<DraftOrderResult> AddToAsync(int orderId) => ChangeAsync(
            new OrderChangeOptions(locationId, taker, orderId, LocationOrderState.Draft),
            (draft, _) => AddMissingLinesAsync(locationId, draft, entries, cancellationToken),
            cancellationToken);
    }

    private async Task<DraftOrderStatus> AddMissingLinesAsync(
        int locationId, LocationOrder draft, IReadOnlyList<OrderEntry> entries, CancellationToken cancellationToken)
    {
        OrderEntry[] missing = [.. entries.Where(entry => FindLine(draft, entry.ProductId) is null)];
        if (CountLines(draft) + missing.Length > CallLimits.MaxOrderLines)
            return DraftOrderStatus.Full;

        Dictionary<Guid, RepProduct> sold = (await products.ReadAtAsync(
                locationId, null, [.. missing.Select(entry => entry.ProductId)], cancellationToken))
            .ToDictionary(product => product.Id);
        foreach (OrderEntry entry in missing)
        {
            if (sold.GetValueOrDefault(entry.ProductId) is not { IsOrderable: true } product)
                return DraftOrderStatus.ProductUnavailable;
            if (CheckQuantity(entry, product.Measure) is { } refusal)
                return refusal;
            draft.Lines.Add(new LocationOrderLine
            {
                ProductId = entry.ProductId, Quantity = entry.Quantity, Unit = entry.Unit
            });
            if (draft.RemovedLines.SingleOrDefault(removed => removed.ProductId == entry.ProductId) is { } earlier)
                draft.RemovedLines.Remove(earlier);
        }

        return DraftOrderStatus.Done;
    }

    /// <summary>Finds the order that a buyer has not placed yet for a location. There is one at most.</summary>
    public Task<int?> FindBuyerDraftAsync(int locationId, int contactId, CancellationToken cancellationToken = default) =>
        db.LocationOrders
            .Where(o => o.CustomerContactId == contactId && o.LocationId == locationId && o.State == LocationOrderState.Draft)
            .Select(o => (int?)o.Id)
            .SingleOrDefaultAsync(cancellationToken);

    /// <summary>
    ///     Puts a product on an order, or changes how much of it is ordered. On a submitted order, a product that is
    ///     there already keeps its price and its unit whatever the new quantity is, and a new one gets today's. Its offers
    ///     follow the new quantities, as after every change to a submitted order. A product that can no longer be ordered
    ///     keeps the line that it has, which can only go down.
    /// </summary>
    public Task<DraftOrderResult> SetLineAsync(SetLineRequest request, CancellationToken cancellationToken = default) =>
        ChangeAsync(
            new OrderChangeOptions(
                request.LocationId,
                request.Taker,
                request.OrderId,
                request.State,
                ChangedProductId: request.Entry.ProductId),
            (order, product) => ApplySetLineAsync(order, product, request, cancellationToken),
            cancellationToken);

    private async Task<DraftOrderStatus> ApplySetLineAsync(
        LocationOrder order, RepProduct? product, SetLineRequest request, CancellationToken cancellationToken)
    {
        LocationOrderLine? line = FindLine(order, request.Entry.ProductId);
        if (ValidateSetLine(line, product, request) is { } refusal)
            return refusal;
        if (UpsertPaidLine(order, line, product!, request) is var status && status != DraftOrderStatus.Done)
            return status;
        await SyncLineReplacementsAsync(order, request, cancellationToken);
        return DraftOrderStatus.Done;
    }

    private static DraftOrderStatus? ValidateSetLine(
        LocationOrderLine? line, RepProduct? product, SetLineRequest request)
    {
        if (product is null)
            return DraftOrderStatus.ProductUnavailable;
        if (!product.IsOrderable &&
            (line is null || request.Entry.Unit != line.Unit || request.Entry.Quantity > line.Quantity))
            return DraftOrderStatus.ProductUnavailable;

        ProductMeasure measure = request.State == LocationOrderState.Pending && line is not null
            ? MeasureOf(line, product)
            : product.Measure;
        return CheckQuantity(request.Entry, measure);
    }

    private static DraftOrderStatus UpsertPaidLine(
        LocationOrder order, LocationOrderLine? line, RepProduct product, SetLineRequest request)
    {
        OrderEntry entry = request.Entry;
        if (line is not null)
        {
            // A price for another unit says nothing about this one.
            if (line.Unit != entry.Unit)
                ClearOverride(line);
            (line.Quantity, line.Unit) = (entry.Quantity, entry.Unit);
            return DraftOrderStatus.Done;
        }

        if (CountLines(order) >= CallLimits.MaxOrderLines)
            return DraftOrderStatus.Full;
        bool isSubmitted = request.State == LocationOrderState.Pending;
        if (isSubmitted && (request.SeenPrice != product.PriceAt(entry.Quantity) || HasOtherUnit(order, entry)))
            return DraftOrderStatus.Changed;

        order.Lines.Add(new LocationOrderLine
        {
            ProductId = entry.ProductId,
            Quantity = entry.Quantity,
            Unit = entry.Unit,
            UnitPrice = isSubmitted ? product.PriceAt(entry.Quantity) : null
        });
        return DraftOrderStatus.Done;
    }

    private async Task SyncLineReplacementsAsync(
        LocationOrder order, SetLineRequest request, CancellationToken cancellationToken)
    {
        Guid productId = request.Entry.ProductId;
        if (order.RemovedLines.SingleOrDefault(removed => removed.ProductId == productId) is { } earlier)
            order.RemovedLines.Remove(earlier);
        if (order.Replacements.All(r => (r.ProductId, r.ReplacementId) != (request.Replaces, productId)) &&
            await FindReplacedAsync(request.Taker.RepId, productId, request.Replaces, cancellationToken) is { } replaced)
            order.Replacements.Add(replaced);
    }

    /// <summary>
    ///     Takes a product off an order. Doing it again changes nothing. A draft can be left empty, but a submitted
    ///     order keeps its last line.
    /// </summary>
    /// <param name="state">The state that the rep saw the order in, draft or pending.</param>
    public Task<DraftOrderResult> RemoveLineAsync(
        int locationId,
        OrderTaker taker,
        int orderId,
        Guid productId,
        LocationOrderState state = LocationOrderState.Draft,
        CancellationToken cancellationToken = default) =>
        ChangeAsync(
            new OrderChangeOptions(locationId, taker, orderId, state, ChangedProductId: productId),
            (order, _) =>
            {
                if (FindLine(order, productId) is { } line)
                {
                    if (state == LocationOrderState.Pending && CountLines(order) == 1)
                        return Task.FromResult(DraftOrderStatus.LastLine);
                    order.Lines.Remove(line);
                    order.RemovedLines.Add(new RemovedOrderLine { ProductId = productId });
                    foreach (OrderReplacement replacement in order.Replacements.Where(r => r.ReplacementId == productId).ToArray())
                        order.Replacements.Remove(replacement);
                }

                return Task.FromResult(DraftOrderStatus.Done);
            },
            cancellationToken);

    /// <summary>
    ///     Gives a line a lower price than it has, for one of its unit, within the rep's discount allowance. It applies at
    ///     once, and replaces an earlier one. A submitted line goes down from its fixed price. A line that an offer uses
    ///     takes no other discount.
    /// </summary>
    public Task<DraftOrderResult> OverridePriceAsync(
        PriceOverrideRequest request, CancellationToken cancellationToken = default) =>
        ChangeAsync(
            new OrderChangeOptions(request.LocationId, request.RepId, request.OrderId, request.State),
            (order, _) => ApplyPriceOverrideAsync(order, request, cancellationToken),
            cancellationToken);

    private async Task<DraftOrderStatus> ApplyPriceOverrideAsync(
        LocationOrder order, PriceOverrideRequest request, CancellationToken cancellationToken)
    {
        if (FindLine(order, request.ProductId) is not { } line)
            return DraftOrderStatus.Changed;
        if (await FindVisibleAsync(request.LocationId, request.RepId, request.ProductId, cancellationToken) is not { } product)
            return DraftOrderStatus.ProductUnavailable;
        if (request.State == LocationOrderState.Draft && line.Unit != product.Measure.Unit)
            return DraftOrderStatus.Changed;
        if (await IsLineInOfferAsync(order, line, request.State, cancellationToken))
            return DraftOrderStatus.InOffer;

        decimal resolved = line.PriceBeforeOverride ?? line.UnitPrice ?? product.PriceAt(line.Quantity);
        if (request.Price >= resolved)
            return DraftOrderStatus.PriceNotLower;
        if (request.Price < DiscountAllowance.FloorFor(resolved, await ReadDiscountPercentAsync(request.RepId, cancellationToken)))
            return DraftOrderStatus.BelowFloor;

        (line.OverridePrice, line.OverrideReason) = (request.Price, request.Reason);
        if (request.State == LocationOrderState.Pending)
            (line.UnitPrice, line.PriceBeforeOverride) = (request.Price, resolved);
        return DraftOrderStatus.Done;
    }

    private Task<bool> IsLineInOfferAsync(
        LocationOrder order, LocationOrderLine line, LocationOrderState state, CancellationToken cancellationToken) =>
        state == LocationOrderState.Pending
            ? Task.FromResult(line.IsInOffer)
            : IsInOfferAsync(order, line, cancellationToken);

    /// <summary>
    ///     Gives a line back the price that it has without the rep's lower one. Doing it again changes nothing.
    /// </summary>
    /// <param name="state">The state that the rep saw the order in, draft or pending.</param>
    public Task<DraftOrderResult> RemoveOverrideAsync(
        int locationId,
        string repId,
        int orderId,
        Guid productId,
        LocationOrderState state = LocationOrderState.Draft,
        CancellationToken cancellationToken = default) =>
        ChangeAsync(new OrderChangeOptions(locationId, repId, orderId, state), (order, _) =>
        {
            if (FindLine(order, productId) is { } line)
            {
                line.UnitPrice = line.PriceBeforeOverride ?? line.UnitPrice;
                ClearOverride(line);
            }

            return Task.FromResult(DraftOrderStatus.Done);
        }, cancellationToken);

    /// <summary>Cancels a submitted order that is not accepted yet. Cancelling it again changes nothing.</summary>
    public Task<DraftOrderResult> CancelAsync(
        int locationId, OrderTaker taker, int orderId, CancellationToken cancellationToken = default) =>
        ChangeAsync(
            new OrderChangeOptions(
                locationId,
                taker,
                orderId,
                LocationOrderState.Pending,
                IsDoneAlready: order => order.State == LocationOrderState.Cancelled),
            (order, _) =>
            {
                order.State = LocationOrderState.Cancelled;
                return Task.FromResult(DraftOrderStatus.Done);
            },
            cancellationToken);

    /// <summary>
    ///     Flags or unflags a draft or pending order for Head Office attention. An optional note is trimmed and kept only
    ///     while the order is flagged.
    /// </summary>
    public Task<DraftOrderResult> SetFlagAsync(
        OrderFlagRequest request, CancellationToken cancellationToken = default) =>
        ChangeAsync(
            new OrderChangeOptions(
                request.LocationId, request.RepId, request.OrderId, request.State, RecalculateOffers: false),
            (order, _) =>
            {
                order.IsFlagged = request.IsFlagged;
                order.FlagNote = request.IsFlagged && !string.IsNullOrWhiteSpace(request.Note)
                    ? request.Note.Trim()
                    : null;
                return Task.FromResult(DraftOrderStatus.Done);
            },
            cancellationToken);

    /// <summary>
    ///     Deletes a draft for good. The rep can do this after the location is assigned to someone else, because
    ///     nobody else can see the draft.
    /// </summary>
    public Task<DraftOrderResult> DeleteAsync(
        int locationId, string repId, int orderId, CancellationToken cancellationToken = default) =>
        ChangeAsync(
            new OrderChangeOptions(locationId, repId, orderId, LocationOrderState.Draft, NeedsLocation: false),
            (order, _) =>
            {
                db.LocationOrders.Remove(order);
                return Task.FromResult(DraftOrderStatus.Done);
            },
            cancellationToken);

    /// <summary>
    ///     Whether a rep may see what products cost at a location: it is theirs now, or they have an order there, which
    ///     they can still change after the location is assigned to someone else.
    /// </summary>
    public async Task<bool> CanSeePricesAsync(
        int locationId, string repId, CancellationToken cancellationToken = default) =>
        await coverage.IsAssignedAsync(locationId, repId, cancellationToken) ||
        await db.LocationOrders.AnyAsync(o => o.LocationId == locationId && o.RepId == repId, cancellationToken);

    /// <summary>Whether somebody can change and submit a draft of theirs.</summary>
    private Task<bool> CanChangeDraftAsync(int orderId, OrderTaker taker, CancellationToken cancellationToken) =>
        taker.Buyer is { } buyer
            ? db.LocationOrders.AnyAsync(
                o => o.Id == orderId && BuyerLocations.Scope(db, buyer).Any(l => l.Id == o.LocationId), cancellationToken)
            : db.LocationOrders.DraftableAt(coverage.AssignedTo(taker.RepId!)).AnyAsync(o => o.Id == orderId, cancellationToken);

    /// <summary>Whether somebody can start a draft at a location: it is open, and the rep's now or one that the buyer orders for.</summary>
    private async Task<bool> CanDraftAsync(int locationId, OrderTaker taker, CancellationToken cancellationToken) =>
        taker.Buyer is { } buyer
            ? await BuyerLocations.Scope(db, buyer).AnyAsync(l => l.Id == locationId, cancellationToken)
            : await coverage.IsAssignedAsync(locationId, taker.RepId!, cancellationToken) &&
              !await db.IsClosedForGoodAsync(locationId, cancellationToken);

    private IQueryable<LocationOrder> OrdersOf(OrderTaker taker)
    {
        if (taker.Buyer is not { ContactId: var contactId })
            return db.LocationOrders.Where(o => o.RepId == taker.RepId);
        return db.LocationOrders.Where(o => o.CustomerContactId == contactId);
    }

    // An order stops being open at its cut-off, even if it takes a moment longer to be marked as accepted.
    private bool IsOpen(LocationOrder order) =>
        order.State is LocationOrderState.Draft or LocationOrderState.Pending && !cutOff.HasPassedFor(order);

    /// <summary>Whether the customer pays for a line, so that it is neither from the rep's allowance nor from an offer.</summary>
    private static bool IsPaid(LocationOrderLine line) => line is { IsFree: false, IsReward: false };

    /// <summary>How many lines the rep put on the order. What offers give free comes and goes by itself.</summary>
    private static int CountLines(LocationOrder order) => order.Lines.Count(line => !line.IsReward);

    /// <summary>Finds the line that the customer pays for, or the one that the rep gives free of charge.</summary>
    private static LocationOrderLine? FindLine(LocationOrder order, Guid productId, bool isFree = false) =>
        order.Lines.SingleOrDefault(line => line.ProductId == productId && !line.IsReward && line.IsFree == isFree);

    /// <summary>
    ///     Whether a submitted order has a product in another unit than a new line of it would be. The two could not be
    ///     despatched together.
    /// </summary>
    private static bool HasOtherUnit(LocationOrder order, OrderEntry entry) =>
        order.Lines.Any(line => line.ProductId == entry.ProductId && line.Unit != entry.Unit);

    private Task<int?> FindStartedOrderAsync(string repId, Guid submissionId, CancellationToken cancellationToken) =>
        db.LocationOrders
            .Where(o => o.RepId == repId && o.SubmissionId == submissionId)
            .Select(o => (int?)o.Id)
            .SingleOrDefaultAsync(cancellationToken);

    private async Task<RepProduct?> FindVisibleAsync(
        int locationId, string? repId, Guid productId, CancellationToken cancellationToken) =>
        (await products.ReadAtAsync(locationId, repId, [productId], cancellationToken)).SingleOrDefault();

    private Task<decimal> ReadDiscountPercentAsync(string? repId, CancellationToken cancellationToken) =>
        repId is null ? Task.FromResult(0m) :
            db.Reps.Where(rep => rep.Id == repId).Select(rep => rep.DiscountPercent).SingleOrDefaultAsync(cancellationToken);

    private static decimal? LowerOf(decimal? overridePrice, decimal? resolved) =>
        overridePrice < resolved ? overridePrice : resolved;

    private static void ClearOverride(LocationOrderLine line) =>
        (line.OverridePrice, line.OverrideReason, line.PriceBeforeOverride) = (null, null, null);

    /// <summary>
    ///     Describes what a product is ordered instead of. Returns null when that is nothing, or a product that the rep
    ///     may no longer see. That is no reason to refuse the order, because it no longer shows that product.
    /// </summary>
    private async Task<OrderReplacement?> FindReplacedAsync(
        string? repId, Guid productId, Guid? replaces, CancellationToken cancellationToken) =>
        replaces is { } originalId && originalId != productId &&
        await products.VisibleTo(repId).AnyAsync(item => item.Id == originalId, cancellationToken)
            ? new OrderReplacement { ProductId = originalId, ReplacementId = productId }
            : null;

    private static DraftOrderStatus? CheckQuantity(OrderEntry entry, ProductMeasure measure) =>
        entry.Unit != measure.Unit ? DraftOrderStatus.Changed
        : !measure.Allows(entry.Quantity) ? DraftOrderStatus.QuantityNotAllowed
        : null;

    /// <summary>
    ///     The measure that a new quantity on a submitted line must follow. Its price is for the unit that it has, so
    ///     the line keeps that unit when the product changes to another.
    /// </summary>
    private static ProductMeasure MeasureOf(LocationOrderLine line, RepProduct product) =>
        line.Unit == product.Measure.Unit ? product.Measure : ProductMeasure.AnyIn(line.Unit);

    /// <summary>Whether a line could be entered as it is now, after any change to how the product is sold.</summary>
    private static bool IsSoldLike(LocationOrderLine line, RepProduct product) =>
        line.Unit == product.Measure.Unit && product.Measure.Allows(line.Quantity);
}
