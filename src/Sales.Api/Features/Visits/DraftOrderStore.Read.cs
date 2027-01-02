using Microsoft.EntityFrameworkCore;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Pricing;

namespace Sales.Api.Features.Visits;

/// <summary>A draft that a rep has not submitted, as their tablet names it.</summary>
/// <param name="At">When it was started, in the reps' local time.</param>
/// <param name="Products">How many products are on it.</param>
/// <param name="OrderedBy">The Master Location that ordered it for this branch, or null when the location did.</param>
/// <param name="CanContinue">Whether the rep can still change and submit it. Otherwise they can only delete it.</param>
internal sealed record WaitingDraft(
    int Id, int LocationId, string Location, string Customer, string Town, DateTimeOffset At, int Products, string? OrderedBy,
    bool CanContinue);

internal sealed partial class DraftOrderStore
{
    private sealed class CallStockSnapshot
    {
        public required DateTimeOffset CapturedAtUtc { get; init; }
        public required int OriginalId { get; init; }
        public required List<StockEntry> Stock { get; init; }
    }

    private sealed record CallLowStock(DateTimeOffset CalledAtUtc, bool HasFollowUps, StockEntry[] Items);

    private readonly record struct DescribedOffers(
        IReadOnlyList<DraftOrderOffer> Offers,
        IReadOnlyList<DraftOfferWithinReach> WithinReach,
        ILookup<Guid, LineOffer> LineOffers,
        LocationOrderLine[] RewardLines);

    /// <summary>Reads a rep's draft or pending order, or what a new order starts from when there is no order id.</summary>
    public async Task<(DraftOrderStatus Status, DraftOrder? Order)> ReadAsync(
        int locationId, OrderTaker taker, int? orderId, CancellationToken cancellationToken = default)
    {
        LocationOrder? order = null;
        if (orderId is { } id)
        {
            (DraftOrderStatus status, order) = await LoadOpenOrderAsync(locationId, taker, id, cancellationToken);
            if (status != DraftOrderStatus.Done)
                return (status, null);
        }

        bool isAssigned = taker.RepId is { } repId && await coverage.IsAssignedAsync(locationId, repId, cancellationToken);
        bool canDraft = order is null
            ? await CanDraftAsync(locationId, taker, cancellationToken)
            : await CanChangeDraftAsync(order.Id, taker, cancellationToken);
        return order is null && !canDraft
            ? (DraftOrderStatus.Closed, null)
            : (DraftOrderStatus.Done, await DescribeAsync(locationId, taker, order, isAssigned, canDraft, cancellationToken));
    }

    /// <summary>Lists every draft of a rep, wherever it is for, latest first.</summary>
    public async Task<IReadOnlyList<WaitingDraft>> ReadDraftsAsync(string repId, CancellationToken cancellationToken = default)
    {
        IQueryable<LocationOrder> draftable = db.LocationOrders.DraftableAt(coverage.AssignedTo(repId));
        List<WaitingDraft> drafts = await db.LocationOrders.AsNoTracking()
            .Where(order => order.RepId == repId && order.State == LocationOrderState.Draft)
            .OrderByDescending(order => order.CapturedAtUtc)
            .ThenByDescending(order => order.Id)
            .Select(order => new WaitingDraft(
                order.Id,
                order.LocationId,
                order.Location.Name,
                order.Location.Customer.Name,
                order.Location.Town.Name,
                order.CapturedAtUtc,
                order.Lines.Select(line => line.ProductId).Distinct().Count(),
                order.OrderedBy!.Name,
                draftable.Any(open => open.Id == order.Id)))
            .ToListAsync(cancellationToken);
        return drafts.ConvertAll(draft => draft with { At = BusinessCalendar.ToLocal(draft.At) });
    }

