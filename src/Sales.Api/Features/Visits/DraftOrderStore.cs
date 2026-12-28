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
internal sealed class DraftOrderStore(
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

    /// <summary>Reads a rep's draft or pending order, or what a new order starts from when there is no order id.</summary>
    public async Task<(DraftOrderStatus Status, DraftOrder? Order)> ReadAsync(
        int locationId, OrderTaker taker, int? orderId, CancellationToken cancellationToken = default)
    {
        string? repId = taker.RepId;
        LocationOrder? order = null;
        if (orderId is not null)
        {
            order = await OrdersOf(taker).AsNoTracking()
                .Include(o => o.Lines).Include(o => o.RemovedLines).Include(o => o.Replacements)
                .Include(o => o.Offers).ThenInclude(offer => offer.Matches)
                .AsSplitQuery()
                .SingleOrDefaultAsync(o => o.Id == orderId && o.LocationId == locationId, cancellationToken);
            if (order is null)
                return (DraftOrderStatus.NotFound, null);
            if (!IsOpen(order))
                return (DraftOrderStatus.Closed, null);
        }

        bool isAssigned = repId is not null && await coverage.IsAssignedAsync(locationId, repId, cancellationToken);
        bool canDraft = order is null
            ? await CanDraftAsync(locationId, taker, cancellationToken)
            : await CanChangeDraftAsync(order.Id, taker, cancellationToken);
        return order is null && !canDraft
            ? (DraftOrderStatus.Closed, null)
            : (DraftOrderStatus.Done, await DescribeAsync(locationId, taker, order, isAssigned, canDraft, cancellationToken));
    }

    /// <summary>
    ///     Reads an order for a buyer, whoever took it, also once it can't be changed any more. Returns null when it is a
    ///     draft or not for the location. The caller knows that the buyer may see it.
    /// </summary>
    public async Task<DraftOrder?> ReadPlacedAsync(
        int locationId, OrderTaker buyer, int orderId, CancellationToken cancellationToken = default)
    {
        LocationOrder? order = await db.LocationOrders.AsNoTracking()
            .Include(o => o.Lines).Include(o => o.Offers).ThenInclude(offer => offer.Matches)
            .AsSplitQuery()
            .SingleOrDefaultAsync(
                o => o.Id == orderId && o.LocationId == locationId && o.State != LocationOrderState.Draft, cancellationToken);
        return order is null
            ? null
            : await DescribeAsync(locationId, buyer, order, isAssigned: false, canDraft: false, cancellationToken);
    }

    internal sealed record OrderSite(int CustomerId, LocationSummary Location, bool IsProspect);

    internal sealed record BuyerBranch(OrderSite Site, IReadOnlyDictionary<Guid, RepProduct> Products);

    private IQueryable<OrderSite> Sites(int[] ids) => db.Locations.AsNoTracking()
        .Where(l => ids.Contains(l.Id))
        .Select(l => new OrderSite(l.CustomerId, new LocationSummary(
            l.Id,
            l.Name,
            new TownSummary(l.TownId, l.Town.Name, l.Town.County.Name, l.Town.County.Region.Name),
            l.PermanentClosures.Any(c => c.ReopenedAtUtc == null)), l.Customer.IsProspect));

    /// <summary>
    ///     Read each customer's prices once for this review or placement. The caller has checked the buyer's
    ///     locations. Promotions are still evaluated on the quantities at each branch.
    /// </summary>
    internal async Task<Dictionary<int, BuyerBranch>> ReadBranchesAsync(
        IEnumerable<LocationOrder> orders, CancellationToken cancellationToken)
    {
        var items = orders.ToDictionary(order => order.LocationId,
            order => order.Lines.Select(line => line.ProductId).Distinct().ToArray());
        var sites = await Sites([.. items.Keys]).ToListAsync(cancellationToken);
        Dictionary<int, BuyerBranch> branches = [];
        foreach (var group in sites.GroupBy(site => site.CustomerId))
        {
            Guid[] ids = [.. group.SelectMany(site => items[site.Location.Id]).Distinct()];
            var catalogue = (await products.ReadAtAsync(group.First().Location.Id, null, ids, cancellationToken))
                .ToDictionary(product => product.Id);
            foreach (OrderSite site in group)
            {
                var sold = items[site.Location.Id].Where(catalogue.ContainsKey).ToDictionary(id => id, id => catalogue[id]);
                branches.Add(site.Location.Id, new BuyerBranch(site, sold));
            }
        }

        return branches;
    }

    /// <summary>
    ///     Describes a draft that a buyer would have at a location, without saving it. The caller knows that they may order
    ///     there.
    /// </summary>
    public Task<DraftOrder> PreviewAsync(
        LocationOrder order, CustomerAccess buyer, BuyerBranch branch, CancellationToken cancellationToken = default) =>
        DescribeAsync(
            order.LocationId, OrderTaker.From(buyer), order, isAssigned: false, canDraft: true, cancellationToken, branch);

    /// <param name="order">Null for an order that is not started.</param>
    /// <param name="isAssigned">Whether the location is the rep's now.</param>
    /// <param name="canDraft">Whether the taker can change the order while it is a draft.</param>
    private async Task<DraftOrder> DescribeAsync(
        int locationId,
        OrderTaker taker,
        LocationOrder? order,
        bool isAssigned,
        bool canDraft,
        CancellationToken cancellationToken,
        BuyerBranch? branch = null)
    {
        string? repId = taker.RepId;
        LocationOrderState state = order?.State ?? LocationOrderState.Draft;

        // An order taken without a call carries on from whatever the location's latest call found. A rep who
        // no longer has the location sees only their own calls there, and a buyer sees none.
        int? callId = order?.CallId;
        var call = repId is null ? null : await db.Calls.AsNoTracking()
            .Where(c => callId != null
                ? c.Id == callId
                : c.LocationId == locationId && (isAssigned || c.RepId == repId))
            .OrderByDescending(c => c.CapturedAtUtc)
            .ThenByDescending(c => c.Id)
            .Select(c => new
            {
                c.CapturedAtUtc,
                OriginalId = c.FollowUpOfId ?? c.Id,
                Stock = c.StockLines.Select(line => new StockEntry(line.ProductId, line.Count, line.IsLow, line.Unit))
                    .ToList()
            })
            .FirstOrDefaultAsync(cancellationToken);

        // A follow-up only says what was added, so on its own it would hide what was low on the first call.
        var lowCalls = call is null ? [] : new[] { call }.ToList();
        if (callId is null && call is not null)
            lowCalls = await db.Calls.AsNoTracking()
                .Where(c => (c.Id == call.OriginalId || c.FollowUpOfId == call.OriginalId) &&
                    (isAssigned || c.RepId == repId))
                .OrderBy(c => c.CapturedAtUtc)
                .ThenBy(c => c.Id)
                .Select(c => new
                {
                    c.CapturedAtUtc,
                    OriginalId = c.FollowUpOfId ?? c.Id,
                    Stock = c.StockLines.Select(line => new StockEntry(line.ProductId, line.Count, line.IsLow, line.Unit))
                        .ToList()
                })
                .ToListAsync(cancellationToken);
        StockEntry[] lowStock =
            [.. StockReadings.Combine(lowCalls.SelectMany(c => c.Stock)).Values.Where(line => line.IsLow)];
        LocationOrderLine[] lines = [.. (order?.Lines ?? []).OrderBy(line => line.IsFree).ThenBy(line => line.IsReward)];
        Guid[] productIds = [.. lines.Select(line => line.ProductId).Union(lowStock.Select(line => line.ProductId))];
        Dictionary<Guid, RepProduct> visible = branch is null
            ? (await products.ReadAtAsync(locationId, repId, productIds, cancellationToken)).ToDictionary(product => product.Id)
            : new Dictionary<Guid, RepProduct>(branch.Products);
        // A buyer can read a rep's or colleague's order, but must never receive offers
        // calculated with that person's catalogue permissions.
        bool canEdit = canDraft || (state == LocationOrderState.Pending &&
            (repId is not null ? order!.RepId == repId : order!.CustomerContactId == taker.Buyer!.ContactId));
        OfferInput? input = order is null ? null : await ReadOfferInputAsync(order, visible, cancellationToken);
        // Use the same allocation for earned offers, remaining quantities and qualifying spend.
        OrderOffers.Matches? matches = input is not null && (state == LocationOrderState.Draft || canEdit)
            ? OrderOffers.Share(input.Lines, input.Candidates)
            : null;
        IReadOnlyList<OrderOffer> earned = matches is not null && state == LocationOrderState.Draft
            ? input!.WithThreshold(matches.Offers)
            : [];
        IReadOnlyList<DraftOfferWithinReach> withinReach = matches is not null && canEdit
            ? await FindWithinReachAsync(order!, input!, matches, visible, cancellationToken)
            : [];
        ILookup<Guid, LineOffer> lineOffers = (input is null || state == LocationOrderState.Draft ? earned : FindFixedOffers(order!, input))
            .SelectMany(offer => offer.Used.Select(used => (used.ProductId, Offer: new LineOffer(offer.Promotion.Id, used.Quantity))))
            .ToLookup(used => used.ProductId, used => used.Offer);
        lines = [.. lines, .. RewardLinesOf(earned)];
        foreach (RepProduct reward in
                 earned.Select(offer => (offer.Candidate as BuyXGetYCandidate)?.Reward).OfType<RepProduct>())
            visible.TryAdd(reward.Id, reward);
        IReadOnlyList<DraftOrderOffer> offers = order is { Offers.Count: > 0 }
            ? await DescribeOffersAsync(order, repId, visible, cancellationToken)
            : await DescribeOffersAsync(earned, repId, cancellationToken);
        Dictionary<(Guid, UnitOfMeasure), decimal> usual = isAssigned
            ? await ReadUsualQuantitiesAsync(
                locationId, order?.Id, [.. lines.Where(IsPaid).Select(line => line.ProductId)], cancellationToken)
            : [];
        ILookup<Guid, Guid> replacements = (order?.Replacements ?? []).ToLookup(r => r.ProductId, r => r.ReplacementId);
        HashSet<Guid> removed = [.. (order?.RemovedLines ?? []).Select(line => line.ProductId)];

        (Allowances allowances, decimal freeRemaining) = repId is null
            ? default
            : await ReadAllowancesAsync(repId, cancellationToken);
        decimal discountPercent = allowances.DiscountPercent;

        OrderSite site = branch?.Site ?? await Sites([locationId]).SingleAsync(cancellationToken);
        OrderingMaster? orderedBy = null;
        if (repId is not null && order?.OrderedById is { } masterId)
        {
            IQueryable<Location> assigned = coverage.AssignedTo(repId);
            orderedBy = await db.Locations.AsNoTracking()
                .Where(l => l.Id == masterId)
                .Select(l => new OrderingMaster(l.Id, l.Name, l.Town.Name, assigned.Any(own => own.Id == l.Id)))
                .SingleAsync(cancellationToken);
        }

        return new DraftOrder(
            order?.Id,
            state,
            canEdit,
            site.Location,
            [
                .. lines
                    .Select(line => Describe(line, visible.GetValueOrDefault(line.ProductId)))
                    .OrderBy(line => line.Product?.Name, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(line => line.Product?.Sku, StringComparer.Ordinal)
            ],
            lowCalls.Count == 0
                ? null
                : new LowProducts(
                    BusinessCalendar.ToLocal(lowCalls[0].CapturedAtUtc),
                    lowCalls.Count > 1,
                    [
                        .. lowStock
                            .Where(line => visible.ContainsKey(line.ProductId))
                            .Select(line => new LowProduct(
                                visible[line.ProductId],
                                line.Count,
                                line.Unit,
                                removed.Contains(line.ProductId),
                                [.. replacements[line.ProductId]]))
                            .OrderBy(low => low.Product.Name, StringComparer.OrdinalIgnoreCase)
                            .ThenBy(low => low.Product.Sku, StringComparer.Ordinal)
                    ]),
            BusinessCalendar.ToLocal(cutOff.NextAfter(order?.SubmittedAtUtc ?? timeProvider.GetUtcNow())),
            repId is null ? [] : await products.ReadSpecialistBrandsAsync(repId, locationId, cancellationToken))
        {
            IsProspect = site.IsProspect,
            IsFlagged = order?.IsFlagged ?? false,
            FlagNote = order?.FlagNote,
            OrderedBy = orderedBy,
            DiscountPercent = discountPercent,
            FreePerMonth = allowances.FreePerMonth,
            FreeRemaining = freeRemaining,
            Offers = offers,
            WithinReach = withinReach
        };

        DraftOrderLine Describe(LocationOrderLine line, RepProduct? product)
        {
            bool isDraft = state == LocationOrderState.Draft;
            bool isPaid = IsPaid(line), isInOffer = isPaid && (line.IsInOffer || lineOffers.Contains(line.ProductId));
            decimal? resolved = !isPaid
                ? 0m
                : line.PriceBeforeOverride ?? line.UnitPrice ?? product?.PriceAt(line.Quantity);
            decimal? floor = !isPaid || resolved is not { } price ? null
                : isInOffer ? price
                : DiscountAllowance.FloorFor(price, discountPercent);
            return new DraftOrderLine(
                line.ProductId,
                isDraft || product is null
                    ? product
                    : product with
                    {
                        Measure = MeasureOf(line, product),

                        // What is left is in the product's unit now, which would be wrong beside a line in an older one.
                        RunOutRemaining = product.RunOutRemaining > 0m && line.Unit != product.Measure.Unit
                            ? null
                            : product.RunOutRemaining
                    },
                line.Quantity,
                line.Unit,
                line.UnitPrice ?? (isInOffer ? resolved : LowerOf(line.OverridePrice, resolved)),
                isPaid && usual.TryGetValue((line.ProductId, line.Unit), out decimal quantity) && line.Quantity > 2 * quantity
                    ? quantity
                    : null,
                isDraft && product is not null && !IsSoldLike(line, product))
            {
                Override = line.OverridePrice is { } overridden
                    ? new PriceOverride(overridden, line.OverrideReason!)
                    : null,
                ResolvedPrice = resolved,
                FloorPrice = floor,
                NeedsNewPrice = isDraft && !isInOffer && line.Unit == product?.Measure.Unit && line.OverridePrice < floor,
                IsFree = line.IsFree,
                IsReward = line.IsReward,
                IsInOffer = isInOffer,
                Offers = isInOffer ? [.. lineOffers[line.ProductId]] : [],
                MostFree = line.IsFree ? MostFreeOf(line, product) : null
            };
        }

        // What the line has counts as free for it to use again, provided that it comes out of this month.
        decimal MostFreeOf(LocationOrderLine line, RepProduct? product) =>
            product?.Availability != ProductAvailability.Discontinuing
                ? line.Quantity
                : Math.Max(line.Quantity, freeRemaining + (line.GivenOn >= FirstOfMonth ? line.Quantity : 0m));
    }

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
        if (await FindStartedAsync() is { } started)
            return await SetLineAsync(
                locationId, taker, started, line, replaces: replaces, cancellationToken: cancellationToken);
        if (!await CanDraftAsync(locationId, taker, cancellationToken))
            return new DraftOrderResult(DraftOrderStatus.Closed);
        RepProduct? product = await FindVisibleAsync(locationId, taker.RepId, line.ProductId, cancellationToken);
        if (product is not { IsOrderable: true })
            return new DraftOrderResult(DraftOrderStatus.ProductUnavailable);
        if (CheckQuantity(line, product.Measure) is { } refusal)
            return new DraftOrderResult(refusal);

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

        // Two copies of one request can arrive together. The index lets one in, and the other finds it.
        int? other = null;
        bool added = await db.TryInsertAsync(
            order, async () => (other = await FindStartedAsync()) is not null, cancellationToken);
        return added
            ? new DraftOrderResult(DraftOrderStatus.Done, order.Id)
            : await SetLineAsync(
                locationId, taker, other!.Value, line, replaces: replaces, cancellationToken: cancellationToken);

        // A buyer has one order in progress for each location, whichever page or device they continue it on.
        Task<int?> FindStartedAsync() => taker.Buyer is { } buyer
            ? FindBuyerDraftAsync(locationId, buyer.ContactId, cancellationToken)
            : FindStartedOrderAsync(taker.RepId!, submissionId, cancellationToken);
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
        DraftOrderStatus status = await AddMissingAsync(order);
        if (status != DraftOrderStatus.Done)
            return new DraftOrderResult(status);

        // Another page can start the order at the same time. The index lets one in, and the other adds to it.
        int? other = null;
        bool added = await db.TryInsertAsync(
            order,
            async () => (other = await FindBuyerDraftAsync(locationId, buyer.ContactId, cancellationToken)) is not null,
            cancellationToken);
        return added ? new DraftOrderResult(DraftOrderStatus.Done, order.Id) : await AddToAsync(other!.Value);

        Task<DraftOrderResult> AddToAsync(int orderId) =>
            ChangeAsync(locationId, taker, orderId, LocationOrderState.Draft, (draft, _) => AddMissingAsync(draft), cancellationToken);

        async Task<DraftOrderStatus> AddMissingAsync(LocationOrder draft)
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
    }

    /// <summary>Finds the order that a buyer has not placed yet for a location. There is one at most.</summary>
    public Task<int?> FindBuyerDraftAsync(int locationId, int contactId, CancellationToken cancellationToken = default) =>
        db.LocationOrders
            .Where(o => o.CustomerContactId == contactId && o.LocationId == locationId && o.State == LocationOrderState.Draft)
            .Select(o => (int?)o.Id)
            .SingleOrDefaultAsync(cancellationToken);

    /// <summary>
    ///     Starts an order without a call, with a product that the rep gives free of charge. Starting it again with the
    ///     same submission id changes that line on the first one instead.
    /// </summary>
    public async Task<DraftOrderResult> StartFreeAsync(
        int locationId,
        string repId,
        Guid submissionId,
        OrderEntry entry,
        CancellationToken cancellationToken = default)
    {
        for (int attempt = 1; ; attempt++)
        {
            db.ChangeTracker.Clear();
            if (await FindStartedOrderAsync(repId, submissionId, cancellationToken) is { } started)
                return await SetFreeLineAsync(
                    locationId, repId, started, entry, cancellationToken: cancellationToken);
            if (!await CanDraftAsync(locationId, repId, cancellationToken))
                return new DraftOrderResult(DraftOrderStatus.Closed);

            var order = new LocationOrder
            {
                LocationId = locationId,
                RepId = repId,
                State = LocationOrderState.Draft,
                CapturedAtUtc = timeProvider.GetUtcNow(),
                SubmissionId = submissionId
            };
            DraftOrderStatus status = await GiveAsync(order, entry, cancellationToken);

            // A copy of this request can have started the order since, and used up the allowance with it.
            if (status == DraftOrderStatus.OverFreeAllowance && attempt < MaxAttempts &&
                await FindStartedOrderAsync(repId, submissionId, cancellationToken) is not null)
                continue;
            if (status != DraftOrderStatus.Done)
                return new DraftOrderResult(status);

            db.Add(order);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                return new DraftOrderResult(DraftOrderStatus.Done, order.Id);
            }
            catch (DbUpdateException) when (attempt < MaxAttempts)
            {
                // Another order of the rep's took from the allowance first, or it was a copy of this request.
            }
        }
    }

    /// <summary>
    ///     Gives a product free of charge on an order, or changes how much. That applies at once, without approval, as a
    ///     line beside the one that the customer pays for, if there is one. Only a product that is being discontinued can
    ///     be given, within what the rep may give in a month. What is there can always go down.
    /// </summary>
    /// <param name="state">The state that the rep saw the order in, draft or pending.</param>
    public Task<DraftOrderResult> SetFreeLineAsync(
        int locationId,
        string repId,
        int orderId,
        OrderEntry entry,
        LocationOrderState state = LocationOrderState.Draft,
        CancellationToken cancellationToken = default) =>
        ChangeAsync(
            locationId, repId, orderId, state, (order, _) => GiveAsync(order, entry, cancellationToken), cancellationToken);

    /// <summary>
    ///     Takes back what the rep gives of a product free of charge, which they can give again at once. Doing it again
    ///     changes nothing. A submitted order keeps its last line.
    /// </summary>
    /// <param name="state">The state that the rep saw the order in, draft or pending.</param>
    public Task<DraftOrderResult> RemoveFreeLineAsync(
        int locationId,
        string repId,
        int orderId,
        Guid productId,
        LocationOrderState state = LocationOrderState.Draft,
        CancellationToken cancellationToken = default) =>
        ChangeAsync(locationId, repId, orderId, state, (order, _) =>
        {
            if (FindLine(order, productId, isFree: true) is { } line)
            {
                if (state == LocationOrderState.Pending && CountLines(order) == 1)
                    return Task.FromResult(DraftOrderStatus.LastLine);
                order.Lines.Remove(line);
            }

            return Task.FromResult(DraftOrderStatus.Done);
        }, cancellationToken);

    /// <summary>
    ///     Puts a product on an order, or changes how much of it is ordered. On a submitted order, a product that is
    ///     there already keeps its price and its unit whatever the new quantity is, and a new one gets today's. Its offers
    ///     follow the new quantities, as after every change to a submitted order. A product that can no longer be ordered
    ///     keeps the line that it has, which can only go down.
    /// </summary>
    /// <param name="state">The state that the rep saw the order in, draft or pending.</param>
    /// <param name="seenPrice">The price that the rep saw for the quantity. A submitted order takes a new product only at that price.</param>
    /// <param name="replaces">
    ///     The product that the rep orders this one instead of, if any. It need not be linked to this one still, because
    ///     the rep has chosen already.
    /// </param>
    public Task<DraftOrderResult> SetLineAsync(
        int locationId,
        OrderTaker taker,
        int orderId,
        OrderEntry entry,
        LocationOrderState state = LocationOrderState.Draft,
        decimal? seenPrice = null,
        Guid? replaces = null,
        CancellationToken cancellationToken = default) =>
        ChangeAsync(locationId, taker, orderId, state, async (order, product) =>
        {
            if (product is null)
                return DraftOrderStatus.ProductUnavailable;

            bool isSubmitted = state == LocationOrderState.Pending;
            LocationOrderLine? line = FindLine(order, entry.ProductId);
            if (!product.IsOrderable &&
                (line is null || entry.Unit != line.Unit || entry.Quantity > line.Quantity))
                return DraftOrderStatus.ProductUnavailable;

            ProductMeasure measure = isSubmitted && line is not null ? MeasureOf(line, product) : product.Measure;
            if (CheckQuantity(entry, measure) is { } refusal)
                return refusal;

            if (line is not null)
            {
                // A price for another unit says nothing about this one.
                if (line.Unit != entry.Unit)
                    ClearOverride(line);
                (line.Quantity, line.Unit) = (entry.Quantity, entry.Unit);
            }
            else if (CountLines(order) >= CallLimits.MaxOrderLines)
                return DraftOrderStatus.Full;
            else if (isSubmitted &&
                     (seenPrice != product.PriceAt(entry.Quantity) || HasOtherUnit(order, entry)))
                return DraftOrderStatus.Changed;
            else
                order.Lines.Add(new LocationOrderLine
                {
                    ProductId = entry.ProductId,
                    Quantity = entry.Quantity,
                    Unit = entry.Unit,
                    UnitPrice = isSubmitted ? product.PriceAt(entry.Quantity) : null
                });

            if (order.RemovedLines.SingleOrDefault(removed => removed.ProductId == entry.ProductId) is { } earlier)
                order.RemovedLines.Remove(earlier);
            if (order.Replacements.All(r => (r.ProductId, r.ReplacementId) != (replaces, entry.ProductId)) &&
                await FindReplacedAsync(taker.RepId, entry.ProductId, replaces, cancellationToken) is { } replaced)
                order.Replacements.Add(replaced);
            return DraftOrderStatus.Done;
        }, cancellationToken, changedProductId: entry.ProductId);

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
        ChangeAsync(locationId, taker, orderId, state, (order, _) =>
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
        }, cancellationToken, changedProductId: productId);

    /// <summary>
    ///     Gives a line a lower price than it has, for one of its unit, within the rep's discount allowance. It applies at
    ///     once, and replaces an earlier one. A submitted line goes down from its fixed price. A line that an offer uses
    ///     takes no other discount.
    /// </summary>
    /// <param name="price">Already checked with <see cref="CatalogLimits.IsPrice" />.</param>
    /// <param name="state">The state that the rep saw the order in, draft or pending.</param>
    public Task<DraftOrderResult> OverridePriceAsync(
        int locationId,
        string repId,
        int orderId,
        Guid productId,
        decimal price,
        string reason,
        LocationOrderState state = LocationOrderState.Draft,
        CancellationToken cancellationToken = default) =>
        ChangeAsync(locationId, repId, orderId, state, async (order, _) =>
        {
            if (FindLine(order, productId) is not { } line)
                return DraftOrderStatus.Changed;
            if (await FindVisibleAsync(locationId, repId, productId, cancellationToken) is not { } product)
                return DraftOrderStatus.ProductUnavailable;
            if (state == LocationOrderState.Draft && line.Unit != product.Measure.Unit)
                return DraftOrderStatus.Changed;

            if (state == LocationOrderState.Pending ? line.IsInOffer : await IsInOfferAsync(order, line, cancellationToken))
                return DraftOrderStatus.InOffer;

            decimal resolved = line.PriceBeforeOverride ?? line.UnitPrice ?? product.PriceAt(line.Quantity);
            if (price >= resolved)
                return DraftOrderStatus.PriceNotLower;
            if (price < DiscountAllowance.FloorFor(resolved, await ReadDiscountPercentAsync(repId, cancellationToken)))
                return DraftOrderStatus.BelowFloor;

            (line.OverridePrice, line.OverrideReason) = (price, reason);
            if (state == LocationOrderState.Pending)
                (line.UnitPrice, line.PriceBeforeOverride) = (price, resolved);
            return DraftOrderStatus.Done;
        }, cancellationToken);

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
        ChangeAsync(locationId, repId, orderId, state, (order, _) =>
        {
            if (FindLine(order, productId) is { } line)
            {
                line.UnitPrice = line.PriceBeforeOverride ?? line.UnitPrice;
                ClearOverride(line);
            }

            return Task.FromResult(DraftOrderStatus.Done);
        }, cancellationToken);

    /// <summary>
    ///     Submits a draft and fixes its prices, units and offers, provided that it still is what the rep reviewed. A product
    ///     that has become unavailable since a rep added it goes through, because it was on sale then. A buyer must take it
    ///     off first. Submitting the same order again succeeds without changing it.
    /// </summary>
    /// <param name="reviewed">The lines, without the free rewards of offers.</param>
    /// <param name="reviewedOffers">The offers that applied, or null when there were none.</param>
    public Task<DraftOrderResult> SubmitAsync(
        int locationId,
        OrderTaker taker,
        int orderId,
        IReadOnlyCollection<ReviewedLine> reviewed,
        IReadOnlyCollection<ReviewedOffer>? reviewedOffers = null,
        CancellationToken cancellationToken = default) =>
        ChangeAsync(locationId, taker, orderId, LocationOrderState.Draft, (order, _) => FixAsync(
            order,
            taker,
            (lines, offers) => reviewed.ToHashSet().SetEquals(lines) && (reviewedOffers ?? []).ToHashSet().SetEquals(offers),
            cancellationToken), cancellationToken, order => order.State != LocationOrderState.Cancelled && reviewed.ToHashSet().SetEquals(order.Lines
            .Where(line => line is { UnitPrice: not null, IsReward: false })
            .Select(line => new ReviewedLine(line.ProductId, line.Quantity, line.UnitPrice!.Value))));

    /// <summary>
    ///     Submits a draft without saving it: fixes its prices, units and offers and makes it pending. Unless it is Done,
    ///     the order must not be saved.
    /// </summary>
    /// <param name="isReviewed">
    ///     Tells whether these lines, without the free rewards of offers, and these offers are what the taker reviewed.
    /// </param>
    public async Task<DraftOrderStatus> FixAsync(
        LocationOrder order,
        OrderTaker taker,
        Func<IReadOnlyList<ReviewedLine>, IReadOnlyList<ReviewedOffer>, bool> isReviewed,
        CancellationToken cancellationToken = default)
    {
        Guid[] productIds = [.. order.Lines.Select(line => line.ProductId).Distinct()];
        Dictionary<Guid, RepProduct> sold =
            (await products.ReadAtAsync(order.LocationId, taker.RepId, productIds, cancellationToken))
            .ToDictionary(product => product.Id);
        return await FixPricedAsync(order, taker, sold, isReviewed, cancellationToken);
    }

    internal async Task<DraftOrderStatus> FixPricedAsync(
        LocationOrder order,
        OrderTaker taker,
        IReadOnlyDictionary<Guid, RepProduct> sold,
        Func<IReadOnlyList<ReviewedLine>, IReadOnlyList<ReviewedOffer>, bool> isReviewed,
        CancellationToken cancellationToken)
    {
        if (order.Lines.Any(line => !sold.ContainsKey(line.ProductId)))
            return DraftOrderStatus.ProductUnavailable;

        // A buyer has agreed nothing with a rep yet, so there is no reason to let them buy what is off sale.
        if (taker.Buyer is not null && sold.Values.Any(product => !product.IsOrderable))
            return DraftOrderStatus.ProductUnavailable;

        DraftOrderStatus status = Fix(
            order,
            sold,
            await FindOffersAsync(order, sold, cancellationToken),
            await ReadDiscountPercentAsync(taker.RepId, cancellationToken),
            isReviewed,
            timeProvider.GetUtcNow());

        // A buyer can leave products in an order for weeks, and buys them only by placing it.
        if (status == DraftOrderStatus.Done && taker.Buyer is not null)
            order.CapturedAtUtc = order.SubmittedAtUtc!.Value;
        return status;
    }

    /// <summary>Does what <see cref="FixAsync" /> says with what the order's prices depend on, which is read already.</summary>
    /// <param name="sold">Every product on the order, at the customer's prices.</param>
    /// <param name="found">The offers that the order earns, also those that wait for their reward.</param>
    internal static DraftOrderStatus Fix(
        LocationOrder order,
        IReadOnlyDictionary<Guid, RepProduct> sold,
        IReadOnlyList<OrderOffer> found,
        decimal discountPercent,
        Func<IReadOnlyList<ReviewedLine>, IReadOnlyList<ReviewedOffer>, bool> isReviewed,
        DateTimeOffset now)
    {
        if (order.Lines.Any(line => !IsSoldLike(line, sold[line.ProductId])))
            return DraftOrderStatus.Changed;

        IReadOnlyList<OrderOffer> offers = [.. found.Where(offer => offer.Applies)];

        // An offer takes no other discount, so a lower price from the rep ends here.
        HashSet<Guid> inOffer = [.. offers.SelectMany(offer => offer.ProductIds)];
        foreach (LocationOrderLine line in order.Lines.Where(line => IsPaid(line) && inOffer.Contains(line.ProductId)))
            ClearOverride(line);

        if (order.Lines.Any(line => line.OverridePrice < DiscountAllowance.FloorFor(Resolve(line), discountPercent)))
            return DraftOrderStatus.Changed;
        if (!isReviewed(
                [
                    .. order.Lines.Select(line => new ReviewedLine(
                        line.ProductId, line.Quantity, LowerOf(line.OverridePrice, Resolve(line))!.Value))
                ],
                [.. offers.Select(offer => new ReviewedOffer(offer.Promotion.Id, offer.Quantity, offer.Discount))]))
            return DraftOrderStatus.Changed;

        foreach (LocationOrderLine line in order.Lines)
        {
            decimal price = Resolve(line);
            if (line.OverridePrice < price)
                (line.UnitPrice, line.PriceBeforeOverride) = (line.OverridePrice, price);
            else
            {
                line.UnitPrice = price;
                ClearOverride(line);
            }
        }

        FixOffers(order, offers);
        order.State = LocationOrderState.Pending;
        order.SubmittedAtUtc = now;
        return DraftOrderStatus.Done;

        decimal Resolve(LocationOrderLine line) => line.IsFree ? 0m : sold[line.ProductId].PriceAt(line.Quantity);
    }

    /// <summary>Cancels a submitted order that is not accepted yet. Cancelling it again changes nothing.</summary>
    public Task<DraftOrderResult> CancelAsync(
        int locationId, OrderTaker taker, int orderId, CancellationToken cancellationToken = default) =>
        ChangeAsync(locationId, taker, orderId, LocationOrderState.Pending, (order, _) =>
        {
            order.State = LocationOrderState.Cancelled;
            return Task.FromResult(DraftOrderStatus.Done);
        }, cancellationToken, order => order.State == LocationOrderState.Cancelled);

    /// <summary>
    ///     Flags or unflags a draft or pending order for Head Office attention. An optional note is trimmed and kept only
    ///     while the order is flagged.
    /// </summary>
    public Task<DraftOrderResult> SetFlagAsync(
        int locationId,
        string repId,
        int orderId,
        bool isFlagged,
        string? note,
        LocationOrderState state = LocationOrderState.Draft,
        CancellationToken cancellationToken = default) =>
        ChangeAsync(locationId, repId, orderId, state, (order, _) =>
        {
            string? cleaned = isFlagged && !string.IsNullOrWhiteSpace(note) ? note.Trim() : null;
            order.IsFlagged = isFlagged;
            order.FlagNote = cleaned;
            return Task.FromResult(DraftOrderStatus.Done);
        }, cancellationToken, recalculateOffers: false);

    /// <summary>
    ///     Deletes a draft for good. The rep can do this after the location is assigned to someone else, because
    ///     nobody else can see the draft.
    /// </summary>
    public Task<DraftOrderResult> DeleteAsync(
        int locationId, string repId, int orderId, CancellationToken cancellationToken = default) =>
        ChangeAsync(locationId, repId, orderId, LocationOrderState.Draft, (order, _) =>
        {
            db.LocationOrders.Remove(order);
            return Task.FromResult(DraftOrderStatus.Done);
        }, cancellationToken, needsLocation: false);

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

    /// <summary>
    ///     Applies a change to an order of the rep's, and saves it unless the change refuses. It starts again from
    ///     what is stored when another request changes the order first, such as the one that accepts it.
    /// </summary>
    /// <param name="state">The state that the order must be in, draft or pending.</param>
    /// <param name="isDoneAlready">Tells whether an order in another state is what the change would make.</param>
    /// <param name="needsLocation">Whether the rep must be able to change the draft, as <see cref="CanChangeDraftAsync" /> says.</param>
    /// <param name="changedProductId">
    ///     The product that the customer buys more or less of with the change. The result then says which offers that lost.
    /// </param>
    private async Task<DraftOrderResult> ChangeAsync(
        int locationId,
        OrderTaker taker,
        int orderId,
        LocationOrderState state,
        Func<LocationOrder, RepProduct?, Task<DraftOrderStatus>> changeAsync,
        CancellationToken cancellationToken,
        Func<LocationOrder, bool>? isDoneAlready = null,
        bool needsLocation = true,
        Guid? changedProductId = null,
        bool recalculateOffers = true)
    {
        for (int attempt = 1; ; attempt++)
        {
            db.ChangeTracker.Clear();
            LocationOrder? order = await OrdersOf(taker)
                .Include(o => o.Lines).Include(o => o.RemovedLines).Include(o => o.Replacements)
                .Include(o => o.Offers).ThenInclude(offer => offer.Matches)
                .AsSplitQuery()
                .SingleOrDefaultAsync(o => o.Id == orderId && o.LocationId == locationId, cancellationToken);
            if (order is null)
                return new DraftOrderResult(DraftOrderStatus.NotFound);
            if (order.State != state || !IsOpen(order))
                return isDoneAlready?.Invoke(order) == true
                    ? new DraftOrderResult(DraftOrderStatus.Done, orderId)
                    : new DraftOrderResult(DraftOrderStatus.Closed);
            if (needsLocation && state == LocationOrderState.Draft &&
                !await CanChangeDraftAsync(orderId, taker, cancellationToken))
                return new DraftOrderResult(DraftOrderStatus.Closed);

            Dictionary<Guid, RepProduct> sold = [];
            IReadOnlyList<OrderOffer> before = [];
            if (changedProductId is { } changed)
            {
                sold = (await products.ReadAtAsync(
                        locationId, taker.RepId, [.. order.Lines.Select(line => line.ProductId).Append(changed).Distinct()], cancellationToken))
                    .ToDictionary(product => product.Id);
                if (order.Lines.Any(IsPaid))
                    before = [.. (await FindOffersAsync(order, sold, cancellationToken)).Where(offer => offer.Applies)];
            }

            RepProduct? product = changedProductId is { } id ? sold.GetValueOrDefault(id) : null;
            DraftOrderStatus status = await changeAsync(order, product);
            if (status != DraftOrderStatus.Done)
            {
                // The order and its lines are read one after the other. Another request can have changed them in between,
                // and what was refused is then not the order as it is.
                int? revision = await db.LocationOrders.Where(o => o.Id == orderId)
                    .Select(o => (int?)o.Revision).SingleOrDefaultAsync(cancellationToken);
                if (revision != order.Revision && attempt < MaxAttempts)
                    continue;
                return new DraftOrderResult(status);
            }

            // A repeated request changes nothing, and must not get in the way of others.
            if (!db.ChangeTracker.HasChanges())
                return new DraftOrderResult(DraftOrderStatus.Done, orderId);

            bool isPending = recalculateOffers && state == LocationOrderState.Pending && order.State == state;
            IReadOnlyList<OrderOffer> after = isPending || before.Count > 0
                ? await FindOffersAsync(order, sold, cancellationToken)
                : [];
            if (isPending)
                FixOffers(order, after);
            OrderOffer[] lost = recalculateOffers ? FindLost(before, after, isPending) : [];
            order.Revision++;
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                return new DraftOrderResult(DraftOrderStatus.Done, orderId)
                {
                    LostOffers = lost.Length == 0
                        ? null
                        : await DescribeOffersAsync(lost, taker.RepId, cancellationToken)
                };
            }
            catch (DbUpdateException) when (attempt < MaxAttempts)
            {
                // The revision moved on, or another request has just added the same line.
            }
        }
    }

    /// <summary>
    ///     Finds the offers that a change took away. There are none when the customer saves as much as before, because a
    ///     better offer then took their place.
    /// </summary>
    /// <param name="isPending">
    ///     Whether the order is submitted. A draft still has an offer whose reward the rep only has to put back.
    /// </param>
    private static OrderOffer[] FindLost(
        IReadOnlyList<OrderOffer> before, IReadOnlyList<OrderOffer> after, bool isPending) =>
        after.Sum(offer => offer.Worth) >= before.Sum(offer => offer.Worth)
            ? []
            :
            [
                .. before.Where(offer => !after.Any(kept =>
                    kept.Promotion.Id == offer.Promotion.Id && (kept.Applies || !isPending)))
            ];

    /// <summary>
    ///     Gives a product free of charge on an order that is being changed, or changes how much. Giving more takes the
    ///     whole line out of this month's allowance, and giving less leaves it in the month that it was given in.
    /// </summary>
    private async Task<DraftOrderStatus> GiveAsync(
        LocationOrder order, OrderEntry entry, CancellationToken cancellationToken)
    {
        if (await FindVisibleAsync(order.LocationId, order.RepId, entry.ProductId, cancellationToken) is not { } product)
            return DraftOrderStatus.ProductUnavailable;

        bool isSubmitted = order.State == LocationOrderState.Pending;
        LocationOrderLine? line = FindLine(order, entry.ProductId, isFree: true);
        bool givesMore = line is null || entry.Unit != line.Unit || entry.Quantity > line.Quantity;
        if (givesMore && product.Availability != ProductAvailability.Discontinuing)
            return DraftOrderStatus.NotDiscontinuing;

        ProductMeasure measure = isSubmitted && line is not null ? MeasureOf(line, product) : product.Measure;
        if (CheckQuantity(entry, measure) is { } refusal)
            return refusal;
        if (line is null && CountLines(order) >= CallLimits.MaxOrderLines)
            return DraftOrderStatus.Full;
        if (line is null && isSubmitted && HasOtherUnit(order, entry))
            return DraftOrderStatus.Changed;

        DateOnly? givenOn = line?.GivenOn;
        if (givesMore)
        {
            // Loading the rep before adding up makes saving fail when another order takes from the allowance meanwhile.
            Rep rep = await db.Reps.SingleAsync(r => r.Id == order.RepId, cancellationToken);
            decimal onOthers = await FreeThisMonth(order.RepId!)
                .Where(l => l.OrderId != order.Id || l.ProductId != entry.ProductId)
                .SumAsync(l => l.Quantity, cancellationToken);
            if (entry.Quantity > rep.FreePerMonth - onOthers)
                return DraftOrderStatus.OverFreeAllowance;
            rep.FreeRevision++;
            givenOn = Today;
        }

        if (line is not null)
            (line.Quantity, line.Unit, line.GivenOn) = (entry.Quantity, entry.Unit, givenOn);
        else
            order.Lines.Add(new LocationOrderLine
            {
                ProductId = entry.ProductId,
                IsFree = true,
                GivenOn = givenOn,
                Quantity = entry.Quantity,
                Unit = entry.Unit,
                UnitPrice = isSubmitted ? 0m : null
            });
        return DraftOrderStatus.Done;
    }

    /// <summary>
    ///     Works out the offers that an order earns now. A draft follows the promotions that count today for its customer. A submitted order also
    ///     keeps those that it has already, whatever happened to them since, and its lines count at their fixed prices.
    /// </summary>
    /// <param name="sold">The products on a draft that the rep may see. A submitted order does not need them.</param>
    private async Task<IReadOnlyList<OrderOffer>> FindOffersAsync(
        LocationOrder order, IReadOnlyDictionary<Guid, RepProduct> sold, CancellationToken cancellationToken) =>
        (await ReadOfferInputAsync(order, sold, cancellationToken)).FindOffers();

    /// <summary>
    ///     Finds the offers that a submitted order has, with what they use of its lines, which is not stored for every kind.
    ///     One that would not come out as it was fixed is left out.
    /// </summary>
    private static IEnumerable<OrderOffer> FindFixedOffers(LocationOrder order, OfferInput input)
    {
        Dictionary<int, LocationOrderOffer> stored = order.Offers.ToDictionary(offer => offer.PromotionId);
        return OrderOffers.Find(input.Lines, input.Candidates.Where(candidate => stored.ContainsKey(candidate.Promotion.Id)))
            .Where(offer => stored[offer.Promotion.Id] is var kept &&
                (kept.Quantity, kept.Discount) == (offer.Quantity, offer.Discount));
    }

    /// <summary>Reads what an order's offers depend on, as <see cref="FindOffersAsync" /> describes it.</summary>
    private async Task<OfferInput> ReadOfferInputAsync(
        LocationOrder order, IReadOnlyDictionary<Guid, RepProduct> sold, CancellationToken cancellationToken)
    {
        // The price that each line has before the rep lowers it. A draft has none for a product that is hidden or is sold
        // by another unit now.
        PricedLine[] priced =
        [
            .. order.Lines.Where(IsPaid)
                .Select(line => (Line: line, Price: line.PriceBeforeOverride ?? line.UnitPrice ??
                    (sold.GetValueOrDefault(line.ProductId) is { } product && product.Measure.Unit == line.Unit
                        ? product.PriceAt(line.Quantity)
                        : null)))
                .Where(line => line.Price is not null)
                .Select(line => new PricedLine(
                    line.Line.ProductId,
                    line.Line.Quantity,
                    line.Line.Unit,
                    line.Price!.Value,
                    line.Line.OverridePrice,
                    IsAgreed: line.Line.PriceBeforeOverride is not null))
        ];
        OfferLine[] lines = OfferInput.LinesFor(priced);
        return new OfferInput(
            priced,
            lines,
            await ReadCandidatesAsync(order, lines, cancellationToken),
            priced.Length == 0 ? [] : await ReadThresholdsAsync(order, cancellationToken));
    }

    private Task<List<SpendThresholdPromotion>> ReadThresholdsAsync(
        LocationOrder order, CancellationToken cancellationToken)
    {
        int[] keptIds = [.. order.Offers.Select(offer => offer.PromotionId)];
        IQueryable<int> live = db.LiveFor(order.LocationId, Today).Select(p => p.Id);
        return db.Promotions.AsNoTracking().OfType<SpendThresholdPromotion>()
            .Where(p => keptIds.Contains(p.Id) || live.Contains(p.Id))
            .ToListAsync(cancellationToken);
    }

    /// <summary>
    ///     Finds the offers that an order is close to. Every product that it asks for is one that the rep can order now.
    /// </summary>
    /// <param name="sold">The products on the order that the rep may see.</param>
    private async Task<IReadOnlyList<DraftOfferWithinReach>> FindWithinReachAsync(
        LocationOrder order, OfferInput input, OrderOffers.Matches matches,
        IReadOnlyDictionary<Guid, RepProduct> sold, CancellationToken cancellationToken)
    {
        bool isPending = order.State == LocationOrderState.Pending;
        Dictionary<Guid, RepProduct> known = new(sold);

        // Only a bundle can need a product that is not on the order.
        Guid[] unread =
        [
            .. input.Candidates.OfType<BundleCandidate>().SelectMany(bundle => bundle.Terms.NamedProductIds)
                .Except(known.Keys)
        ];
        if (unread.Length > 0)
        {
            foreach (RepProduct product in await products.ReadAtAsync(order.LocationId, order.RepId, unread, cancellationToken))
                known[product.Id] = product;
        }

        List<DraftOfferWithinReach> found = [];
        IReadOnlyList<OfferWithinReach> close = OrderOffers.FindWithinReach(input.Lines, input.Candidates, Raise, matches);
        HashSet<Guid> visible = await ReadVisibleAsync(
            order.RepId,
            close.Select(offer => offer.Candidate.Promotion).OfType<MixAndMatchPromotion>().SelectMany(mix => mix.NamedProductIds),
            cancellationToken);
        foreach (OfferWithinReach offer in close)
            found.Add(new DraftOfferWithinReach(
                offer.Candidate.Promotion.Id,
                PromotionTerms.Of(offer.Candidate.Promotion, visible.Contains),
                [
                    .. offer.Missing.Select(missing => new MissingProduct(
                        missing.ProductId is { } id ? new NamedProduct(id, known[id].Sku, known[id].Name) : null,
                        missing.Quantity,
                        missing.Unit,
                        missing.ProductId is not { } product || FindLine(order, product) is not null))
                ],
                0m,
                offer.Gains,
                offer.Saving,
                0m,
                offer.IsRepeat));
        if (input.FindSpendWithinReach(matches.Offers) is { } spend)
            found.Add(new DraftOfferWithinReach(
                spend.Promotion.Id,
                PromotionTerms.Of(spend.Promotion),
                [],
                spend.MoreSpend,
                1m,
                spend.Promotion.OrderDiscount - spend.InsteadOf,
                spend.InsteadOf,
                false));
        return [.. found.OrderByDescending(offer => offer.Saving).Take(MaxWithinReach)];

        // The line that a product would have if the rep ordered at least this much of it. Null when they cannot, or when
        // the line would not count, because its price is one that the rep agreed on a submitted order.
        OfferLine? Raise(Guid productId, decimal atLeast)
        {
            if (known.GetValueOrDefault(productId) is not { IsOrderable: true } product)
                return null;
            LocationOrderLine? line = FindLine(order, productId);
            if (line is null
                    ? CountLines(order) >= CallLimits.MaxOrderLines ||
                      (isPending && HasOtherUnit(order, new OrderEntry(productId, atLeast, product.Measure.Unit)))
                    : input.Lines.All(counted => counted.ProductId != productId))
                return null;

            ProductMeasure measure = isPending && line is not null ? MeasureOf(line, product) : product.Measure;
            decimal quantity = measure.AtLeast(atLeast);

            // What a submitted order has already is not part of what is left.
            decimal taken = isPending && line is not null ? quantity - line.Quantity : quantity;
            return quantity > CallLimits.MaxOrderQuantity || taken > product.RunOutRemaining
                ? null
                : new OfferLine(productId, quantity, measure.Unit, line?.UnitPrice ?? product.PriceAt(quantity));
        }
    }

    /// <summary>Reads the promotions that the order's lines can count towards.</summary>
    private async Task<IReadOnlyList<OfferCandidate>> ReadCandidatesAsync(
        LocationOrder order, OfferLine[] lines, CancellationToken cancellationToken)
    {
        if (lines.Length == 0)
            return [];

        Guid[] productIds = [.. lines.Select(line => line.ProductId)];
        int[] keptIds = [.. order.Offers.Select(offer => offer.PromotionId)];
        IQueryable<int> live = db.LiveFor(order.LocationId, Today).Select(p => p.Id);
        var promotions = await db.Promotions.AsNoTracking().WithNames()
            .Where(p => (keptIds.Contains(p.Id) || (live.Contains(p.Id) &&
                 (((BuyXGetYPromotion)p).TriggerRange == null || !((BuyXGetYPromotion)p).TriggerRange!.IsArchived) &&
                 (((MixAndMatchPromotion)p).Range == null || !((MixAndMatchPromotion)p).Range!.IsArchived))) &&
                (productIds.Contains(((BuyXGetYPromotion)p).TriggerProductId!.Value) ||
                 db.RangeProducts.Any(link => link.RangeId == ((BuyXGetYPromotion)p).TriggerRangeId &&
                     productIds.Contains(link.ProductId)) ||
                 (p is BundlePromotion && ((BundlePromotion)p).Items.Any(item => productIds.Contains(item.ProductId))) ||

                 // Which products a category has beneath it takes the whole tree, so that is worked out below.
                 (p is MixAndMatchPromotion && (keptIds.Contains(p.Id) || ((MixAndMatchPromotion)p).CategoryId != null ||
                     ((MixAndMatchPromotion)p).Products.Any(product => productIds.Contains(product.ProductId)) ||
                     db.RangeProducts.Any(link => link.RangeId == ((MixAndMatchPromotion)p).RangeId &&
                         productIds.Contains(link.ProductId))))))
            .ToListAsync(cancellationToken);
        if (promotions.Count == 0)
            return [];

        BuyXGetYPromotion[] rewarding = [.. promotions.OfType<BuyXGetYPromotion>()];
        MixAndMatchPromotion[] mixes = [.. promotions.OfType<MixAndMatchPromotion>()];
        int?[] rangeIds =
        [
            .. rewarding.Select(p => p.TriggerRangeId).Concat(mixes.Select(p => p.RangeId)).Where(id => id is not null).Distinct()
        ];
        ILookup<int, Guid> inRanges = rangeIds.Length == 0
            ? Array.Empty<(int, Guid)>().ToLookup(link => link.Item1, link => link.Item2)
            : (await db.RangeProducts.AsNoTracking()
                .Where(link => rangeIds.Contains(link.RangeId) && productIds.Contains(link.ProductId))
                .ToListAsync(cancellationToken))
            .ToLookup(link => link.RangeId, link => link.ProductId);
        ILookup<int, Guid> inCategories = mixes.Any(mix => mix.CategoryId is not null)
            ? await ReadCategoriesAboveAsync(productIds, cancellationToken)
            : Array.Empty<(int, Guid)>().ToLookup(link => link.Item1, link => link.Item2);
        Dictionary<Guid, RepProduct> rewards = rewarding.Length == 0 ? [] :
            (await products.ReadAtAsync(order.LocationId, order.RepId,
                [.. rewarding.Select(p => p.RewardProductId).Distinct()], cancellationToken))
                .ToDictionary(product => product.Id);
        return
        [
            .. rewarding.Select(Describe).OfType<BuyXGetYCandidate>(),
            .. promotions.OfType<BundlePromotion>().Select(bundle => new BundleCandidate(bundle)),
            .. mixes.Select(mix => new MixAndMatchCandidate(mix, ProductsOf(mix)))
        ];

        // What an order has matched already still counts after it has left the range or the category.
        HashSet<Guid> ProductsOf(MixAndMatchPromotion mix) =>
        [
            .. mix.RangeId is { } range ? inRanges[range] : mix.CategoryId is { } category ? inCategories[category] : mix.NamedProductIds,
            .. order.Offers.Where(offer => offer.PromotionId == mix.Id)
                .SelectMany(offer => offer.Matches).Select(match => match.ProductId)
        ];

        // A new offer needs a reward that the rep can order. One that the order has already keeps its reward, which can
        // only go down once the product is off sale.
        BuyXGetYCandidate? Describe(BuyXGetYPromotion promotion)
        {
            RepProduct? reward = rewards.GetValueOrDefault(promotion.RewardProductId);
            bool isOnSale = reward is { IsOrderable: true } && reward.Measure.Unit == promotion.RewardUnit;
            LocationOrderOffer? kept = order.Offers.SingleOrDefault(offer => offer.PromotionId == promotion.Id);
            if (!isOnSale && kept is null)
                return null;

            // A submitted order keeps one unit for a product, so that it can be despatched as a whole.
            if (promotion.IsFree && kept is null && order.State == LocationOrderState.Pending &&
                order.Lines.Any(line => line.ProductId == promotion.RewardProductId && line.Unit != promotion.RewardUnit))
                return null;

            return new BuyXGetYCandidate(
                promotion,
                promotion.TriggerProductId is { } bought ? new HashSet<Guid> { bought } : inRanges[promotion.TriggerRangeId!.Value].ToHashSet(),
                reward,
                isOnSale ? CallLimits.MaxOrderQuantity : kept!.Quantity);
        }
    }

    /// <summary>Finds the products that are in or beneath each category, among those given.</summary>
    private async Task<ILookup<int, Guid>> ReadCategoriesAboveAsync(
        Guid[] productIds, CancellationToken cancellationToken)
    {
        Dictionary<int, int?> parents = await db.Categories.AsNoTracking()
            .ToDictionaryAsync(category => category.Id, category => category.ParentId, cancellationToken);
        var items = await db.CatalogItems.AsNoTracking()
            .Where(item => productIds.Contains(item.Id))
            .Select(item => new { item.Id, item.CategoryId })
            .ToListAsync(cancellationToken);
        return items
            .SelectMany(item => Above(item.CategoryId).Select(categoryId => (categoryId, item.Id)))
            .ToLookup(link => link.categoryId, link => link.Id);

        IEnumerable<int> Above(int? categoryId)
        {
            for (int? next = categoryId; next is { } id; next = parents.GetValueOrDefault(id))
                yield return id;
        }
    }

    private async Task<bool> IsInOfferAsync(
        LocationOrder order, LocationOrderLine line, CancellationToken cancellationToken)
    {
        Guid[] productIds = [.. order.Lines.Select(l => l.ProductId).Distinct()];
        Dictionary<Guid, RepProduct> sold = (await products.ReadAtAsync(
            order.LocationId, order.RepId, productIds, cancellationToken)).ToDictionary(product => product.Id);
        return (await FindOffersAsync(order, sold, cancellationToken))
            .Any(offer => offer.ProductIds.Contains(line.ProductId));
    }

    /// <summary>Stores the offers that apply on an order that is submitted, with their free rewards as lines.</summary>
    private static void FixOffers(LocationOrder order, IReadOnlyList<OrderOffer> offers)
    {
        OrderOffer[] applied = [.. offers.Where(offer => offer.Applies)];
        foreach (LocationOrderOffer gone in order.Offers
                     .Where(stored => applied.All(offer => offer.Promotion.Id != stored.PromotionId)).ToArray())
            order.Offers.Remove(gone);
        foreach (OrderOffer offer in applied)
        {
            LocationOrderOffer? stored = order.Offers.SingleOrDefault(o => o.PromotionId == offer.Promotion.Id);
            if (stored is not null)
                (stored.Quantity, stored.Discount) = (offer.Quantity, offer.Discount);
            else
                order.Offers.Add(stored = new LocationOrderOffer
                {
                    PromotionId = offer.Promotion.Id, Quantity = offer.Quantity, Discount = offer.Discount
                });
            FixMatches(stored, offer.Matched);
        }

        LocationOrderLine[] rewards = [.. RewardLinesOf(applied)];
        foreach (LocationOrderLine gone in order.Lines
                     .Where(line => line.IsReward && rewards.All(reward => reward.ProductId != line.ProductId)).ToArray())
            order.Lines.Remove(gone);
        foreach (LocationOrderLine reward in rewards)
        {
            if (order.Lines.SingleOrDefault(line => line.IsReward && line.ProductId == reward.ProductId) is { } line)
                line.Quantity = reward.Quantity;
            else
                order.Lines.Add(reward);
        }

        HashSet<Guid> inOffer = [.. applied.SelectMany(offer => offer.ProductIds)];
        foreach (LocationOrderLine line in order.Lines.Where(IsPaid))
            line.IsInOffer = inOffer.Contains(line.ProductId);
    }

    private static void FixMatches(LocationOrderOffer stored, IReadOnlyList<MatchedLine> matched)
    {
        foreach (OfferMatch gone in stored.Matches
                     .Where(match => matched.All(line => line.ProductId != match.ProductId)).ToArray())
            stored.Matches.Remove(gone);
        foreach (MatchedLine line in matched)
        {
            if (stored.Matches.SingleOrDefault(match => match.ProductId == line.ProductId) is { } match)
                match.Quantity = line.Quantity;
            else
                stored.Matches.Add(new OfferMatch { ProductId = line.ProductId, Quantity = line.Quantity });
        }
    }

    /// <summary>What offers give free, with one line for each product however many offers give it.</summary>
    private static IEnumerable<LocationOrderLine> RewardLinesOf(IEnumerable<OrderOffer> offers) =>
        FreeReward.Of(offers).Select(reward => new LocationOrderLine
        {
            ProductId = reward.ProductId,
            IsReward = true,
            Quantity = reward.Quantity,
            Unit = reward.Unit,
            UnitPrice = 0m
        });

    /// <summary>
    ///     Describes offers that were just worked out. The rep may see every product that those on a draft use. A submitted
    ///     order can have one that they may not.
    /// </summary>
    private async Task<IReadOnlyList<DraftOrderOffer>> DescribeOffersAsync(
        IReadOnlyList<OrderOffer> earned, string? repId, CancellationToken cancellationToken)
    {
        HashSet<Guid> visible = await ReadVisibleAsync(
            repId, earned.SelectMany(offer => offer.Promotion.NamedProductIds.Concat(offer.ProductIds)), cancellationToken);
        return
        [
            .. earned.Select(offer => new DraftOrderOffer(
                offer.Promotion.Id,

                // Only a mix and match also names products that it can do without.
                (offer.Promotion is MixAndMatchPromotion ? offer.ProductIds : offer.Promotion.NamedProductIds).All(visible.Contains)
                    ? PromotionTerms.Of(offer.Promotion, visible.Contains)
                    : null,
                offer.Earned,
                offer.Quantity,
                offer.Discount)
            {
                Saving = offer.Worth
            })
        ];
    }

    /// <summary>Finds the products that the rep may see, among those given.</summary>
    private async Task<HashSet<Guid>> ReadVisibleAsync(
        string? repId, IEnumerable<Guid> productIds, CancellationToken cancellationToken)
    {
        Guid[] ids = [.. productIds.Distinct()];
        return ids.Length == 0
            ? []
            : await products.VisibleTo(repId).Where(item => ids.Contains(item.Id)).Select(item => item.Id)
                .ToHashSetAsync(cancellationToken);
    }

    /// <summary>Describes the offers that a submitted order has.</summary>
    /// <param name="sold">The products on the order that the rep may see.</param>
    private async Task<IReadOnlyList<DraftOrderOffer>> DescribeOffersAsync(
        LocationOrder order,
        string? repId,
        IReadOnlyDictionary<Guid, RepProduct> sold,
        CancellationToken cancellationToken)
    {
        List<LocationOrderOffer> offers = await SavedOffer.ReadAsync(db, order.Id, cancellationToken);
        HashSet<Guid> visible = await ReadVisibleAsync(repId, SavedOffer.ProductsOf(offers), cancellationToken);
        return offers.ConvertAll(offer => new DraftOrderOffer(
            offer.PromotionId,
            SavedOffer.From(offer, visible.Contains).Terms,
            offer.Quantity,
            offer.Quantity,
            offer.Discount)
        {
            Saving = offer.Promotion is not BuyXGetYPromotion { IsFree: true } free ? offer.Discount
                : sold.GetValueOrDefault(free.RewardProductId) is { } reward && reward.Measure.Unit == free.RewardUnit
                    ? Quantities.Cost(offer.Quantity, reward.PriceAt(offer.Quantity))
                    : null
        });
    }

    private DateOnly Today => new BusinessCalendar(timeProvider).Today;

    private DateOnly FirstOfMonth => new(Today.Year, Today.Month, 1);

    /// <summary>Reads what a rep may take off and give, and how much of the latter is left in this month.</summary>
    public async Task<(Allowances Allowances, decimal FreeRemaining)> ReadAllowancesAsync(
        string repId, CancellationToken cancellationToken = default)
    {
        Allowances allowances = await db.Reps.Where(rep => rep.Id == repId)
            .Select(rep => new Allowances(rep.DiscountPercent, rep.FreePerMonth))
            .SingleOrDefaultAsync(cancellationToken);
        decimal given = await FreeThisMonth(repId).SumAsync(line => line.Quantity, cancellationToken);
        return (allowances, Math.Max(0m, allowances.FreePerMonth - given));
    }

    /// <summary>Whether a rep gave more this month than they may. Only an order from a tablet can cause that.</summary>
    public async Task<bool> IsOverFreeAllowanceAsync(string repId, CancellationToken cancellationToken = default) =>
        await FreeThisMonth(repId).SumAsync(line => line.Quantity, cancellationToken) >
        await db.Reps.Where(rep => rep.Id == repId).Select(rep => rep.FreePerMonth).SingleAsync(cancellationToken);

    /// <summary>
    ///     What a rep gave free of charge this month, on drafts too. It is worked out each time, so whatever leaves an
    ///     order, or is on one that is cancelled, can be given again at once.
    /// </summary>
    private IQueryable<LocationOrderLine> FreeThisMonth(string repId)
    {
        DateOnly from = FirstOfMonth;
        return db.LocationOrderLines.Where(line => line.IsFree && line.GivenOn >= from &&
            db.LocationOrders.Any(order => order.Id == line.OrderId && order.RepId == repId &&
                order.State != LocationOrderState.Cancelled && order.State != LocationOrderState.Rejected));
    }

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

    /// <summary>
    ///     Works out how much of each product the location usually orders in each unit: the middle quantity on its latest
    ///     other submitted orders, whoever took them. One order is not a habit, so a product needs at least two.
    ///     A cancelled order was not wanted, so it says nothing.
    /// </summary>
    private async Task<Dictionary<(Guid, UnitOfMeasure), decimal>> ReadUsualQuantitiesAsync(
        int locationId, int? orderId, Guid[] productIds, CancellationToken cancellationToken)
    {
        if (productIds.Length == 0)
            return [];

        var ordered = await db.LocationOrders.AsNoTracking()
            .Where(order => order.LocationId == locationId && order.Id != orderId &&
                order.State != LocationOrderState.Draft &&
                order.State != LocationOrderState.Cancelled &&
                order.State != LocationOrderState.Rejected)
            .OrderByDescending(order => order.CapturedAtUtc)
            .ThenByDescending(order => order.Id)
            .Take(UsualOrders)
            .SelectMany(order => order.Lines)
            .Where(line => !line.IsFree && !line.IsReward && productIds.Contains(line.ProductId))
            .Select(line => new { line.ProductId, line.Unit, line.Quantity })
            .ToListAsync(cancellationToken);
        return ordered.GroupBy(line => (line.ProductId, line.Unit), line => line.Quantity)
            .Where(quantities => quantities.Count() > 1)
            .ToDictionary(quantities => quantities.Key, quantities => FindMiddle(quantities, quantities.Key.Unit));
    }

    /// <summary>Lists what each of many locations usually orders of every product, as the overload for one order does.</summary>
    public async Task<ILookup<int, UsualQuantity>> ReadUsualQuantitiesAsync(
        int[] locationIds, CancellationToken cancellationToken = default)
    {
        IQueryable<int> latest = db.Locations.Where(l => locationIds.Contains(l.Id))
            .SelectMany(l => db.LocationOrders
                .Where(order => order.LocationId == l.Id &&
                    order.State != LocationOrderState.Draft &&
                    order.State != LocationOrderState.Cancelled &&
                    order.State != LocationOrderState.Rejected)
                .OrderByDescending(order => order.CapturedAtUtc)
                .ThenByDescending(order => order.Id)
                .Take(UsualOrders)
                .Select(order => order.Id));
        var ordered = await db.LocationOrders.Where(order => latest.Contains(order.Id))
            .SelectMany(
                order => order.Lines.Where(line => !line.IsFree && !line.IsReward),
                (order, line) => new { order.LocationId, line.ProductId, line.Unit, line.Quantity })
            .ToListAsync(cancellationToken);
        return ordered.GroupBy(line => (line.LocationId, line.ProductId, line.Unit), line => line.Quantity)
            .Where(quantities => quantities.Count() > 1)
            .ToLookup(quantities => quantities.Key.LocationId, quantities => new UsualQuantity(
                quantities.Key.ProductId, quantities.Key.Unit, FindMiddle(quantities, quantities.Key.Unit)));
    }

    private static decimal FindMiddle(IEnumerable<decimal> quantities, UnitOfMeasure unit)
    {
        decimal[] sorted = [.. quantities.Order()];
        return decimal.Round(
            (sorted[(sorted.Length - 1) / 2] + sorted[sorted.Length / 2]) / 2m,
            unit == UnitOfMeasure.Each ? 0 : Quantities.MaxDecimals,
            MidpointRounding.AwayFromZero);
    }
}
