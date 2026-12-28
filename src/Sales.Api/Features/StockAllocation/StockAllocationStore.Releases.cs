using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.StockAllocation;

internal sealed partial class StockAllocationStore
{
    public async Task<ReleaseAllocationPreview?> PreviewReleaseAsync(
        Guid productId,
        IReadOnlyCollection<ReleaseAllocationEntry> entries,
        IReadOnlyCollection<int>? includeIncomingIds = null,
        int? singleOrderId = null,
        CancellationToken cancellationToken = default)
    {
        AllocationView? view = await ReadAllocationViewAsync(
            productId, includeIncomingIds, ignoreDraft: true, cancellationToken);
        if (view is null)
            return null;

        Dictionary<int, decimal> requested = RequestedByOrder(entries);

        List<ReleasePreviewLine> lines = [];
        List<ReleaseException> exceptions = [];

        if (singleOrderId is { } onlyId)
        {
            decimal qty = requested.GetValueOrDefault(onlyId);
            AllocationWaitingOrder? target = view.Orders.FirstOrDefault(o => o.OrderId == onlyId);
            if (target is null)
            {
                exceptions.Add(new ReleaseException(
                    ReleaseExceptionKind.ExceedsWaiting,
                    $"Order {onlyId} is no longer waiting for {view.Name}.",
                    onlyId));
            }
            else
            {
                lines.Add(new ReleasePreviewLine(
                    target.OrderId,
                    target.Customer,
                    target.Location,
                    target.Town,
                    target.Outstanding,
                    qty,
                    Math.Max(0m, target.Outstanding - qty),
                    target.IsLocationClosed,
                    WillBePassedOver: false));
                if (qty > target.Outstanding)
                    exceptions.Add(new ReleaseException(
                        ReleaseExceptionKind.ExceedsWaiting,
                        $"Order {target.OrderId} only has {target.Outstanding:0.###} waiting for {view.Name}.",
                        target.OrderId));
                if (qty > 0m && target.IsLocationClosed)
                    exceptions.Add(new ReleaseException(
                        ReleaseExceptionKind.LocationClosed,
                        $"Order {target.OrderId} ({target.Location}) is permanently closed. Set its allocation to 0 to skip it.",
                        target.OrderId));
            }
        }
        else
        {
            HashSet<int> waitingIds = [.. view.Orders.Select(o => o.OrderId)];
            foreach (var (orderId, qty) in requested.Where(p => p.Value > 0m && !waitingIds.Contains(p.Key)))
            {
                exceptions.Add(new ReleaseException(
                    ReleaseExceptionKind.ExceedsWaiting,
                    $"Order {orderId} is no longer waiting for {view.Name}.",
                    orderId));
            }

            foreach (AllocationWaitingOrder order in view.Orders)
            {
                decimal qty = requested.GetValueOrDefault(order.OrderId);
                bool willPassOver = qty == 0m;
                lines.Add(new ReleasePreviewLine(
                    order.OrderId,
                    order.Customer,
                    order.Location,
                    order.Town,
                    order.Outstanding,
                    qty,
                    Math.Max(0m, order.Outstanding - qty),
                    order.IsLocationClosed,
                    willPassOver));
                if (qty > order.Outstanding)
                    exceptions.Add(new ReleaseException(
                        ReleaseExceptionKind.ExceedsWaiting,
                        $"Order {order.OrderId} only has {order.Outstanding:0.###} waiting for {view.Name}.",
                        order.OrderId));
                if (qty > 0m && order.IsLocationClosed)
                    exceptions.Add(new ReleaseException(
                        ReleaseExceptionKind.LocationClosed,
                        $"Order {order.OrderId} ({order.Location}) is permanently closed. Set its allocation to 0 to release other Orders.",
                        order.OrderId));
            }
        }

        decimal totalReleasing = lines.Sum(l => l.ToRelease);
        if (totalReleasing <= 0m)
            exceptions.Add(new ReleaseException(
                ReleaseExceptionKind.NothingToRelease,
                "Enter a quantity above 0 for at least one Order to release."));
        if (totalReleasing > view.PoolAvailable)
            exceptions.Add(new ReleaseException(
                ReleaseExceptionKind.OverAllocated,
                $"Over-allocated: releasing {totalReleasing:0.###} exceeds the available pool of {view.PoolAvailable:0.###}."));

        decimal? runOutCap = null;
        if (view.IsRunOut)
        {
            var runOut = await db.CatalogItems.AsNoTracking()
                .Where(i => i.Id == productId && i.RunOutQuantity != null)
                .Select(i => new { i.Id, i.Unit, i.RunOutQuantity, i.RunOutSinceUtc })
                .SingleOrDefaultAsync(cancellationToken);
            if (runOut is not null)
            {
                runOutCap = await ReadRunOutRemainingCapAsync(
                    db,
                    new RunOutCandidate(runOut.Id, runOut.Unit, runOut.RunOutQuantity!.Value, runOut.RunOutSinceUtc),
                    cancellationToken);
                if (totalReleasing > runOutCap.Value)
                    exceptions.Add(new ReleaseException(
                        ReleaseExceptionKind.RunOutCapExceeded,
                        $"Run-out cap exceeded: only {runOutCap.Value:0.###} remains to release for {view.Name}."));
            }
        }

        return new ReleaseAllocationPreview(
            view.ProductId,
            view.Sku,
            view.Name,
            view.Unit,
            view.IsRunOut,
            runOutCap,
            view.PoolAvailable,
            totalReleasing,
            view.PoolAvailable - totalReleasing,
            lines.Count(l => l.ToRelease > 0m && l.RemainingWaiting == 0m),
            lines.Count(l => l.ToRelease > 0m && l.RemainingWaiting > 0m),
            lines.Count(l => l.WillBePassedOver),
            view.IncludedIncomingIds,
            singleOrderId,
            lines,
            exceptions);
    }

