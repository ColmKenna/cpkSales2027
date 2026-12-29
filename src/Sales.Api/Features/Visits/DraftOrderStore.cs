using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Pricing;
using Sales.Api.Features.SelfService;

namespace Sales.Api.Features.Visits;

/// <summary>
///     A line on an order. Product is null when the rep may no longer see it, and the line must then go before a
///     draft can be submitted. UnitPrice is the fixed price on a submitted order. On a draft it is today's for
///     the line's quantity, or null without a product. UsualQuantity is what the location usually orders, given only when this is a lot more.
///     Unit is what the quantity is in. NeedsNewQuantity says that how the product is sold has changed since, so that
///     the rep must enter the quantity again before a draft can be submitted. On a submitted order, the product's
///     measure is the one that the line's quantity follows, which keeps its unit. A product has another line for what
///     the rep gives of it free of charge, which costs nothing.
/// </summary>
internal sealed record DraftOrderLine(
    Guid ProductId,
    RepProduct? Product,
    decimal Quantity,
    UnitOfMeasure Unit,
    decimal? UnitPrice,
    decimal? UsualQuantity,
    bool NeedsNewQuantity)
{
    /// <summary>The lower price that the rep gave, or null. UnitPrice is this one, unless the line costs no more without it.</summary>
    public PriceOverride? Override { get; init; }

    /// <summary>What one costs without the override: fixed on a submitted order, and today's on a draft.</summary>
    public decimal? ResolvedPrice { get; init; }

    /// <summary>The lowest price that the rep's discount allowance reaches now. It is ResolvedPrice without an allowance.</summary>
    public decimal? FloorPrice { get; init; }

    /// <summary>
    ///     Says that the override on a draft is below FloorPrice, because prices, the quantity or the allowance changed. The
    ///     rep must change or remove it before the draft can be submitted.
    /// </summary>
    public bool NeedsNewPrice { get; init; }

    /// <summary>Whether the rep gives it free of charge.</summary>
    public bool IsFree { get; init; }

    /// <summary>Whether it is what offers give free. It follows from the other lines, so the rep cannot change it.</summary>
    public bool IsReward { get; init; }

    /// <summary>
    ///     Whether an offer uses the line, as what was bought or as the reward. It then has no price below ResolvedPrice: an
    ///     Override on a draft has no effect meanwhile, and the rep cannot give one.
    /// </summary>
    public bool IsInOffer { get; init; }

    /// <summary>
    ///     The offers that use the line. It can be empty while IsInOffer is true, on a submitted order whose offers cannot
    ///     be told from its lines any more, for example because a product has left the range that earned one.
    /// </summary>
    public IReadOnlyList<LineOffer> Offers { get; init; } = [];

    /// <summary>
    ///     The most that a free line can have now. It is no more than the line has when the product is not being
    ///     discontinued any more, or when the rep's allowance for this month is used up. Null on a line that is paid for.
    /// </summary>
    public decimal? MostFree { get; init; }
}

/// <summary>One of the order's offers that uses a line, and how much of the line it uses.</summary>
internal sealed record LineOffer(int PromotionId, decimal Quantity);

/// <summary>
///     A promotion on an order. Quantity is how much of the reward the order gets, and Earned how much it could have: a
///     reward that is not free counts only as far as it is on the order. For a bundle and a mix and match, both are the
///     number of sets, and for a spend threshold both are 1. Discount is what that takes off the total, which is zero for a free reward. Terms is null when the rep may not see one of the products.
/// </summary>
internal sealed record DraftOrderOffer(
    int PromotionId, PromotionTerms? Terms, decimal Earned, decimal Quantity, decimal Discount)
{
    /// <summary>
    ///     What the customer saves with it: Discount, or what a free reward costs today. Null when the rep may not see the
    ///     reward.
    /// </summary>
    public decimal? Saving { get; init; }
}

/// <summary>How much more of a product an order needs. Product is null when any product that counts will do.</summary>
internal sealed record MissingProduct(NamedProduct? Product, decimal Quantity, UnitOfMeasure Unit, bool IsOnOrder);

/// <summary>What a rep needs to recognise a product and to find it on the order pad.</summary>
internal sealed record NamedProduct(Guid Id, string Sku, string Name);

/// <summary>
///     A promotion that an order gets, or gets more of, with a little more on it. Missing is what to add, and empty for a
///     spend threshold, which needs MoreSpend instead. Gains is how much more of the reward the order would earn, or how
///     many more sets it would have. Saving is what the customer would save more than now. InsteadOf is what the order's
///     spend threshold takes off now, which the new one would replace, or zero. IsRepeat says that the order has earned
///     the promotion already, and would do so once more.
/// </summary>
internal sealed record DraftOfferWithinReach(
    int PromotionId,
    PromotionTerms Terms,
    IReadOnlyList<MissingProduct> Missing,
    decimal MoreSpend,
    decimal Gains,
    decimal Saving,
    decimal InsteadOf,
    bool IsRepeat);

/// <summary>A lower price that a rep gave a customer for one line, and why.</summary>
internal sealed record PriceOverride(decimal Price, string Reason);

/// <summary>
///     A product that was marked low. Unit is what the count is in. WasRemoved says that the rep took it off this
///     order. ReplacementIds are the products on it that the rep ordered instead.
/// </summary>
internal sealed record LowProduct(
    RepProduct Product, decimal? Count, UnitOfMeasure Unit, bool WasRemoved, IReadOnlyList<Guid> ReplacementIds);

/// <summary>
///     The low products of one call, or of a call and its follow-ups together. CalledAt is when the call was made, in
///     the reps' local time.
/// </summary>
internal sealed record LowProducts(DateTimeOffset CalledAt, bool HasFollowUps, IReadOnlyList<LowProduct> Items);

