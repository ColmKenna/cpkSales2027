using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Pricing;
using Sales.Api.Features.SelfService;

namespace Sales.Api.Features.Visits;

internal sealed partial class DraftOrderStore
{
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
                    .Select(line => DescribeLine(line, visible.GetValueOrDefault(line.ProductId), state,
                        lineOffers, usual, discountPercent, freeRemaining))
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
    }

    private DraftOrderLine DescribeLine(
        LocationOrderLine line, RepProduct? product, LocationOrderState state, ILookup<Guid, LineOffer> lineOffers,
        IReadOnlyDictionary<(Guid, UnitOfMeasure), decimal> usual, decimal discountPercent, decimal freeRemaining)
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


        // What the line has counts as free for it to use again, provided that it comes out of this month.
        decimal MostFreeOf(LocationOrderLine line, RepProduct? product) =>
            product?.Availability != ProductAvailability.Discontinuing
                ? line.Quantity
                : Math.Max(line.Quantity, freeRemaining + (line.GivenOn >= FirstOfMonth ? line.Quantity : 0m));
    }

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