    private async Task<(DraftOrderStatus Status, LocationOrder? Order)> LoadOpenOrderAsync(
        int locationId, OrderTaker taker, int orderId, CancellationToken cancellationToken)
    {
        LocationOrder? order = await OrdersOf(taker).AsNoTracking()
            .Include(o => o.Lines).Include(o => o.RemovedLines).Include(o => o.Replacements)
            .Include(o => o.Offers).ThenInclude(offer => offer.Matches)
            .AsSplitQuery()
            .SingleOrDefaultAsync(o => o.Id == orderId && o.LocationId == locationId, cancellationToken);
        if (order is null)
            return (DraftOrderStatus.NotFound, null);
        return IsOpen(order) ? (DraftOrderStatus.Done, order) : (DraftOrderStatus.Closed, null);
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
        CallLowStock? lowStock = await ReadLowStockAsync(locationId, repId, order?.CallId, isAssigned, cancellationToken);
        LocationOrderLine[] lines = [.. (order?.Lines ?? []).OrderBy(line => line.IsFree).ThenBy(line => line.IsReward)];
        Guid[] productIds =
            [.. lines.Select(line => line.ProductId).Union((lowStock?.Items ?? []).Select(line => line.ProductId))];
        Dictionary<Guid, RepProduct> visible = branch is null
            ? (await products.ReadAtAsync(locationId, repId, productIds, cancellationToken)).ToDictionary(product => product.Id)
            : new Dictionary<Guid, RepProduct>(branch.Products);

        bool canEdit = CanEditOrder(order, state, taker, canDraft);
        DescribedOffers described = await EvaluateOrderOffersAsync(
            order, state, repId, canEdit, visible, branch, cancellationToken);
        lines = [.. lines, .. described.RewardLines];
        Dictionary<(Guid, UnitOfMeasure), decimal> usual = isAssigned
            ? await ReadUsualQuantitiesAsync(
                locationId, order?.Id, [.. lines.Where(IsPaid).Select(line => line.ProductId)], cancellationToken)
            : [];
        (Allowances allowances, decimal freeRemaining) = repId is null
            ? default
            : await ReadAllowancesAsync(repId, cancellationToken);
        OrderSite site = branch?.Site ?? await Sites([locationId]).SingleAsync(cancellationToken);
        OrderingMaster? orderedBy = await ReadOrderingMasterAsync(repId, order, cancellationToken);

        return new DraftOrder(
            order?.Id,
            state,
            canEdit,
            site.Location,
            [
                .. lines
                    .Select(line => DescribeLine(line, visible.GetValueOrDefault(line.ProductId), state,
                        described.LineOffers, usual, allowances.DiscountPercent, freeRemaining))
                    .OrderBy(line => line.Product?.Name, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(line => line.Product?.Sku, StringComparer.Ordinal)
            ],
            BuildLowProducts(lowStock, order, visible),
            BusinessCalendar.ToLocal(cutOff.NextAfter(order?.SubmittedAtUtc ?? timeProvider.GetUtcNow())),
            repId is null ? [] : await products.ReadSpecialistBrandsAsync(repId, locationId, cancellationToken))
        {
            IsProspect = site.IsProspect,
            IsFlagged = order?.IsFlagged ?? false,
            FlagNote = order?.FlagNote,
            OrderedBy = orderedBy,
            DiscountPercent = allowances.DiscountPercent,
            FreePerMonth = allowances.FreePerMonth,
            FreeRemaining = freeRemaining,
            Offers = described.Offers,
            WithinReach = described.WithinReach
        };
    }

    // An order taken without a call carries on from whatever the location's latest call found. A rep who
    // no longer has the location sees only their own calls there, and a buyer sees none.
    private async Task<CallLowStock?> ReadLowStockAsync(
        int locationId, string? repId, int? callId, bool isAssigned, CancellationToken cancellationToken)
    {
        if (repId is null)
            return null;

        CallStockSnapshot? call = await SelectCallStock(
                db.Calls.AsNoTracking()
                    .Where(c => callId != null
                        ? c.Id == callId
                        : c.LocationId == locationId && (isAssigned || c.RepId == repId))
                    .OrderByDescending(c => c.CapturedAtUtc)
                    .ThenByDescending(c => c.Id))
            .FirstOrDefaultAsync(cancellationToken);
        if (call is null)
            return null;

        // A follow-up only says what was added, so on its own it would hide what was low on the first call.
        List<CallStockSnapshot> lowCalls = callId is null
            ? await SelectCallStock(
                    db.Calls.AsNoTracking()
                        .Where(c => (c.Id == call.OriginalId || c.FollowUpOfId == call.OriginalId) &&
                            (isAssigned || c.RepId == repId))
                        .OrderBy(c => c.CapturedAtUtc)
                        .ThenBy(c => c.Id))
                .ToListAsync(cancellationToken)
            : [call];
        StockEntry[] items =
            [.. StockReadings.Combine(lowCalls.SelectMany(c => c.Stock)).Values.Where(line => line.IsLow)];
        return new CallLowStock(lowCalls[0].CapturedAtUtc, lowCalls.Count > 1, items);
    }

    private static IQueryable<CallStockSnapshot> SelectCallStock(IQueryable<Call> calls) =>
        calls.Select(c => new CallStockSnapshot
        {
            CapturedAtUtc = c.CapturedAtUtc,
            OriginalId = c.FollowUpOfId ?? c.Id,
            Stock = c.StockLines.Select(line => new StockEntry(line.ProductId, line.Count, line.IsLow, line.Unit)).ToList()
        });

    // A buyer can read a rep's or colleague's order, but must never receive offers
    // calculated with that person's catalogue permissions.
    private static bool CanEditOrder(LocationOrder? order, LocationOrderState state, OrderTaker taker, bool canDraft) =>
        canDraft || (state == LocationOrderState.Pending &&
            (taker.RepId is not null ? order!.RepId == taker.RepId : order!.CustomerContactId == taker.Buyer!.ContactId));

    private async Task<DescribedOffers> EvaluateOrderOffersAsync(
        LocationOrder? order,
        LocationOrderState state,
        string? repId,
        bool canEdit,
        Dictionary<Guid, RepProduct> visible,
        BuyerBranch? branch,
        CancellationToken cancellationToken)
    {
        OfferInput? input = order is null ? null : branch?.Input ?? await ReadOfferInputAsync(order, visible, cancellationToken);
        // Use the same allocation for earned offers, remaining quantities and qualifying spend.
        OrderOffers.Matches? matches = input is not null && (state == LocationOrderState.Draft || canEdit)
            ? OrderOffers.Share(input.Lines, input.Candidates)
            : null;
        IReadOnlyList<OrderOffer> earned = matches is not null && state == LocationOrderState.Draft
            ? input!.WithThreshold(matches.Offers)
            : [];
        IReadOnlyList<DraftOfferWithinReach> withinReach = matches is not null && canEdit
            ? await FindWithinReachAsync(order!, input!, matches, visible, branch, cancellationToken)
            : [];
        ILookup<Guid, LineOffer> lineOffers = BuildLineOffersLookup(order, input, state, earned);
        foreach (RepProduct reward in
                 earned.Select(offer => (offer.Candidate as BuyXGetYCandidate)?.Reward).OfType<RepProduct>())
            visible.TryAdd(reward.Id, reward);
        IReadOnlyList<DraftOrderOffer> offers = branch is not null
            ? DescribeOffers(earned, branch.Visible)
            : order is { Offers.Count: > 0 }
                ? await DescribeOffersAsync(order, repId, visible, cancellationToken)
                : await DescribeOffersAsync(earned, repId, cancellationToken);
        return new DescribedOffers(offers, withinReach, lineOffers, [.. RewardLinesOf(earned)]);
    }

    private static ILookup<Guid, LineOffer> BuildLineOffersLookup(
        LocationOrder? order, OfferInput? input, LocationOrderState state, IReadOnlyList<OrderOffer> earned) =>
        (input is null || state == LocationOrderState.Draft ? earned : FindFixedOffers(order!, input))
            .SelectMany(offer => offer.Used.Select(used => (used.ProductId, Offer: new LineOffer(offer.Promotion.Id, used.Quantity))))
            .ToLookup(used => used.ProductId, used => used.Offer);

    private async Task<OrderingMaster?> ReadOrderingMasterAsync(
        string? repId, LocationOrder? order, CancellationToken cancellationToken)
    {
        if (repId is null || order?.OrderedById is not { } masterId)
            return null;

        IQueryable<Location> assigned = coverage.AssignedTo(repId);
        return await db.Locations.AsNoTracking()
            .Where(l => l.Id == masterId)
            .Select(l => new OrderingMaster(l.Id, l.Name, l.Town.Name, assigned.Any(own => own.Id == l.Id)))
            .SingleAsync(cancellationToken);
    }

    private static LowProducts? BuildLowProducts(
        CallLowStock? lowStock, LocationOrder? order, IReadOnlyDictionary<Guid, RepProduct> visible)
    {
        if (lowStock is null)
            return null;

        ILookup<Guid, Guid> replacements = (order?.Replacements ?? []).ToLookup(r => r.ProductId, r => r.ReplacementId);
        HashSet<Guid> removed = [.. (order?.RemovedLines ?? []).Select(line => line.ProductId)];
        return new LowProducts(
            BusinessCalendar.ToLocal(lowStock.CalledAtUtc),
            lowStock.HasFollowUps,
            [
                .. lowStock.Items
                    .Where(line => visible.ContainsKey(line.ProductId))
                    .Select(line => new LowProduct(
                        visible[line.ProductId],
                        line.Count,
                        line.Unit,
                        removed.Contains(line.ProductId),
                        [.. replacements[line.ProductId]]))
                    .OrderBy(low => low.Product.Name, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(low => low.Product.Sku, StringComparer.Ordinal)
            ]);
    }

    private DraftOrderLine DescribeLine(
        LocationOrderLine line, RepProduct? product, LocationOrderState state, ILookup<Guid, LineOffer> lineOffers,
        IReadOnlyDictionary<(Guid, UnitOfMeasure), decimal> usual, decimal discountPercent, decimal freeRemaining)
    {
        bool isDraft = state == LocationOrderState.Draft;
        bool isPaid = IsPaid(line);
        bool isInOffer = isPaid && (line.IsInOffer || lineOffers.Contains(line.ProductId));
        (decimal? resolved, decimal? floor, decimal? unitPrice) =
            ResolveLinePrices(line, product, isPaid, isInOffer, discountPercent);
        return new DraftOrderLine(
            line.ProductId,
            ProjectLineProduct(line, product, isDraft),
            line.Quantity,
            line.Unit,
            unitPrice,
            FindUsualQuantity(line, isPaid, usual),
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
            MostFree = line.IsFree ? MostFreeFor(line, product, freeRemaining) : null
        };
    }

    private static RepProduct? ProjectLineProduct(LocationOrderLine line, RepProduct? product, bool isDraft) =>
        isDraft || product is null
            ? product
            : product with
            {
                Measure = MeasureOf(line, product),

                // What is left is in the product's unit now, which would be wrong beside a line in an older one.
                RunOutRemaining = product.RunOutRemaining > 0m && line.Unit != product.Measure.Unit
                    ? null
                    : product.RunOutRemaining
            };

    private static (decimal? Resolved, decimal? Floor, decimal? UnitPrice) ResolveLinePrices(
        LocationOrderLine line, RepProduct? product, bool isPaid, bool isInOffer, decimal discountPercent)
    {
        decimal? resolved = !isPaid
            ? 0m
            : line.PriceBeforeOverride ?? line.UnitPrice ?? product?.PriceAt(line.Quantity);
        decimal? floor = !isPaid || resolved is not { } price ? null
            : isInOffer ? price
            : DiscountAllowance.FloorFor(price, discountPercent);
        decimal? unitPrice = line.UnitPrice ?? (isInOffer ? resolved : LowerOf(line.OverridePrice, resolved));
        return (resolved, floor, unitPrice);
    }

    private static decimal? FindUsualQuantity(
        LocationOrderLine line, bool isPaid, IReadOnlyDictionary<(Guid, UnitOfMeasure), decimal> usual) =>
        isPaid && usual.TryGetValue((line.ProductId, line.Unit), out decimal quantity) && line.Quantity > 2 * quantity
            ? quantity
            : null;

    // What the line has counts as free for it to use again, provided that it comes out of this month.
    private decimal MostFreeFor(LocationOrderLine line, RepProduct? product, decimal freeRemaining) =>
        product?.Availability != ProductAvailability.Discontinuing
            ? line.Quantity
            : Math.Max(line.Quantity, freeRemaining + (line.GivenOn >= FirstOfMonth ? line.Quantity : 0m));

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