/// <summary>
///     What a rep needs to build an order, or to change one that is pending. Id is null when the order has not been
///     started. CanEdit is false for a draft at a location that is no longer the rep's or is closed for good, which they can only
///     delete. One that a Master Location ordered can be edited by a rep of that one too.
///     Low comes from the call that the order was taken on, or else from the location's latest call with the calls
///     that it is linked to, and is null when there is none. CutOffAt is when a pending order is accepted, or the
///     next cut-off for one that is not submitted, in the reps' local time. SpecialistBrands are those that the rep is a
///     specialist for at the location.
/// </summary>
internal sealed record DraftOrder(
    int? Id,
    LocationOrderState State,
    bool CanEdit,
    LocationSummary Location,
    IReadOnlyList<DraftOrderLine> Lines,
    LowProducts? Low,
    DateTimeOffset CutOffAt,
    IReadOnlyList<RepBrand> SpecialistBrands)
{
    /// <summary>Whether the location is a prospect's, which accepting the order makes a customer's.</summary>
    public bool IsProspect { get; init; }

    /// <summary>Whether the rep flagged this order for Head Office attention.</summary>
    public bool IsFlagged { get; init; }

    /// <summary>Optional note written by the rep when flagging this order for Head Office.</summary>
    public string? FlagNote { get; init; }

    /// <summary>The Master Location that ordered it for this branch, or null when the location orders for itself.</summary>
    public OrderingMaster? OrderedBy { get; init; }

    /// <summary>How many % the rep may take off a price now. It is 0 when they cannot lower any.</summary>
    public decimal DiscountPercent { get; init; }

    /// <summary>How much the rep may give free of charge in a month. It is 0 when they cannot give any.</summary>
    public int FreePerMonth { get; init; }

    /// <summary>How much of <see cref="FreePerMonth" /> is left in this month, never below 0.</summary>
    public decimal FreeRemaining { get; init; }

    /// <summary>
    ///     The offers that the order earns now, or that were fixed when it was submitted or last changed after that.
    /// </summary>
    public IReadOnlyList<DraftOrderOffer> Offers { get; init; } = [];

    /// <summary>
    ///     The offers that the order is close to, those that save most first. There are none when the rep cannot change it.
    /// </summary>
    public IReadOnlyList<DraftOfferWithinReach> WithinReach { get; init; } = [];
}

/// <param name="CanOpen">Whether the rep may work there now, and so can go on to the orders for its other branches.</param>
internal sealed record OrderingMaster(int Id, string Name, string Town, bool CanOpen);

/// <summary>A line as the rep reviewed it, already checked by <see cref="DraftOrderEndpoints" />.</summary>
internal sealed record ReviewedLine(Guid ProductId, decimal Quantity, decimal UnitPrice);

/// <summary>How much of a product a location usually orders in a unit.</summary>
internal sealed record UsualQuantity(Guid ProductId, UnitOfMeasure Unit, decimal Quantity);

/// <summary>An offer that applied to the order when the rep reviewed it.</summary>
internal sealed record ReviewedOffer(int PromotionId, decimal Quantity, decimal Discount);

internal enum DraftOrderStatus
{
    Done,

    /// <summary>The rep has no such order at the location.</summary>
    NotFound,

    /// <summary>
    ///     The order is not in the state that the change is for, or it needs a location that is open and the
    ///     rep's, and this one is not now.
    /// </summary>
    Closed,

    /// <summary>
    ///     A product does not exist, or the rep may not see it now. Also when more is ordered of a product that is not
    ///     on sale now.
    /// </summary>
    ProductUnavailable,

    /// <summary>The order has as many products as it can hold.</summary>
    Full,

    /// <summary>The quantity does not follow the product's minimum and step.</summary>
    QuantityNotAllowed,

    /// <summary>The order's lines, prices or units are not the ones that the rep saw.</summary>
    Changed,

    /// <summary>A submitted order cannot be left without lines. The rep can cancel it instead.</summary>
    LastLine,

    /// <summary>The price that the rep entered is not below what the line costs without it.</summary>
    PriceNotLower,

    /// <summary>The price that the rep entered is lower than their discount allowance reaches.</summary>
    BelowFloor,

    /// <summary>An offer uses the line, and takes no other discount.</summary>
    InOffer,

    /// <summary>Only a product that is being discontinued can be given free of charge, and this one is not now.</summary>
    NotDiscontinuing,

    /// <summary>It is more than the rep may still give free of charge this month.</summary>
    OverFreeAllowance
}

internal readonly record struct SetLineRequest(
    int LocationId,
    OrderTaker Taker,
    int OrderId,
    OrderEntry Entry,
    LocationOrderState State = LocationOrderState.Draft,
    decimal? SeenPrice = null,
    Guid? Replaces = null);

internal readonly record struct PriceOverrideRequest(
    int LocationId,
    string RepId,
    int OrderId,
    Guid ProductId,
    decimal Price,
    string Reason,
    LocationOrderState State = LocationOrderState.Draft);

internal readonly record struct OrderFlagRequest(
    int LocationId,
    string RepId,
    int OrderId,
    bool IsFlagged,
    string? Note,
    LocationOrderState State = LocationOrderState.Draft);

internal readonly record struct DraftOrderResult(DraftOrderStatus Status, int? OrderId = null)
{
    /// <summary>
    ///     The offers that applied until the change took them away, as they were before it. Null when there are none. Only
    ///     a change to what the customer buys tells.
    /// </summary>
    public IReadOnlyList<DraftOrderOffer>? LostOffers { get; init; }
}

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
