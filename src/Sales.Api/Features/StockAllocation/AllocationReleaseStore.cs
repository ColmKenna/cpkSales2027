using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.StockAllocation;

/// <summary>Previews and records warehouse stock releases against waiting Accepted orders.</summary>
internal sealed class AllocationReleaseStore(
    OrderingDbContext db,
    AllocationViewService views,
    TimeProvider timeProvider)
{
    public async Task<ReleaseAllocationPreview?> PreviewReleaseAsync(
        Guid productId,
        IReadOnlyCollection<ReleaseAllocationEntry> entries,
        IReadOnlyCollection<int>? includeIncomingIds = null,
        int? singleOrderId = null,
        CancellationToken cancellationToken = default)
    {
        AllocationView? view = await views.ReadAllocationViewAsync(
            productId, includeIncomingIds, ignoreDraft: true, cancellationToken);
        if (view is null)
            return null;

        Dictionary<int, decimal> requested = StockQuantityCalculator.RequestedByOrder(entries);
        List<ReleasePreviewLine> lines = [];
        List<ReleaseException> exceptions = [];
        if (singleOrderId is { } onlyId)
            BuildSingleOrderPreview(view, onlyId, requested, lines, exceptions);
        else
            BuildMultiOrderPreview(view, requested, lines, exceptions);

        decimal totalReleasing = lines.Sum(l => l.ToRelease);
        AddPoolExceptions(totalReleasing, view.PoolAvailable, exceptions);
        decimal? runOutCap = view.IsRunOut
            ? await CheckRunOutCapAsync(productId, view.Name, totalReleasing, exceptions, cancellationToken)
            : null;

        return new ReleaseAllocationPreview(
            view.ProductId, view.Sku, view.Name, view.Unit, view.IsRunOut, runOutCap, view.PoolAvailable,
            totalReleasing, view.PoolAvailable - totalReleasing,
            lines.Count(l => l.ToRelease > 0m && l.RemainingWaiting == 0m),
            lines.Count(l => l.ToRelease > 0m && l.RemainingWaiting > 0m),
            lines.Count(l => l.WillBePassedOver),
            view.IncludedIncomingIds, singleOrderId, lines, exceptions);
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
        if (await FindExistingReleaseAsync(productId, submissionId, cancellationToken) is { } existing)
            return existing;

        var item = await db.CatalogItems.AsNoTracking()
            .Where(i => i.Id == productId)
            .Select(i => new { i.Id, i.Unit })
            .SingleOrDefaultAsync(cancellationToken);
        if (item is null)
            return new ReleaseAllocationResult(ReleaseAllocationStatus.NotFound);
        if (StockQuantityCalculator.HasInvalidWholeUnit(item.Unit, entries))
            return new ReleaseAllocationResult(ReleaseAllocationStatus.NotWhole);

        ReleaseAllocationPreview? preview = await PreviewReleaseAsync(
            productId, entries, includeIncomingIds, singleOrderId, cancellationToken);
        if (preview is null)
            return new ReleaseAllocationResult(ReleaseAllocationStatus.NotFound);
        if (!preview.CanRelease)
            return new ReleaseAllocationResult(ReleaseAllocationStatus.Blocked, Preview: preview);

        DateTimeOffset now = timeProvider.GetUtcNow();
        await ConsumeStockAndIncomingAsync(
            productId, preview.TotalReleasing, preview.IncludedIncomingIds, userId, now, cancellationToken);
        var release = new AllocationRelease
        {
            SubmissionId = submissionId,
            ProductId = productId,
            Unit = item.Unit,
            ReleasedAtUtc = now,
            ReleasedById = userId,
            Lines = [.. preview.Lines.Select(l => new AllocationReleaseLine { OrderId = l.OrderId, ReleasedQuantity = l.ToRelease })]
        };
        db.AllocationReleases.Add(release);
        await UpdateExistingDraftAsync(productId, preview, singleOrderId, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return new ReleaseAllocationResult(ReleaseAllocationStatus.Released, release.Id, preview.TotalReleasing, preview);
    }

    private static void BuildSingleOrderPreview(
        AllocationView view, int onlyId, Dictionary<int, decimal> requested,
        List<ReleasePreviewLine> lines, List<ReleaseException> exceptions)
    {
        AllocationWaitingOrder? target = view.Orders.FirstOrDefault(o => o.OrderId == onlyId);
        if (target is null)
        {
            exceptions.Add(new ReleaseException(
                ReleaseExceptionKind.ExceedsWaiting, $"Order {onlyId} is no longer waiting for {view.Name}.", onlyId));
            return;
        }

        AddPreviewLineAndCheckExceptions(target, requested.GetValueOrDefault(onlyId), view.Name, true, lines, exceptions);
    }

    private static void BuildMultiOrderPreview(
        AllocationView view, Dictionary<int, decimal> requested,
        List<ReleasePreviewLine> lines, List<ReleaseException> exceptions)
    {
        HashSet<int> waitingIds = [.. view.Orders.Select(o => o.OrderId)];
        foreach ((int orderId, _) in requested.Where(p => p.Value > 0m && !waitingIds.Contains(p.Key)))
            exceptions.Add(new ReleaseException(
                ReleaseExceptionKind.ExceedsWaiting, $"Order {orderId} is no longer waiting for {view.Name}.", orderId));
        foreach (AllocationWaitingOrder order in view.Orders)
            AddPreviewLineAndCheckExceptions(order, requested.GetValueOrDefault(order.OrderId), view.Name, false, lines, exceptions);
    }

    private static void AddPreviewLineAndCheckExceptions(
        AllocationWaitingOrder order, decimal qty, string productName, bool isSingleOrder,
        List<ReleasePreviewLine> lines, List<ReleaseException> exceptions)
    {
        lines.Add(new ReleasePreviewLine(
            order.OrderId, order.Customer, order.Location, order.Town, order.Outstanding, qty,
            Math.Max(0m, order.Outstanding - qty), order.IsLocationClosed,
            WillBePassedOver: !isSingleOrder && qty == 0m));
        if (qty > order.Outstanding)
            exceptions.Add(new ReleaseException(
                ReleaseExceptionKind.ExceedsWaiting,
                $"Order {order.OrderId} only has {order.Outstanding:0.###} waiting for {productName}.",
                order.OrderId));
        if (qty > 0m && order.IsLocationClosed)
        {
            string action = isSingleOrder ? "Set its allocation to 0 to skip it." : "Set its allocation to 0 to release other Orders.";
            exceptions.Add(new ReleaseException(
                ReleaseExceptionKind.LocationClosed,
                $"Order {order.OrderId} ({order.Location}) is permanently closed. {action}",
                order.OrderId));
        }
    }

    private static void AddPoolExceptions(decimal totalReleasing, decimal poolAvailable, List<ReleaseException> exceptions)
    {
        if (totalReleasing <= 0m)
            exceptions.Add(new ReleaseException(
                ReleaseExceptionKind.NothingToRelease, "Enter a quantity above 0 for at least one Order to release."));
        if (totalReleasing > poolAvailable)
            exceptions.Add(new ReleaseException(
                ReleaseExceptionKind.OverAllocated,
                $"Over-allocated: releasing {totalReleasing:0.###} exceeds the available pool of {poolAvailable:0.###}."));
    }

    private async Task<decimal?> CheckRunOutCapAsync(
        Guid productId, string productName, decimal totalReleasing,
        List<ReleaseException> exceptions, CancellationToken cancellationToken)
    {
        RunOutCandidate? candidate = await db.CatalogItems.AsNoTracking()
            .Where(i => i.Id == productId && i.RunOutQuantity != null)
            .Select(i => new RunOutCandidate(i.Id, i.Unit, i.RunOutQuantity!.Value, i.RunOutSinceUtc))
            .SingleOrDefaultAsync(cancellationToken);
        if (candidate is null)
            return null;

        decimal cap = await ReadRunOutRemainingCapAsync(db, candidate, cancellationToken);
        if (totalReleasing > cap)
            exceptions.Add(new ReleaseException(
                ReleaseExceptionKind.RunOutCapExceeded,
                $"Run-out cap exceeded: only {cap:0.###} remains to release for {productName}."));
        return cap;
    }

    private async Task<ReleaseAllocationResult?> FindExistingReleaseAsync(
        Guid productId, Guid submissionId, CancellationToken cancellationToken)
    {
        var existing = await db.AllocationReleases.AsNoTracking()
            .Where(r => r.ProductId == productId && r.SubmissionId == submissionId)
            .Select(r => new { r.Id, Quantities = r.Lines.Select(l => l.ReleasedQuantity).ToList() })
            .SingleOrDefaultAsync(cancellationToken);
        return existing is null
            ? null
            : new ReleaseAllocationResult(ReleaseAllocationStatus.Released, existing.Id, existing.Quantities.Sum(), null);
    }

    private async Task ConsumeStockAndIncomingAsync(
        Guid productId, decimal totalReleasing, IReadOnlyList<int> includedIncomingIds,
        string userId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        decimal remaining = totalReleasing;
        ProductStock? stock = await db.ProductStocks.SingleOrDefaultAsync(s => s.ProductId == productId, cancellationToken);
        if (stock is not null && Math.Min(stock.OnHand, remaining) is > 0m and decimal fromOnHand)
        {
            stock.OnHand -= fromOnHand;
            stock.UpdatedAtUtc = now;
            stock.UpdatedById = userId;
            stock.Revision++;
            remaining -= fromOnHand;
        }

        if (remaining <= 0m || includedIncomingIds.Count == 0)
            return;

        int[] incIds = [.. includedIncomingIds];
        List<IncomingStock> incoming = await db.IncomingStocks
            .Where(i => i.ProductId == productId && i.RemovedAtUtc == null && incIds.Contains(i.Id))
            .OrderBy(i => i.ExpectedOn)
            .ThenBy(i => i.Id)
            .ToListAsync(cancellationToken);
        foreach (IncomingStock delivery in incoming)
        {
            if (remaining <= 0m)
                break;
            decimal take = Math.Min(delivery.Quantity, remaining);
            delivery.Quantity -= take;
            remaining -= take;
            if (delivery.Quantity == 0m)
                delivery.RemovedAtUtc = now;
        }
    }

    private async Task UpdateExistingDraftAsync(
        Guid productId, ReleaseAllocationPreview preview, int? singleOrderId, CancellationToken cancellationToken)
    {
        AllocationDraft? existingDraft = await db.AllocationDrafts
            .Include(d => d.Lines)
            .Include(d => d.IncludedIncoming)
            .AsSplitQuery()
            .SingleOrDefaultAsync(d => d.ProductId == productId, cancellationToken);
        if (existingDraft is null)
            return;
        if (singleOrderId is not { } onlyId)
        {
            db.AllocationDrafts.Remove(existingDraft);
            return;
        }

        ReleasePreviewLine line = preview.Lines.Single(l => l.OrderId == onlyId);
        AllocationDraftLine? draftLine = existingDraft.Lines.FirstOrDefault(l => l.OrderId == onlyId);
        if (draftLine is not null)
            if (line.RemainingWaiting == 0m)
                existingDraft.Lines.Remove(draftLine);
            else
                draftLine.AllocatedQuantity = Math.Max(0m, draftLine.AllocatedQuantity - line.ToRelease);

        if (existingDraft.Lines.Count == 0)
            db.AllocationDrafts.Remove(existingDraft);
    }

    private static async Task<decimal> ReadRunOutRemainingCapAsync(
        OrderingDbContext db, RunOutCandidate candidate, CancellationToken cancellationToken)
    {
        decimal acceptedConsumed = await ReadAcceptedRunOutConsumedAsync(db, candidate, cancellationToken);
        decimal publicDemand = await ReadPublicRunOutDemandAsync(db, candidate, cancellationToken);
        return Math.Max(0m, candidate.RunOutQuantity - publicDemand - acceptedConsumed);
    }

    private static async Task<decimal> ReadAcceptedRunOutConsumedAsync(
        OrderingDbContext db, RunOutCandidate candidate, CancellationToken cancellationToken)
    {
        var acceptedLines = await db.LocationOrders.AsNoTracking()
            .Where(order => order.State == LocationOrderState.Accepted)
            .SelectMany(order => order.Lines.Where(line => line.ProductId == candidate.ProductId),
                (order, line) => new { order.Id, line.Unit, line.QuantityBeforeRunOut })
            .ToListAsync(cancellationToken);
        Dictionary<int, decimal> beforeByOrder = [];
        foreach (var line in acceptedLines.Where(l => l.Unit == candidate.Unit))
            beforeByOrder[line.Id] = beforeByOrder.GetValueOrDefault(line.Id) + line.QuantityBeforeRunOut;
        if (beforeByOrder.Count == 0)
            return 0m;

        int[] orderIds = [.. beforeByOrder.Keys];
        var despatchedRows = await db.Despatches.AsNoTracking()
            .Where(d => orderIds.Contains(d.OrderId))
            .SelectMany(d => d.Lines.Where(line => line.ProductId == candidate.ProductId),
                (d, line) => new { d.OrderId, line.Quantity })
            .ToListAsync(cancellationToken);
        Dictionary<int, decimal> despatchedByOrder = [];
        foreach (var row in despatchedRows)
            despatchedByOrder[row.OrderId] = despatchedByOrder.GetValueOrDefault(row.OrderId) + row.Quantity;

        Dictionary<(int OrderId, Guid ProductId), decimal> releasedByOrder =
            await StockQuantityCalculator.ReadReleasedAsync(db, orderIds, [candidate.ProductId], cancellationToken);
        return beforeByOrder.Sum(pair => Math.Max(
            Math.Max(0m, despatchedByOrder.GetValueOrDefault(pair.Key) - pair.Value),
            releasedByOrder.GetValueOrDefault((pair.Key, candidate.ProductId))));
    }

    private static async Task<decimal> ReadPublicRunOutDemandAsync(
        OrderingDbContext db, RunOutCandidate candidate, CancellationToken cancellationToken)
    {
        var publicOrders = await db.Orders.AsNoTracking()
            .Where(order => order.CatalogItemId == candidate.ProductId)
            .Select(order => new { order.Unit, order.Quantity, order.CreatedAtUtc })
            .ToListAsync(cancellationToken);
        return publicOrders
            .Where(o => o.Unit == candidate.Unit && candidate.RunOutSinceUtc is { } since && o.CreatedAtUtc >= since)
            .Sum(o => o.Quantity);
    }
}
