using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Pricing;
using Sales.Api.Features.Prospecting;

namespace Sales.Api.Features.Visits;

/// <summary>Outcome of releasing a held order for immediate acceptance.</summary>
internal enum ReleaseOrderStatus
{
    Accepted,
    CancelledAllUnavailable,
    NotFound,
    Changed
}

/// <summary>
///     Accepts the pending orders whose cut-off has passed, which releases them to the warehouse. It first takes off the
///     lines whose product Head Office has taken off sale since. Products that are temporarily unavailable, and those in
///     run-out with nothing left, stay on: the first come back, and these orders took the last of the others. An offer
///     stays when what earned it cannot be supplied, unless its reward is all that is left. What is left of a bundle or a
///     mix and match keeps its share of what that saved, and so does an order that no longer reaches its spend threshold.
///     A prospect whose order is accepted becomes a customer.
/// </summary>
internal sealed class OrderAcceptanceStore(OrderingDbContext db, OrderCutOff cutOff, TimeProvider timeProvider)
{
    /// <summary>
    ///     Returns how many orders it accepted. Several servers can run it at once, and a rep's change that is being saved
    ///     meanwhile either comes first or is refused by the higher revision.
    /// </summary>
    public async Task<int> AcceptDueAsync(CancellationToken cancellationToken = default)
    {
        DateTimeOffset due = cutOff.LatestUtc;
        DateTimeOffset now = timeProvider.GetUtcNow();
        IQueryable<LocationOrder> dueOrders = db.LocationOrders
            .Where(order => order.State == LocationOrderState.Pending && order.SubmittedAtUtc < due);
        IQueryable<CatalogItem> kept = db.KeptItems();

        IQueryable<TerritoryAssignment> current =
            db.TerritoryAssignments.AsNoTracking().Where(assignment => assignment.EndedAtUtc == null);

        // Most orders lose nothing, so one statement accepts those and stamps the Location's Primary Rep.
        int accepted = await dueOrders
            .Where(order => order.Lines.All(line => kept.Any(item => item.Id == line.ProductId)))
            .ExecuteUpdateAsync(
                order => order
                    .SetProperty(o => o.State, LocationOrderState.Accepted)
                    .SetProperty(o => o.AcceptedAtUtc, now)
                    .SetProperty(o => o.AttributedRepId, o => db.Locations
                        .Where(l => l.Id == o.LocationId)
                        .Select(l =>
                            current.Where(a => a.LocationId == l.Id).Select(a => a.RepId).FirstOrDefault() ??
                            current.Where(a => a.TownId == l.TownId).Select(a => a.RepId).FirstOrDefault() ??
                            current.Where(a => a.CountyId == l.Town.CountyId).Select(a => a.RepId).FirstOrDefault() ??
                            current.Where(a => a.RegionId == l.Town.County.RegionId).Select(a => a.RepId).FirstOrDefault())
                        .FirstOrDefault())
                    .SetProperty(o => o.Revision, o => o.Revision + 1),
                cancellationToken);

        int[] others = await dueOrders.OrderBy(order => order.Id).Select(order => order.Id)
            .ToArrayAsync(cancellationToken);
        foreach (int orderId in others)
            if (await RemoveAndAcceptAsync(orderId, LocationOrderState.Pending, now, cancellationToken))
                accepted++;

        // An order that was accepted just before the application stopped still converts its prospect.
        await db.ConvertProspectsAsync(now, cancellationToken);
        return accepted;
    }

    /// <summary>
    ///     Releases a held order and accepts it immediately, running the same unavailable-line removal, offer adjustment
    ///     and prospect conversion as the cut-off.
    /// </summary>
    public async Task<ReleaseOrderStatus> AcceptHeldAsync(
        int orderId, int revision, CancellationToken cancellationToken = default)
    {
        var current = await db.LocationOrders.AsNoTracking()
            .Where(o => o.Id == orderId)
            .Select(o => new { o.State, o.Revision })
            .SingleOrDefaultAsync(cancellationToken);
        if (current is null || current.State == LocationOrderState.Draft)
            return ReleaseOrderStatus.NotFound;
        if (current.State != LocationOrderState.Held || current.Revision != revision)
            return ReleaseOrderStatus.Changed;

        DateTimeOffset now = timeProvider.GetUtcNow();
        bool accepted = await RemoveAndAcceptAsync(orderId, LocationOrderState.Held, now, cancellationToken, revision);
        if (!accepted)
        {
            var after = await db.LocationOrders.AsNoTracking()
                .Where(o => o.Id == orderId)
                .Select(o => new { o.State, o.Revision })
                .SingleOrDefaultAsync(cancellationToken);
            if (after is { State: LocationOrderState.Cancelled } && after.Revision != revision)
                return ReleaseOrderStatus.CancelledAllUnavailable;
            return ReleaseOrderStatus.Changed;
        }

        await db.ConvertProspectsAsync(now, cancellationToken);
        return ReleaseOrderStatus.Accepted;
    }

