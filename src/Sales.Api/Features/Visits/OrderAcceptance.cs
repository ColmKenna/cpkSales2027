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
            LocationOrder? order = await db.LocationOrders
                .Include(o => o.Lines).ThenInclude(line => line.Product)
                .Include(o => o.Replacements)
                .Include(o => o.Offers).ThenInclude(offer => offer.Promotion)
                .ThenInclude(promotion => ((BundlePromotion)promotion).Items)
                .Include(o => o.Offers).ThenInclude(offer => offer.Matches)
                .AsSplitQuery()
                .SingleOrDefaultAsync(
                    o => o.Id == orderId && o.State == expectedState, cancellationToken);
            if (order is null || (expectedRevision is { } seen && order.Revision != seen))
                return false;

            Guid[] productIds = [.. order.Lines.Select(line => line.ProductId)];
            HashSet<Guid> kept = await db.KeptItems()
                .Where(item => productIds.Contains(item.Id))
                .Select(item => item.Id)
                .ToHashSetAsync(cancellationToken);
            Dictionary<Guid, decimal> prices = order.Lines
                .Where(line => line is { IsFree: false, IsReward: false })
                .ToDictionary(line => line.ProductId, line => line.UnitPrice!.Value);
            decimal spent = Spend();
            foreach (LocationOrderLine line in order.Lines.Where(line => !kept.Contains(line.ProductId)).ToArray())
                Remove(line, line.Product.MarkedAs == ProductAvailability.Unavailable
                    ? NotSuppliedReason.Retired
                    : NotSuppliedReason.NoActiveRange);
            if (order.Lines.All(line => line.IsReward))
                foreach (LocationOrderLine line in order.Lines.ToArray())
                    Remove(line, NotSuppliedReason.OnlyRewardLeft);

            // What an offer takes off the total must not outlast the lines that it takes it off.
            // A spend threshold comes last, because it counts what the others take off.
            foreach (LocationOrderOffer offer in
                     order.Offers.OrderBy(offer => offer.Promotion is SpendThresholdPromotion).ToArray())
            {
                bool isLeft;
                if (offer.Promotion is BuyXGetYPromotion { RewardProductId: var rewardId })
                    isLeft = order.Lines.Any(line => line.ProductId == rewardId);
                else if (offer.Promotion is SpendThresholdPromotion threshold)
                {
                    decimal left = Spend();
                    if (left < threshold.MinimumSpend)
                        offer.Discount = decimal.Round(offer.Discount * left / spent, 2, MidpointRounding.AwayFromZero);
                    offer.Discount = Math.Min(offer.Discount, Payable());
                    isLeft = offer.Discount > 0m;
                }
                else
                {
                    offer.Discount = ShareOf(offer.Discount, UsedBy(offer));
                    isLeft = offer.Discount > 0m;
                }

                if (!isLeft)
                    order.Offers.Remove(offer);
            }

            bool isAccepted = order.Lines.Count > 0;
            order.State = isAccepted ? LocationOrderState.Accepted : LocationOrderState.Cancelled;
            order.AcceptedAtUtc = isAccepted ? now : null;
            order.AttributedRepId = isAccepted
                ? await db.OwnersNow()
                    .Where(owner => owner.Location.Id == order.LocationId)
                    .Select(owner => owner.RepId)
                    .SingleOrDefaultAsync(cancellationToken)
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

            // What the order comes to before the rep lowered any price, and then what the customer pays, both without
            // what a spend threshold takes off.
            decimal Spend() =>
                order.Lines.Sum(line => Quantities.Cost(line.Quantity, line.PriceBeforeOverride ?? line.UnitPrice!.Value)) - SavedByOthers();

            decimal Payable() => order.Lines.Sum(line => Quantities.Cost(line.Quantity, line.UnitPrice!.Value)) - SavedByOthers();

            decimal SavedByOthers() =>
                order.Offers.Where(offer => offer.Promotion is not SpendThresholdPromotion).Sum(offer => offer.Discount);

            static MatchedLine[] UsedBy(LocationOrderOffer offer) => offer.Promotion is BundlePromotion bundle
                ? [.. bundle.Items.Select(item => new MatchedLine(item.ProductId, offer.Quantity * item.Quantity))]
                : [.. offer.Matches.Select(match => new MatchedLine(match.ProductId, match.Quantity))];

            decimal ShareOf(decimal discount, MatchedLine[] used)
            {
                decimal whole = CostOf(used), left = CostOf(used.Where(line => kept.Contains(line.ProductId)));
                return left == whole
                    ? discount
                    : decimal.Round(discount * left / whole, 2, MidpointRounding.AwayFromZero);

                decimal CostOf(IEnumerable<MatchedLine> lines) =>
                    lines.Sum(line => Quantities.Cost(line.Quantity, prices[line.ProductId]));
            }

            void Remove(LocationOrderLine line, NotSuppliedReason reason)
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
        }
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
    ILogger<OrderAcceptanceService> logger) : BackgroundService
{
    private static readonly TimeSpan MaxWait = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            await AcceptDueAsync(stoppingToken);

            DateTimeOffset now = timeProvider.GetUtcNow();
            TimeSpan untilCutOff = cutOff.NextAfter(now) - now;
            await Task.Delay(untilCutOff < MaxWait ? untilCutOff : MaxWait, timeProvider, stoppingToken);
        }
    }

    private async Task AcceptDueAsync(CancellationToken stoppingToken)
    {
        try
        {
            await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
            int accepted = await scope.ServiceProvider.GetRequiredService<OrderAcceptanceStore>()
                .AcceptDueAsync(stoppingToken);
            if (accepted > 0)
                logger.LogInformation("Accepted {Count} orders at the order cut-off.", accepted);
        }
        catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
        {
            // An unhandled error would stop the whole application. The next attempt accepts the same orders.
            logger.LogError(exception, "Orders due at the order cut-off could not be accepted. Trying again shortly.");
        }
    }
}
