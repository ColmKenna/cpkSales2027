using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.StockAllocation;

/// <summary>Builds the Allocation View (H-10) for one product.</summary>
internal sealed class AllocationViewService(OrderingDbContext db, StockShortfallQueryService shortfalls)
{
    private sealed record CatalogItemSnapshot(
        Guid Id,
        string Sku,
        string Name,
        UnitOfMeasure Unit,
        ProductAvailability MarkedAs,
        decimal? RunOutQuantity,
        DateTimeOffset? RunOutSinceUtc);

    private sealed record DraftState(
        DateTimeOffset? SavedAtUtc,
        Dictionary<int, decimal>? Lines,
        HashSet<int> IncomingIds);

    private sealed record WaitingOrderRow(
        int OrderId,
        int Revision,
        string Customer,
        string Location,
        string Town,
        string RepName,
        DateTimeOffset WaitingAt,
        decimal Outstanding,
        bool IsSoleBlocker,
        bool IsLocationClosed);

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

    internal async Task<AllocationView?> LoadAllocationAsync(
        Guid productId,
        IReadOnlyCollection<int>? includeIncomingIds,
        bool ignoreDraft,
        bool rankBlockers,
        CancellationToken cancellationToken)
    {
        CatalogItemSnapshot? item = await db.CatalogItems.AsNoTracking()
            .Where(i => i.Id == productId)
            .Select(i => new CatalogItemSnapshot(
                i.Id, i.Sku, i.Name, i.Unit, i.MarkedAs, i.RunOutQuantity, i.RunOutSinceUtc))
            .SingleOrDefaultAsync(cancellationToken);
        if (item is null)
            return null;

        decimal? recordedOnHand = await db.ProductStocks.AsNoTracking()
            .Where(s => s.ProductId == productId)
            .Select(s => (decimal?)s.OnHand)
            .SingleOrDefaultAsync(cancellationToken);
        List<IncomingDelivery> incoming = await ReadIncomingDeliveriesAsync(productId, item.Unit, cancellationToken);
        DraftState draft = ignoreDraft
            ? new DraftState(null, null, [])
            : await ReadDraftStateAsync(productId, cancellationToken);
        List<WaitingOrderRow> waiting = await ReadWaitingOrdersAsync(productId, rankBlockers, cancellationToken);
        Dictionary<int, bool> wasPassedOver = await ReadPassedOverMapAsync(
            productId, [.. waiting.Select(w => w.OrderId)], cancellationToken);
        decimal totalOutstanding = waiting.Sum(w => w.Outstanding);
        decimal effectiveOnHand = await ResolveEffectiveOnHandAsync(
            item, recordedOnHand, totalOutstanding, cancellationToken);

        return BuildAllocationView(
            item, recordedOnHand, effectiveOnHand, incoming, draft, waiting, wasPassedOver, includeIncomingIds);
    }

    private async Task<List<IncomingDelivery>> ReadIncomingDeliveriesAsync(
        Guid productId, UnitOfMeasure unit, CancellationToken cancellationToken) =>
    [
        .. (await db.IncomingStocks.AsNoTracking()
                .Where(i => i.ProductId == productId && i.RemovedAtUtc == null)
                .OrderBy(i => i.ExpectedOn)
                .ThenBy(i => i.Id)
                .Select(i => new { i.Id, i.Quantity, i.ExpectedOn, i.Note, i.RecordedAtUtc })
                .ToListAsync(cancellationToken))
            .Select(i => new IncomingDelivery(
                i.Id, i.Quantity, unit, i.ExpectedOn, i.Note, BusinessCalendar.ToLocal(i.RecordedAtUtc)))
    ];