    /// <summary>
    ///     Takes the lines that cannot be supplied off one order and accepts the rest, or cancels it when nothing is
    ///     left. Returns false when it was cancelled, or when another request dealt with it first.
    /// </summary>
    private async Task<bool> RemoveAndAcceptAsync(
        int orderId,
        LocationOrderState expectedState,
        DateTimeOffset now,
        CancellationToken cancellationToken,
        int? expectedRevision = null)
    {
        while (true)
        {
            db.ChangeTracker.Clear();
            LocationOrder? order = await LoadOrderForAcceptanceAsync(orderId, expectedState, cancellationToken);
            if (order is null || (expectedRevision is { } seen && order.Revision != seen))
                return false;

            HashSet<Guid> kept = await ReadKeptProductIdsAsync(order, cancellationToken);
            Dictionary<Guid, decimal> prices = order.Lines
                .Where(line => line is { IsFree: false, IsReward: false })
                .ToDictionary(line => line.ProductId, line => line.UnitPrice!.Value);
            decimal spentBeforeRemoval = CalculateSpend(order);

            RemoveUnavailableLines(order, kept, now);
            AdjustOffers(order, kept, prices, spentBeforeRemoval);

            bool isAccepted = order.Lines.Count > 0;
            order.State = isAccepted ? LocationOrderState.Accepted : LocationOrderState.Cancelled;
            order.AcceptedAtUtc = isAccepted ? now : null;
            order.AttributedRepId = isAccepted
                ? await ReadAttributedRepIdAsync(order.LocationId, cancellationToken)
                : null;
            int revision = order.Revision++;
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                return isAccepted;
            }
            catch (DbUpdateException) when (!cancellationToken.IsCancellationRequested)
            {
                // Another server or a rep's last change came first. Without one, trying again would fail again.
                if (await db.LocationOrders.Where(o => o.Id == orderId).Select(o => o.Revision)
                        .SingleAsync(cancellationToken) == revision)
                    throw;
                if (expectedRevision is not null)
                    return false;
            }
        }
    }

    private Task<LocationOrder?> LoadOrderForAcceptanceAsync(
        int orderId, LocationOrderState expectedState, CancellationToken cancellationToken) =>
        db.LocationOrders
            .Include(o => o.Lines).ThenInclude(line => line.Product)
            .Include(o => o.Replacements)
            .Include(o => o.Offers).ThenInclude(offer => offer.Promotion)
            .ThenInclude(promotion => ((BundlePromotion)promotion).Items)
            .Include(o => o.Offers).ThenInclude(offer => offer.Matches)
            .AsSplitQuery()
            .SingleOrDefaultAsync(
                o => o.Id == orderId && o.State == expectedState, cancellationToken);

    private Task<HashSet<Guid>> ReadKeptProductIdsAsync(LocationOrder order, CancellationToken cancellationToken)
    {
        Guid[] productIds = [.. order.Lines.Select(line => line.ProductId)];
        return db.KeptItems()
            .Where(item => productIds.Contains(item.Id))
            .Select(item => item.Id)
            .ToHashSetAsync(cancellationToken);
    }

    private Task<string?> ReadAttributedRepIdAsync(int locationId, CancellationToken cancellationToken) =>
        db.OwnersNow()
            .Where(owner => owner.Location.Id == locationId)
            .Select(owner => owner.RepId)
            .SingleOrDefaultAsync(cancellationToken);

    private static void RemoveUnavailableLines(LocationOrder order, HashSet<Guid> kept, DateTimeOffset now)
    {
        foreach (LocationOrderLine line in order.Lines.Where(line => !kept.Contains(line.ProductId)).ToArray())
            RemoveOrderLine(order, line, line.Product.MarkedAs.ToNotSuppliedReason(), now);
        if (order.Lines.All(line => line.IsReward))
            foreach (LocationOrderLine line in order.Lines.ToArray())
                RemoveOrderLine(order, line, NotSuppliedReason.OnlyRewardLeft, now);
    }

    private static void RemoveOrderLine(
        LocationOrder order, LocationOrderLine line, NotSuppliedReason reason, DateTimeOffset now)
    {
        order.Lines.Remove(line);
        order.NotSuppliedLines.Add(new NotSuppliedLine
        {
            ProductId = line.ProductId,
            IsFree = line.IsFree,
            IsReward = line.IsReward,
            Quantity = line.Quantity,
            Unit = line.Unit,

            // Submitting an order fixes the price of every line.
            UnitPrice = line.UnitPrice!.Value,
            Reason = reason,
            RemovedAtUtc = now
        });
        foreach (OrderReplacement replacement in
                 order.Replacements.Where(r => r.ReplacementId == line.ProductId).ToArray())
            order.Replacements.Remove(replacement);
    }

    private static void AdjustOffers(
        LocationOrder order,
        HashSet<Guid> kept,
        Dictionary<Guid, decimal> prices,
        decimal spentBeforeRemoval)
    {
        // What an offer takes off the total must not outlast the lines that it takes it off.
        // A spend threshold comes last, because it counts what the others take off.
        foreach (LocationOrderOffer offer in
                 order.Offers.OrderBy(offer => offer.Promotion is SpendThresholdPromotion).ToArray())
            if (!ShouldKeepOffer(order, offer, kept, prices, spentBeforeRemoval))
                order.Offers.Remove(offer);
    }

    private static bool ShouldKeepOffer(
        LocationOrder order,
        LocationOrderOffer offer,
        HashSet<Guid> kept,
        Dictionary<Guid, decimal> prices,
        decimal spentBeforeRemoval)
    {
        if (offer.Promotion is BuyXGetYPromotion { RewardProductId: var rewardId })
            return order.Lines.Any(line => line.ProductId == rewardId);

        if (offer.Promotion is SpendThresholdPromotion threshold)
        {
            decimal left = CalculateSpend(order);
            if (left < threshold.MinimumSpend)
                offer.Discount = decimal.Round(
                    offer.Discount * left / spentBeforeRemoval, 2, MidpointRounding.AwayFromZero);
            offer.Discount = Math.Min(offer.Discount, CalculatePayable(order));
            return offer.Discount > 0m;
        }

        offer.Discount = CalculateDiscountShare(offer.Discount, GetMatchedLines(offer), kept, prices);
        return offer.Discount > 0m;
    }

    // What the order comes to before the rep lowered any price, and then what the customer pays, both without
    // what a spend threshold takes off.
    private static decimal CalculateSpend(LocationOrder order) =>
        order.Lines.Sum(line => Quantities.Cost(line.Quantity, line.PriceBeforeOverride ?? line.UnitPrice!.Value)) -
        CalculateOtherOfferSavings(order);

    private static decimal CalculatePayable(LocationOrder order) =>
        order.Lines.Sum(line => Quantities.Cost(line.Quantity, line.UnitPrice!.Value)) -
        CalculateOtherOfferSavings(order);

    private static decimal CalculateOtherOfferSavings(LocationOrder order) =>
        order.Offers.Where(offer => offer.Promotion is not SpendThresholdPromotion).Sum(offer => offer.Discount);

    private static MatchedLine[] GetMatchedLines(LocationOrderOffer offer) => offer.Promotion is BundlePromotion bundle
        ? [.. bundle.Items.Select(item => new MatchedLine(item.ProductId, offer.Quantity * item.Quantity))]
        : [.. offer.Matches.Select(match => new MatchedLine(match.ProductId, match.Quantity))];

    private static decimal CalculateDiscountShare(
        decimal discount, MatchedLine[] used, HashSet<Guid> kept, Dictionary<Guid, decimal> prices)
    {
        decimal whole = CostOf(used);
        decimal left = CostOf(used.Where(line => kept.Contains(line.ProductId)));
        return left == whole
            ? discount
            : decimal.Round(discount * left / whole, 2, MidpointRounding.AwayFromZero);

        decimal CostOf(IEnumerable<MatchedLine> lines) =>
            lines.Sum(line => Quantities.Cost(line.Quantity, prices[line.ProductId]));
    }
}

/// <summary>
///     Accepts orders at each cut-off. It also looks every minute, which catches up after the application was stopped
///     or the database could not be reached, and finds an order whose submission was still being saved at the cut-off.
/// </summary>
internal sealed class OrderAcceptanceService(
    IServiceScopeFactory scopeFactory,
    OrderCutOff cutOff,
    TimeProvider timeProvider,
    ILogger<OrderAcceptanceService> logger) : PollingService(scopeFactory, timeProvider)
{
    protected override DateTimeOffset NextRun(DateTimeOffset started, DateTimeOffset finished) =>
        cutOff.NextAfter(finished);

    protected override Task<int> PollAsync(IServiceProvider services, CancellationToken token) =>
        services.GetRequiredService<OrderAcceptanceStore>().AcceptDueAsync(token);

    protected override void LogSuccess(int count) =>
        logger.LogInformation("Accepted {Count} orders at the order cut-off.", count);

    protected override void LogFailure(Exception exception) =>
        logger.LogError(exception, "Orders due at the order cut-off could not be accepted. Trying again shortly.");
}
