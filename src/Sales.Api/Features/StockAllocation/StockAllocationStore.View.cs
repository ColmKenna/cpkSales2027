using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.StockAllocation;

internal sealed partial class StockAllocationStore
{
    /// <summary>
    ///     Calculates a complete-what-you-can Proposed Split across waiting orders already ordered by priority:
    ///     first completes whole orders that fit, then assigns any leftover stock to uncompleted orders.
    /// </summary>
    public static Dictionary<int, decimal> ComputeProposedSplit(
        decimal pool, IReadOnlyList<(int OrderId, decimal Outstanding)> sortedOrders)
    {
        Dictionary<int, decimal> split = [];
        decimal remaining = Math.Max(0m, pool);

        foreach ((int orderId, decimal outstanding) in sortedOrders)
        {
            if (outstanding > 0m && outstanding <= remaining)
            {
                split[orderId] = outstanding;
                remaining -= outstanding;
            }
            else
            {
                split[orderId] = 0m;
            }
        }

        if (remaining > 0m)
        {
            foreach ((int orderId, decimal outstanding) in sortedOrders)
            {
                if (remaining <= 0m)
                    break;
                decimal gap = outstanding - split[orderId];
                if (gap <= 0m)
                    continue;
                decimal give = Math.Min(remaining, gap);
                split[orderId] += give;
                remaining -= give;
            }
        }

        return split;
    }

    /// <summary>
    ///     Builds the Allocation View (H-10) for one product, ranking newly arrived waiting orders since any saved Draft
    ///     Allocation first, then Sole Blockers, then oldest waiting order first.
    /// </summary>
    public Task<AllocationView?> ReadAllocationViewAsync(
        Guid productId,
        IReadOnlyCollection<int>? includeIncomingIds = null,
        bool ignoreDraft = false,
        CancellationToken cancellationToken = default) =>
        LoadAllocationAsync(productId, includeIncomingIds, ignoreDraft, rankBlockers: true, cancellationToken);