    public async Task<ReleaseAllocationResult> ReleaseAsync(
        Guid productId,
        Guid submissionId,
        string userId,
        IReadOnlyCollection<ReleaseAllocationEntry> entries,
        IReadOnlyCollection<int>? includeIncomingIds = null,
        int? singleOrderId = null,
        CancellationToken cancellationToken = default)
    {
        var existing = await db.AllocationReleases.AsNoTracking()
            .Where(r => r.ProductId == productId && r.SubmissionId == submissionId)
            .Select(r => new { r.Id, Quantities = r.Lines.Select(l => l.ReleasedQuantity).ToList() })
            .SingleOrDefaultAsync(cancellationToken);
        if (existing is not null)
            return new ReleaseAllocationResult(
                ReleaseAllocationStatus.Released, existing.Id, existing.Quantities.Sum(), null);

        var item = await db.CatalogItems.AsNoTracking()
            .Where(i => i.Id == productId)
            .Select(i => new { i.Id, i.Unit })
            .SingleOrDefaultAsync(cancellationToken);
        if (item is null)
            return new ReleaseAllocationResult(ReleaseAllocationStatus.NotFound);

        if (item.Unit == UnitOfMeasure.Each && entries.Any(e => !decimal.IsInteger(e.Quantity)))
            return new ReleaseAllocationResult(ReleaseAllocationStatus.NotWhole);

        ReleaseAllocationPreview? preview = await PreviewReleaseAsync(
            productId, entries, includeIncomingIds, singleOrderId, cancellationToken);
        if (preview is null)
            return new ReleaseAllocationResult(ReleaseAllocationStatus.NotFound);
        if (!preview.CanRelease)
            return new ReleaseAllocationResult(ReleaseAllocationStatus.Blocked, Preview: preview);

        DateTimeOffset now = timeProvider.GetUtcNow();
        decimal remainingToConsume = preview.TotalReleasing;

        ProductStock? stock = await db.ProductStocks.SingleOrDefaultAsync(
            s => s.ProductId == productId, cancellationToken);
        if (stock is not null)
        {
            decimal fromOnHand = Math.Min(stock.OnHand, remainingToConsume);
            if (fromOnHand > 0m)
            {
                stock.OnHand -= fromOnHand;
                stock.UpdatedAtUtc = now;
                stock.UpdatedById = userId;
                stock.Revision++;
                remainingToConsume -= fromOnHand;
            }
        }

        if (remainingToConsume > 0m && preview.IncludedIncomingIds.Count > 0)
        {
            int[] incIds = [.. preview.IncludedIncomingIds];
            List<IncomingStock> incoming = await db.IncomingStocks
                .Where(i => i.ProductId == productId && i.RemovedAtUtc == null && incIds.Contains(i.Id))
                .OrderBy(i => i.ExpectedOn)
                .ThenBy(i => i.Id)
                .ToListAsync(cancellationToken);
            foreach (IncomingStock delivery in incoming)
            {
                if (remainingToConsume <= 0m)
                    break;
                decimal take = Math.Min(delivery.Quantity, remainingToConsume);
                delivery.Quantity -= take;
                remainingToConsume -= take;
                if (delivery.Quantity == 0m)
                    delivery.RemovedAtUtc = now;
            }
        }

        var release = new AllocationRelease
        {
            SubmissionId = submissionId,
            ProductId = productId,
            Unit = item.Unit,
            ReleasedAtUtc = now,
            ReleasedById = userId,
            Lines =
            [
                .. preview.Lines.Select(line => new AllocationReleaseLine
                {
                    OrderId = line.OrderId,
                    ReleasedQuantity = line.ToRelease
                })
            ]
        };
        db.AllocationReleases.Add(release);

        AllocationDraft? existingDraft = await db.AllocationDrafts
            .Include(d => d.Lines)
            .Include(d => d.IncludedIncoming)
            .AsSplitQuery()
            .SingleOrDefaultAsync(d => d.ProductId == productId, cancellationToken);
        if (existingDraft is not null)
        {
            if (singleOrderId is { } onlyId)
            {
                ReleasePreviewLine line = preview.Lines.Single(l => l.OrderId == onlyId);
                AllocationDraftLine? draftLine = existingDraft.Lines.FirstOrDefault(l => l.OrderId == onlyId);
                if (draftLine is not null)
                {
                    if (line.RemainingWaiting == 0m)
                        existingDraft.Lines.Remove(draftLine);
                    else
                        draftLine.AllocatedQuantity = Math.Max(0m, draftLine.AllocatedQuantity - line.ToRelease);
                }

                if (existingDraft.Lines.Count == 0)
                    db.AllocationDrafts.Remove(existingDraft);
            }
            else
            {
                db.AllocationDrafts.Remove(existingDraft);
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        return new ReleaseAllocationResult(
            ReleaseAllocationStatus.Released, release.Id, preview.TotalReleasing, preview);
    }

    private static async Task<decimal> ReadRunOutRemainingCapAsync(
        OrderingDbContext db,
        RunOutCandidate candidate,
        CancellationToken cancellationToken)
    {
        var acceptedLines = await db.LocationOrders.AsNoTracking()
            .Where(order => order.State == LocationOrderState.Accepted)
            .SelectMany(
                order => order.Lines.Where(line => line.ProductId == candidate.ProductId),
                (order, line) => new { order.Id, line.Unit, line.QuantityBeforeRunOut })
            .ToListAsync(cancellationToken);

        Dictionary<int, decimal> beforeByOrder = [];
        foreach (var line in acceptedLines.Where(l => l.Unit == candidate.Unit))
            beforeByOrder[line.Id] = beforeByOrder.GetValueOrDefault(line.Id) + line.QuantityBeforeRunOut;

        int[] orderIds = [.. beforeByOrder.Keys];
        Dictionary<int, decimal> despatchedByOrder = [];
        Dictionary<(int OrderId, Guid ProductId), decimal> releasedByOrder = [];
        if (orderIds.Length > 0)
        {
            var despatchedRows = await db.Despatches.AsNoTracking()
                .Where(d => orderIds.Contains(d.OrderId))
                .SelectMany(
                    d => d.Lines.Where(line => line.ProductId == candidate.ProductId),
                    (d, line) => new { d.OrderId, line.Quantity })
                .ToListAsync(cancellationToken);
            foreach (var row in despatchedRows)
                despatchedByOrder[row.OrderId] = despatchedByOrder.GetValueOrDefault(row.OrderId) + row.Quantity;

            releasedByOrder = await ReadReleasedAsync(db, orderIds, [candidate.ProductId], cancellationToken);
        }

        decimal acceptedConsumed = 0m;
        foreach (var (orderId, qtyBefore) in beforeByOrder)
        {
            decimal despatchedSince = Math.Max(0m, despatchedByOrder.GetValueOrDefault(orderId) - qtyBefore);
            decimal released = releasedByOrder.GetValueOrDefault((orderId, candidate.ProductId));
            acceptedConsumed += Math.Max(despatchedSince, released);
        }

        var publicOrders = await db.Orders.AsNoTracking()
            .Where(order => order.CatalogItemId == candidate.ProductId)
            .Select(order => new { order.Unit, order.Quantity, order.CreatedAtUtc })
            .ToListAsync(cancellationToken);
        decimal publicDemand = publicOrders
            .Where(o => o.Unit == candidate.Unit && candidate.RunOutSinceUtc is { } since && o.CreatedAtUtc >= since)
            .Sum(o => o.Quantity);

        return Math.Max(0m, candidate.RunOutQuantity - publicDemand - acceptedConsumed);
    }
}