    private async Task<DraftState> ReadDraftStateAsync(Guid productId, CancellationToken cancellationToken)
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
        return draft is null
            ? new DraftState(null, null, [])
            : new DraftState(
                draft.SavedAtUtc,
                draft.Lines.ToDictionary(l => l.OrderId, l => l.AllocatedQuantity),
                [.. draft.Incoming]);
    }

    private async Task<List<WaitingOrderRow>> ReadWaitingOrdersAsync(
        Guid productId, bool rankBlockers, CancellationToken cancellationToken)
    {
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
        if (headers.Count == 0)
            return [];

        int[] orderIds = [.. headers.Select(h => h.Id)];
        Dictionary<(int OrderId, Guid ProductId), decimal> ordered =
            await ReadOrderedQuantitiesAsync(orderIds, productId, rankBlockers, cancellationToken);
        Dictionary<(int OrderId, Guid ProductId), decimal> despatched =
            await ReadDespatchedQuantitiesAsync(orderIds, productId, rankBlockers, cancellationToken);
        Dictionary<(int OrderId, Guid ProductId), decimal> released =
            await StockQuantityCalculator.ReadReleasedAsync(db, orderIds, rankBlockers ? null : [productId], cancellationToken);

        Dictionary<int, List<Guid>> otherOutstanding =
            BuildOtherOutstandingMap(productId, ordered, despatched, released);
        HashSet<Guid> shortProductIds = await ReadShortBlockerProductsAsync(otherOutstanding, cancellationToken);

        List<WaitingOrderRow> waiting = [];
        foreach (var header in headers)
        {
            decimal outstanding = StockQuantityCalculator.Outstanding(
                ordered.GetValueOrDefault((header.Id, productId)),
                despatched.GetValueOrDefault((header.Id, productId)),
                released.GetValueOrDefault((header.Id, productId)));
            if (outstanding <= 0m)
                continue;

            bool isSoleBlocker = !otherOutstanding.TryGetValue(header.Id, out List<Guid>? others) ||
                !others.Any(shortProductIds.Contains);
            waiting.Add(new WaitingOrderRow(
                header.Id, header.Revision, header.Customer, header.Location, header.Town, header.RepName,
                header.WaitingAt, outstanding, isSoleBlocker, header.IsLocationClosed));
        }

        return waiting;
    }

    private async Task<Dictionary<(int OrderId, Guid ProductId), decimal>> ReadOrderedQuantitiesAsync(
        int[] orderIds, Guid productId, bool rankBlockers, CancellationToken cancellationToken)
    {
        var allLines = await db.LocationOrderLines.AsNoTracking()
            .Where(line => orderIds.Contains(line.OrderId) && (rankBlockers || line.ProductId == productId))
            .Select(line => new
            {
                line.OrderId, line.ProductId, line.Unit, ProductUnit = line.Product.Unit, line.Quantity
            })
            .ToListAsync(cancellationToken);
        Dictionary<(int OrderId, Guid ProductId), decimal> ordered = [];
        foreach (var line in allLines)
            if (line.Unit == line.ProductUnit)
                ordered[(line.OrderId, line.ProductId)] = ordered.GetValueOrDefault((line.OrderId, line.ProductId)) + line.Quantity;
        return ordered;
    }

    private async Task<Dictionary<(int OrderId, Guid ProductId), decimal>> ReadDespatchedQuantitiesAsync(
        int[] orderIds, Guid productId, bool rankBlockers, CancellationToken cancellationToken)
    {
        var allDespatches = await db.Despatches.AsNoTracking()
            .Where(d => orderIds.Contains(d.OrderId))
            .SelectMany(d => d.Lines.Where(line => rankBlockers || line.ProductId == productId),
                (d, line) => new { d.OrderId, line.ProductId, line.Quantity })
            .ToListAsync(cancellationToken);
        Dictionary<(int OrderId, Guid ProductId), decimal> despatched = [];
        foreach (var line in allDespatches)
            despatched[(line.OrderId, line.ProductId)] = despatched.GetValueOrDefault((line.OrderId, line.ProductId)) + line.Quantity;
        return despatched;
    }

    private static Dictionary<int, List<Guid>> BuildOtherOutstandingMap(
        Guid productId,
        Dictionary<(int OrderId, Guid ProductId), decimal> ordered,
        Dictionary<(int OrderId, Guid ProductId), decimal> despatched,
        Dictionary<(int OrderId, Guid ProductId), decimal> released)
    {
        Dictionary<int, List<Guid>> otherOutstandingByOrder = [];
        foreach (var ((orderId, otherProductId), qty) in ordered)
        {
            if (otherProductId == productId)
                continue;
            if (StockQuantityCalculator.Outstanding(qty, despatched.GetValueOrDefault((orderId, otherProductId)),
                    released.GetValueOrDefault((orderId, otherProductId))) <= 0m)
                continue;
            if (!otherOutstandingByOrder.TryGetValue(orderId, out List<Guid>? list))
                otherOutstandingByOrder[orderId] = list = [];
            list.Add(otherProductId);
        }

        return otherOutstandingByOrder;
    }

    private async Task<HashSet<Guid>> ReadShortBlockerProductsAsync(
        Dictionary<int, List<Guid>> otherOutstanding, CancellationToken cancellationToken)
    {
        if (otherOutstanding.Count == 0)
            return [];

        // Demand still includes every order for these products, but unrelated products cannot block this order.
        Guid[] related = [.. otherOutstanding.Values.SelectMany(ids => ids).Distinct()];
        List<ShortProductSummary> shortProducts = await shortfalls.ReadShortfallsAsync(related, cancellationToken);
        return [.. shortProducts.Select(p => p.ProductId)];
    }

    private async Task<Dictionary<int, bool>> ReadPassedOverMapAsync(
        Guid productId, int[] waitingIds, CancellationToken cancellationToken)
    {
        if (waitingIds.Length == 0)
            return [];

        var history = await (
                from line in db.AllocationReleaseLines.AsNoTracking()
                join release in db.AllocationReleases.AsNoTracking() on line.ReleaseId equals release.Id
                where release.ProductId == productId && waitingIds.Contains(line.OrderId)
                select new { line.OrderId, line.ReleaseId, line.ReleasedQuantity })
            .ToListAsync(cancellationToken);
        return history.GroupBy(r => r.OrderId)
            .ToDictionary(g => g.Key, g => g.MaxBy(r => r.ReleaseId)!.ReleasedQuantity == 0m);
    }

    private async Task<decimal> ResolveEffectiveOnHandAsync(
        CatalogItemSnapshot item,
        decimal? recordedOnHand,
        decimal totalOutstanding,
        CancellationToken cancellationToken)
    {
        decimal? runOutOversold = null;
        if (recordedOnHand is null && item.MarkedAs == ProductAvailability.RunOut && item.RunOutQuantity is { } runOutQty)
        {
            Dictionary<Guid, decimal> oversold = await StockShortfallQueryService.ReadRunOutOversoldAsync(
                db, [new RunOutCandidate(item.Id, item.Unit, runOutQty, item.RunOutSinceUtc)], cancellationToken);
            if (oversold.TryGetValue(item.Id, out decimal excess))
                runOutOversold = excess;
        }

        StockQuantityCalculator.TryResolveEffectiveOnHand(
            totalOutstanding, recordedOnHand, runOutOversold, out decimal effectiveOnHand);
        return effectiveOnHand;
    }

    private static AllocationView BuildAllocationView(
        CatalogItemSnapshot item,
        decimal? recordedOnHand,
        decimal effectiveOnHand,
        List<IncomingDelivery> incoming,
        DraftState draft,
        List<WaitingOrderRow> waiting,
        Dictionary<int, bool> wasPassedOver,
        IReadOnlyCollection<int>? includeIncomingIds)
    {
        HashSet<int> requestedIncoming = includeIncomingIds is not null
            ? [.. includeIncomingIds]
            : draft.Lines is not null ? draft.IncomingIds : [];
        List<int> includedIncomingIds = [.. incoming.Where(i => requestedIncoming.Contains(i.Id)).Select(i => i.Id)];
        decimal poolAvailable = effectiveOnHand + incoming.Where(i => requestedIncoming.Contains(i.Id)).Sum(i => i.Quantity);
        decimal totalOutstanding = waiting.Sum(w => w.Outstanding);

        List<WaitingOrderRow> sortedWaiting =
        [
            .. waiting
                .OrderByDescending(w => draft.Lines is not null && !draft.Lines.ContainsKey(w.OrderId))
                .ThenByDescending(w => w.IsSoleBlocker)
                .ThenBy(w => w.WaitingAt)
                .ThenBy(w => w.OrderId)
        ];
        Dictionary<int, decimal> proposed = StockQuantityCalculator.ComputeProposedSplit(
            poolAvailable, [.. sortedWaiting.Select(w => (w.OrderId, w.Outstanding))]);

        List<AllocationWaitingOrder> orders = [.. sortedWaiting.Select(w =>
        {
            bool isNewSinceDraft = draft.Lines is not null && !draft.Lines.ContainsKey(w.OrderId);
            decimal? draftQuantity = draft.Lines is null ? null
                : isNewSinceDraft ? 0m
                : Math.Min(w.Outstanding, draft.Lines[w.OrderId]);
            return new AllocationWaitingOrder(
                w.OrderId, w.Revision, w.Customer, w.Location, w.Town, w.RepName,
                BusinessCalendar.ToLocal(w.WaitingAt), w.Outstanding, proposed.GetValueOrDefault(w.OrderId),
                w.IsSoleBlocker, wasPassedOver.GetValueOrDefault(w.OrderId), w.IsLocationClosed)
            {
                DraftQuantity = draftQuantity,
                IsNewSinceDraft = isNewSinceDraft
            };
        })];

        decimal allocatedTotal = orders.Sum(o => o.DraftQuantity ?? o.ProposedQuantity);
        int completeCount = orders.Count(o => (o.DraftQuantity ?? o.ProposedQuantity) >= o.Outstanding);
        return new AllocationView(
            item.Id, item.Sku, item.Name, item.Unit, item.MarkedAs == ProductAvailability.RunOut,
            recordedOnHand, effectiveOnHand, totalOutstanding, Math.Max(0m, totalOutstanding - effectiveOnHand),
            incoming, includedIncomingIds, poolAvailable, completeCount, orders.Count - completeCount, orders)
        {
            HasDraft = draft.SavedAtUtc is not null,
            DraftSavedAt = draft.SavedAtUtc is { } savedAt ? BusinessCalendar.ToLocal(savedAt) : null,
            NewOrdersSinceDraftCount = orders.Count(o => o.IsNewSinceDraft),
            AllocatedTotal = allocatedTotal,
            IsOverAllocated = allocatedTotal > poolAvailable
        };
    }
}