    private async Task<AllocationView?> LoadAllocationAsync(
        Guid productId, IReadOnlyCollection<int>? includeIncomingIds, bool ignoreDraft, bool rankBlockers,
        CancellationToken cancellationToken)
    {
        var item = await db.CatalogItems.AsNoTracking()
            .Where(i => i.Id == productId)
            .Select(i => new { i.Id, i.Sku, i.Name, i.Unit, i.MarkedAs, i.RunOutQuantity, i.RunOutSinceUtc })
            .SingleOrDefaultAsync(cancellationToken);
        if (item is null)
            return null;

        var stock = await db.ProductStocks.AsNoTracking()
            .Where(s => s.ProductId == productId)
            .Select(s => new { s.OnHand })
            .SingleOrDefaultAsync(cancellationToken);
        var incomingRows = await db.IncomingStocks.AsNoTracking()
            .Where(i => i.ProductId == productId && i.RemovedAtUtc == null)
            .OrderBy(i => i.ExpectedOn)
            .ThenBy(i => i.Id)
            .Select(i => new { i.Id, i.Quantity, i.ExpectedOn, i.Note, i.RecordedAtUtc })
            .ToListAsync(cancellationToken);
        List<IncomingDelivery> incoming =
        [
            .. incomingRows.Select(i => new IncomingDelivery(
                i.Id, i.Quantity, item.Unit, i.ExpectedOn, i.Note, BusinessCalendar.ToLocal(i.RecordedAtUtc)))
        ];

        DateTimeOffset? draftSavedAtUtc = null;
        Dictionary<int, decimal>? draftLines = null;
        HashSet<int> draftIncomingIds = [];
        if (!ignoreDraft)
        {
            var draft = await db.AllocationDrafts.AsNoTracking()
                .Where(d => d.ProductId == productId)
                .Select(d => new
                {
                    d.SavedAtUtc,
                    Lines = d.Lines.Select(l => new { l.OrderId, l.AllocatedQuantity }).ToList(),
                    Incoming = d.IncludedIncoming.Select(i => i.IncomingStockId).ToList()
                })
                .SingleOrDefaultAsync(cancellationToken);
            if (draft is not null)
            {
                draftSavedAtUtc = draft.SavedAtUtc;
                draftLines = draft.Lines.ToDictionary(l => l.OrderId, l => l.AllocatedQuantity);
                draftIncomingIds = [.. draft.Incoming];
            }
        }

        var headers = await db.LocationOrders.AsNoTracking()
            .Where(order => order.State == LocationOrderState.Accepted &&
                order.Despatched != DespatchProgress.All &&
                order.Lines.Any(line => line.ProductId == productId))
            .Select(order => new
            {
                order.Id,
                order.Revision,
                Customer = order.Location.Customer.Name,
                Location = order.Location.Name,
                Town = order.Location.Town.Name,
                RepName = order.Rep != null ? order.Rep.Name : order.CustomerContact!.Name + " (online)",
                WaitingAt = order.AcceptedAtUtc ?? order.SubmittedAtUtc ?? order.CapturedAtUtc,
                IsLocationClosed = order.Location.PermanentClosures.Any(c => c.ReopenedAtUtc == null)
            })
            .ToListAsync(cancellationToken);

        List<(int OrderId, int Revision, string Customer, string Location, string Town, string RepName,
            DateTimeOffset WaitingAt, decimal Outstanding, bool IsSoleBlocker, bool IsLocationClosed)> waiting = [];

        if (headers.Count > 0)
        {
            int[] orderIds = [.. headers.Select(h => h.Id)];
            var allLines = await db.LocationOrderLines.AsNoTracking()
                .Where(line => orderIds.Contains(line.OrderId) && (rankBlockers || line.ProductId == productId))
                .Select(line => new
                {
                    line.OrderId, line.ProductId, line.Unit, ProductUnit = line.Product.Unit, line.Quantity
                })
                .ToListAsync(cancellationToken);
            var allDespatches = await db.Despatches.AsNoTracking()
                .Where(d => orderIds.Contains(d.OrderId))
                .SelectMany(d => d.Lines.Where(line => rankBlockers || line.ProductId == productId),
                    (d, line) => new { d.OrderId, line.ProductId, line.Quantity })
                .ToListAsync(cancellationToken);

            Dictionary<(int OrderId, Guid ProductId), decimal> ordered = [];
            foreach (var line in allLines)
            {
                if (line.Unit != line.ProductUnit)
                    continue;
                var key = (line.OrderId, line.ProductId);
                ordered[key] = ordered.GetValueOrDefault(key) + line.Quantity;
            }

            Dictionary<(int OrderId, Guid ProductId), decimal> despatched = [];
            foreach (var line in allDespatches)
            {
                var key = (line.OrderId, line.ProductId);
                despatched[key] = despatched.GetValueOrDefault(key) + line.Quantity;
            }

            Dictionary<(int OrderId, Guid ProductId), decimal> released =
                await ReadReleasedAsync(db, orderIds, rankBlockers ? null : [productId], cancellationToken);

            Dictionary<int, List<Guid>> otherOutstandingByOrder = [];
            foreach (var ((orderId, otherProductId), qty) in ordered)
            {
                if (otherProductId == productId)
                    continue;
                decimal remaining = Outstanding(qty,
                    despatched.GetValueOrDefault((orderId, otherProductId)),
                    released.GetValueOrDefault((orderId, otherProductId)));
                if (remaining <= 0m)
                    continue;
                if (!otherOutstandingByOrder.TryGetValue(orderId, out List<Guid>? list))
                {
                    list = [];
                    otherOutstandingByOrder[orderId] = list;
                }
                list.Add(otherProductId);
            }

            HashSet<Guid> shortProductIds = [];
            if (otherOutstandingByOrder.Count > 0)
            {
                // Demand still includes every order for these products, but unrelated products cannot block this order.
                Guid[] related = [.. otherOutstandingByOrder.Values.SelectMany(ids => ids).Distinct()];
                var shortProducts = await ReadShortfallsAsync(related, cancellationToken);
                shortProductIds = [.. shortProducts.Select(p => p.ProductId)];
            }

            foreach (var header in headers)
            {
                decimal outstanding = Outstanding(ordered.GetValueOrDefault((header.Id, productId)),
                        despatched.GetValueOrDefault((header.Id, productId)),
                        released.GetValueOrDefault((header.Id, productId)));
                if (outstanding <= 0m)
                    continue;

                bool isSoleBlocker = !otherOutstandingByOrder.TryGetValue(header.Id, out List<Guid>? others) ||
                    !others.Any(otherId => shortProductIds.Contains(otherId));
                waiting.Add((
                    header.Id,
                    header.Revision,
                    header.Customer,
                    header.Location,
                    header.Town,
                    header.RepName,
                    header.WaitingAt,
                    outstanding,
                    isSoleBlocker,
                    header.IsLocationClosed));
            }
        }

        Dictionary<int, bool> wasPassedOver = [];
        if (waiting.Count > 0)
        {
            int[] waitingIds = [.. waiting.Select(w => w.OrderId)];
            var history = await (
                    from line in db.AllocationReleaseLines.AsNoTracking()
                    join release in db.AllocationReleases.AsNoTracking() on line.ReleaseId equals release.Id
                    where release.ProductId == productId && waitingIds.Contains(line.OrderId)
                    select new { line.OrderId, line.ReleaseId, line.ReleasedQuantity })
                .ToListAsync(cancellationToken);
            wasPassedOver = history
                .GroupBy(r => r.OrderId)
                .ToDictionary(g => g.Key, g => g.MaxBy(r => r.ReleaseId)!.ReleasedQuantity == 0m);
        }

        decimal totalOutstanding = waiting.Sum(w => w.Outstanding);
        decimal effectiveOnHand;
        if (stock is not null)
        {
            effectiveOnHand = stock.OnHand;
        }
        else if (item.MarkedAs == ProductAvailability.RunOut && item.RunOutQuantity is { } runOutQty)
        {
            Dictionary<Guid, decimal> oversold = await ReadRunOutOversoldAsync(
                db, [new RunOutCandidate(item.Id, item.Unit, runOutQty, item.RunOutSinceUtc)], cancellationToken);
            effectiveOnHand = oversold.TryGetValue(item.Id, out decimal excess)
                ? Math.Max(0m, totalOutstanding - excess)
                : totalOutstanding;
        }
        else
        {
            effectiveOnHand = totalOutstanding;
        }

        HashSet<int> requestedIncoming = includeIncomingIds is not null
            ? [.. includeIncomingIds]
            : draftLines is not null
                ? draftIncomingIds
                : [];
        List<int> includedIncomingIds = [.. incoming.Where(i => requestedIncoming.Contains(i.Id)).Select(i => i.Id)];
        decimal poolAvailable = effectiveOnHand + incoming
            .Where(i => requestedIncoming.Contains(i.Id))
            .Sum(i => i.Quantity);

        var sortedWaiting = waiting
            .OrderByDescending(w => draftLines is not null && !draftLines.ContainsKey(w.OrderId))
            .ThenByDescending(w => w.IsSoleBlocker)
            .ThenBy(w => w.WaitingAt)
            .ThenBy(w => w.OrderId)
            .ToList();
        Dictionary<int, decimal> proposed = ComputeProposedSplit(
            poolAvailable, [.. sortedWaiting.Select(w => (w.OrderId, w.Outstanding))]);

        List<AllocationWaitingOrder> orders =
        [
            .. sortedWaiting.Select(w =>
            {
                bool isNewSinceDraft = draftLines is not null && !draftLines.ContainsKey(w.OrderId);
                decimal? draftQuantity = draftLines is null
                    ? null
                    : isNewSinceDraft
                        ? 0m
                        : Math.Min(w.Outstanding, draftLines[w.OrderId]);
                return new AllocationWaitingOrder(
                    w.OrderId,
                    w.Revision,
                    w.Customer,
                    w.Location,
                    w.Town,
                    w.RepName,
                    BusinessCalendar.ToLocal(w.WaitingAt),
                    w.Outstanding,
                    proposed.GetValueOrDefault(w.OrderId),
                    w.IsSoleBlocker,
                    wasPassedOver.GetValueOrDefault(w.OrderId),
                    w.IsLocationClosed)
                {
                    DraftQuantity = draftQuantity,
                    IsNewSinceDraft = isNewSinceDraft
                };
            })
        ];

        decimal allocatedTotal = orders.Sum(o => o.DraftQuantity ?? o.ProposedQuantity);
        int completeCount = orders.Count(o => (o.DraftQuantity ?? o.ProposedQuantity) >= o.Outstanding);
        return new AllocationView(
            item.Id,
            item.Sku,
            item.Name,
            item.Unit,
            item.MarkedAs == ProductAvailability.RunOut,
            stock?.OnHand,
            effectiveOnHand,
            totalOutstanding,
            Math.Max(0m, totalOutstanding - effectiveOnHand),
            incoming,
            includedIncomingIds,
            poolAvailable,
            completeCount,
            orders.Count - completeCount,
            orders)
        {
            HasDraft = draftSavedAtUtc is not null,
            DraftSavedAt = draftSavedAtUtc is { } savedAt ? BusinessCalendar.ToLocal(savedAt) : null,
            NewOrdersSinceDraftCount = orders.Count(o => o.IsNewSinceDraft),
            AllocatedTotal = allocatedTotal,
            IsOverAllocated = allocatedTotal > poolAvailable
        };
    }
}
