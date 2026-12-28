using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.StockAllocation;

internal sealed record IncomingDelivery(
    int Id, decimal Quantity, UnitOfMeasure Unit, DateOnly ExpectedOn, string? Note, DateTimeOffset RecordedAt);

internal enum AddIncomingStatus
{
    Saved,
    NotFound,
    NotWhole
}

internal sealed record AddIncomingResult(AddIncomingStatus Status, IncomingDelivery? Delivery = null);

internal sealed record ProductStockState(
    Guid ProductId,
    string Sku,
    string Name,
    UnitOfMeasure Unit,
    decimal? OnHand,
    DateTimeOffset? UpdatedAt,
    int Revision)
{
    public decimal TotalOutstanding { get; init; }
    public int WaitingOrderCount { get; init; }
    public bool IsRunOut { get; init; }
    public IReadOnlyList<IncomingDelivery> Incoming { get; init; } = [];
}

internal sealed record StockShortfallProduct(
    Guid ProductId,
    string Sku,
    string Name,
    decimal ShortBy,
    decimal Demand,
    decimal OnHand,
    UnitOfMeasure Unit,
    bool IsRouted);

internal sealed record ShortProductSummary(
    Guid ProductId,
    string Sku,
    string Name,
    UnitOfMeasure Unit,
    decimal TotalOutstanding,
    decimal OnHand,
    decimal ShortBy,
    int WaitingOrderCount,
    DateTimeOffset OldestWaitingAt,
    bool IsRunOut)
{
    public decimal IncomingTotal { get; init; }
    public DateOnly? NextIncomingOn { get; init; }
    public bool HasDraft { get; init; }
    public DateTimeOffset? DraftSavedAt { get; init; }
}

internal sealed record AllocationWaitingOrder(
    int OrderId,
    int Revision,
    string Customer,
    string Location,
    string Town,
    string RepName,
    DateTimeOffset WaitingAt,
    decimal Outstanding,
    decimal ProposedQuantity,
    bool IsSoleBlocker,
    bool WasPassedOver,
    bool IsLocationClosed)
{
    public decimal? DraftQuantity { get; init; }
    public bool IsNewSinceDraft { get; init; }
}

internal sealed record AllocationView(
    Guid ProductId,
    string Sku,
    string Name,
    UnitOfMeasure Unit,
    bool IsRunOut,
    decimal? RecordedOnHand,
    decimal EffectiveOnHand,
    decimal TotalOutstanding,
    decimal ShortBy,
    IReadOnlyList<IncomingDelivery> Incoming,
    IReadOnlyList<int> IncludedIncomingIds,
    decimal PoolAvailable,
    int CompleteOrderCount,
    int StillShortOrderCount,
    IReadOnlyList<AllocationWaitingOrder> Orders)
{
    public bool HasDraft { get; init; }
    public DateTimeOffset? DraftSavedAt { get; init; }
    public int NewOrdersSinceDraftCount { get; init; }
    public decimal AllocatedTotal { get; init; }
    public bool IsOverAllocated { get; init; }
}

internal enum SaveDraftStatus
{
    Saved,
    NotFound,
    NotWhole,
    ExceedsWaiting
}

internal sealed record SavedAllocationDraft(Guid ProductId, DateTimeOffset SavedAt, int Revision);

internal sealed record SaveDraftResult(
    SaveDraftStatus Status, SavedAllocationDraft? Draft = null, string? ErrorMessage = null);

internal sealed record OrderLineDemand(
    Guid ProductId,
    string Sku,
    string Name,
    decimal Quantity,
    UnitOfMeasure Unit,
    ProductAvailability MarkedAs,
    UnitOfMeasure ProductUnit);

internal enum SetOnHandStatus
{
    Saved,
    NotFound,
    NotWhole
}

internal sealed record SetOnHandResult(SetOnHandStatus Status, ProductStockState? Stock = null);

internal sealed record ReleaseAllocationEntry(int OrderId, decimal Quantity);

[JsonConverter(typeof(JsonStringEnumConverter<ReleaseExceptionKind>))]
internal enum ReleaseExceptionKind
{
    OverAllocated,
    RunOutCapExceeded,
    LocationClosed,
    ExceedsWaiting,
    NothingToRelease
}

internal sealed record ReleaseException(ReleaseExceptionKind Kind, string Message, int? OrderId = null);

internal sealed record ReleasePreviewLine(
    int OrderId,
    string Customer,
    string Location,
    string Town,
    decimal Waiting,
    decimal ToRelease,
    decimal RemainingWaiting,
    bool IsLocationClosed,
    bool WillBePassedOver);

internal sealed record ReleaseAllocationPreview(
    Guid ProductId,
    string Sku,
    string Name,
    UnitOfMeasure Unit,
    bool IsRunOut,
    decimal? RunOutRemainingCap,
    decimal PoolAvailable,
    decimal TotalReleasing,
    decimal PoolRemaining,
    int CompletingCount,
    int PartialCount,
    int PassedOverCount,
    IReadOnlyList<int> IncludedIncomingIds,
    int? SingleOrderId,
    IReadOnlyList<ReleasePreviewLine> Lines,
    IReadOnlyList<ReleaseException> Exceptions)
{
    public bool CanRelease => Exceptions.Count == 0 && TotalReleasing > 0m;
}

internal enum ReleaseAllocationStatus
{
    Released,
    NotFound,
    Blocked,
    NotWhole
}

internal sealed record ReleaseAllocationResult(
    ReleaseAllocationStatus Status,
    int? ReleaseId = null,
    decimal TotalReleased = 0m,
    ReleaseAllocationPreview? Preview = null);

/// <summary>
///     Tracks Head Office's recorded warehouse stock and computes the live Stock Allocation shortfall pool across
///     Accepted orders (plus open-demand previews for Pending/Held orders).
/// </summary>
internal sealed class StockAllocationStore(OrderingDbContext db, TimeProvider timeProvider)
{
    private sealed record OutstandingSummary(decimal Total, int OrderCount, DateTimeOffset OldestWaitingAt);

    private sealed record RunOutCandidate(
        Guid ProductId, UnitOfMeasure Unit, decimal RunOutQuantity, DateTimeOffset? RunOutSinceUtc);

    public async Task<ProductStockState?> FindStockAsync(Guid productId, CancellationToken cancellationToken = default)
    {
        var item = await db.CatalogItems.AsNoTracking()
            .Where(i => i.Id == productId)
            .Select(i => new { i.Id, i.Sku, i.Name, i.Unit, i.MarkedAs })
            .SingleOrDefaultAsync(cancellationToken);
        if (item is null)
            return null;

        var stock = await db.ProductStocks.AsNoTracking()
            .Where(s => s.ProductId == productId)
            .Select(s => new { s.OnHand, s.UpdatedAtUtc, s.Revision })
            .SingleOrDefaultAsync(cancellationToken);
        var incomingRows = await db.IncomingStocks.AsNoTracking()
            .Where(i => i.ProductId == productId && i.RemovedAtUtc == null)
            .OrderBy(i => i.ExpectedOn)
            .ThenBy(i => i.Id)
            .Select(i => new { i.Id, i.Quantity, i.ExpectedOn, i.Note, i.RecordedAtUtc })
            .ToListAsync(cancellationToken);
        Dictionary<Guid, OutstandingSummary> outstanding = await ReadAcceptedOutstandingAsync(
            db, new Dictionary<Guid, UnitOfMeasure> { [productId] = item.Unit }, cancellationToken);
        outstanding.TryGetValue(productId, out OutstandingSummary? summary);

        return new ProductStockState(
            item.Id,
            item.Sku,
            item.Name,
            item.Unit,
            stock?.OnHand,
            stock is null ? null : BusinessCalendar.ToLocal(stock.UpdatedAtUtc),
            stock?.Revision ?? 0)
        {
            TotalOutstanding = summary?.Total ?? 0m,
            WaitingOrderCount = summary?.OrderCount ?? 0,
            IsRunOut = item.MarkedAs == ProductAvailability.RunOut,
            Incoming =
            [
                .. incomingRows.Select(i => new IncomingDelivery(
                    i.Id, i.Quantity, item.Unit, i.ExpectedOn, i.Note, BusinessCalendar.ToLocal(i.RecordedAtUtc)))
            ]
        };
    }

    public async Task<SetOnHandResult> SetOnHandAsync(
        Guid productId, decimal onHand, string userId, CancellationToken cancellationToken = default)
    {
        var item = await db.CatalogItems.AsNoTracking()
            .Where(i => i.Id == productId)
            .Select(i => new { i.Id, i.Sku, i.Name, i.Unit })
            .SingleOrDefaultAsync(cancellationToken);
        if (item is null)
            return new SetOnHandResult(SetOnHandStatus.NotFound);

        if (item.Unit == UnitOfMeasure.Each && !decimal.IsInteger(onHand))
            return new SetOnHandResult(SetOnHandStatus.NotWhole);

        DateTimeOffset now = timeProvider.GetUtcNow();
        ProductStock? stock = await db.ProductStocks.SingleOrDefaultAsync(s => s.ProductId == productId, cancellationToken);
        if (stock is null)
        {
            stock = new ProductStock
            {
                ProductId = productId,
                OnHand = onHand,
                UpdatedAtUtc = now,
                UpdatedById = userId,
                Revision = 1
            };
            db.ProductStocks.Add(stock);
        }
        else
        {
            stock.OnHand = onHand;
            stock.UpdatedAtUtc = now;
            stock.UpdatedById = userId;
            stock.Revision++;
        }

        await db.SaveChangesAsync(cancellationToken);
        return new SetOnHandResult(
            SetOnHandStatus.Saved, await FindStockAsync(productId, cancellationToken));
    }

    public async Task<AddIncomingResult> AddIncomingAsync(
        Guid productId,
        decimal quantity,
        DateOnly expectedOn,
        string? note,
        string userId,
        CancellationToken cancellationToken = default)
    {
        var item = await db.CatalogItems.AsNoTracking()
            .Where(i => i.Id == productId)
            .Select(i => new { i.Id, i.Unit })
            .SingleOrDefaultAsync(cancellationToken);
        if (item is null)
            return new AddIncomingResult(AddIncomingStatus.NotFound);

        if (item.Unit == UnitOfMeasure.Each && !decimal.IsInteger(quantity))
            return new AddIncomingResult(AddIncomingStatus.NotWhole);

        DateTimeOffset now = timeProvider.GetUtcNow();
        string? cleanedNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        var delivery = new IncomingStock
        {
            ProductId = productId,
            Quantity = quantity,
            ExpectedOn = expectedOn,
            Note = cleanedNote,
            RecordedAtUtc = now,
            RecordedById = userId
        };
        db.IncomingStocks.Add(delivery);
        await db.SaveChangesAsync(cancellationToken);

        return new AddIncomingResult(
            AddIncomingStatus.Saved,
            new IncomingDelivery(
                delivery.Id, delivery.Quantity, item.Unit, delivery.ExpectedOn, delivery.Note, BusinessCalendar.ToLocal(now)));
    }

    public async Task<bool> RemoveIncomingAsync(
        Guid productId, int incomingId, CancellationToken cancellationToken = default)
    {
        IncomingStock? delivery = await db.IncomingStocks
            .SingleOrDefaultAsync(
                i => i.Id == incomingId && i.ProductId == productId && i.RemovedAtUtc == null,
                cancellationToken);
        if (delivery is null)
            return false;

        delivery.RemovedAtUtc = timeProvider.GetUtcNow();
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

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
                decimal remaining = qty - Math.Max(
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
                decimal outstanding = ordered.GetValueOrDefault((header.Id, productId)) -
                    Math.Max(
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

    /// <summary>
    ///     Returns products currently short across Accepted waiting orders, ordered by pressure: waiting-order count
    ///     descending, then oldest waiting age ascending.
    /// </summary>
    public async Task<IReadOnlyList<ShortProductSummary>> ReadShortProductsAsync(
        CancellationToken cancellationToken = default)
    {
        var shortProducts = await ReadShortfallsAsync(null, cancellationToken);
        return await DescribeShortfallsAsync(shortProducts, cancellationToken);
    }

    private async Task<List<ShortProductSummary>> ReadShortfallsAsync(
        Guid[]? productIds, CancellationToken cancellationToken)
    {
        var stocks = db.ProductStocks.AsNoTracking();
        var products = db.CatalogItems.AsNoTracking();
        if (productIds is not null)
        {
            stocks = stocks.Where(stock => productIds.Contains(stock.ProductId));
            products = products.Where(item => productIds.Contains(item.Id));
        }

        var tracked = await stocks
            .Select(s => new { s.ProductId, s.OnHand })
            .ToDictionaryAsync(s => s.ProductId, s => s.OnHand, cancellationToken);

        var candidates = await products
            .Where(item => tracked.Keys.Contains(item.Id) ||
                (item.MarkedAs == ProductAvailability.RunOut && item.RunOutQuantity != null))
            .Select(item => new
            {
                item.Id,
                item.Sku,
                item.Name,
                item.Unit,
                item.MarkedAs,
                item.RunOutQuantity,
                item.RunOutSinceUtc
            })
            .ToListAsync(cancellationToken);
        if (candidates.Count == 0)
            return [];

        Dictionary<Guid, UnitOfMeasure> productUnits = candidates.ToDictionary(c => c.Id, c => c.Unit);
        Dictionary<Guid, OutstandingSummary> outstanding = await ReadAcceptedOutstandingAsync(
            db, productUnits, cancellationToken);
        if (outstanding.Count == 0)
            return [];

        List<RunOutCandidate> untrackedRunOuts =
        [
            .. candidates
                .Where(c => !tracked.ContainsKey(c.Id) &&
                    c.MarkedAs == ProductAvailability.RunOut &&
                    c.RunOutQuantity != null &&
                    outstanding.ContainsKey(c.Id))
                .Select(c => new RunOutCandidate(c.Id, c.Unit, c.RunOutQuantity!.Value, c.RunOutSinceUtc))
        ];
        Dictionary<Guid, decimal> runOutOversold = await ReadRunOutOversoldAsync(db, untrackedRunOuts, cancellationToken);

        List<ShortProductSummary> shortProducts = [];
        foreach (var candidate in candidates)
        {
            if (!outstanding.TryGetValue(candidate.Id, out OutstandingSummary? summary) || summary.OrderCount == 0)
                continue;

            decimal onHand;
            if (tracked.TryGetValue(candidate.Id, out decimal recorded))
            {
                onHand = recorded;
            }
            else if (runOutOversold.TryGetValue(candidate.Id, out decimal oversold))
            {
                onHand = Math.Max(0m, summary.Total - oversold);
            }
            else
            {
                continue;
            }

            decimal shortBy = summary.Total - onHand;
            if (shortBy <= 0m)
                continue;

            shortProducts.Add(new ShortProductSummary(
                candidate.Id,
                candidate.Sku,
                candidate.Name,
                candidate.Unit,
                summary.Total,
                onHand,
                shortBy,
                summary.OrderCount,
                BusinessCalendar.ToLocal(summary.OldestWaitingAt),
                candidate.MarkedAs == ProductAvailability.RunOut));
        }

        return shortProducts;
    }

    private async Task<IReadOnlyList<ShortProductSummary>> DescribeShortfallsAsync(
        List<ShortProductSummary> shortProducts, CancellationToken cancellationToken)
    {
        if (shortProducts.Count == 0)
            return [];

        Guid[] shortIds = [.. shortProducts.Select(p => p.ProductId)];
        var incomingRows = await db.IncomingStocks.AsNoTracking()
            .Where(i => shortIds.Contains(i.ProductId) && i.RemovedAtUtc == null)
            .Select(i => new { i.ProductId, i.Quantity, i.ExpectedOn })
            .ToListAsync(cancellationToken);
        Dictionary<Guid, (decimal Total, DateOnly NextOn)> incomingByProduct = [];
        foreach (var row in incomingRows)
        {
            if (incomingByProduct.TryGetValue(row.ProductId, out var current))
            {
                DateOnly nextOn = row.ExpectedOn < current.NextOn ? row.ExpectedOn : current.NextOn;
                incomingByProduct[row.ProductId] = (current.Total + row.Quantity, nextOn);
            }
            else
            {
                incomingByProduct[row.ProductId] = (row.Quantity, row.ExpectedOn);
            }
        }

        Dictionary<Guid, DateTimeOffset> draftsByProduct = await db.AllocationDrafts.AsNoTracking()
            .Where(d => shortIds.Contains(d.ProductId))
            .ToDictionaryAsync(d => d.ProductId, d => d.SavedAtUtc, cancellationToken);

        return
        [
            .. shortProducts
                .Select(p =>
                {
                    ShortProductSummary updated = incomingByProduct.TryGetValue(p.ProductId, out var incoming)
                        ? p with { IncomingTotal = incoming.Total, NextIncomingOn = incoming.NextOn }
                        : p;
                    return draftsByProduct.TryGetValue(p.ProductId, out DateTimeOffset savedAt)
                        ? updated with { HasDraft = true, DraftSavedAt = BusinessCalendar.ToLocal(savedAt) }
                        : updated;
                })
                .OrderByDescending(p => p.WaitingOrderCount)
                .ThenBy(p => p.OldestWaitingAt)
                .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(p => p.Sku, StringComparer.Ordinal)
        ];
    }

    /// <summary>
    ///     Reads live shortfall annotations for one order. On Accepted orders, only products with Outstanding quantity
    ///     remaining on this order are returned (with IsRouted = true). On Pending or Held orders, compares combined open
    ///     demand against recorded OnHand stock (with IsRouted = false).
    /// </summary>
    public static async Task<IReadOnlyList<StockShortfallProduct>> ReadOrderShortfallsAsync(
        OrderingDbContext db,
        int orderId,
        LocationOrderState state,
        IReadOnlyList<OrderLineDemand> orderLines,
        ILookup<Guid, LineDespatch> despatches,
        CancellationToken cancellationToken = default)
    {
        if (state is not (LocationOrderState.Pending or LocationOrderState.Held or LocationOrderState.Accepted) ||
            orderLines.Count == 0)
            return [];

        var matchingProducts = orderLines
            .Where(line => line.Unit == line.ProductUnit)
            .GroupBy(line => line.ProductId)
            .Select(group =>
            {
                OrderLineDemand first = group.First();
                decimal ordered = group.Sum(line => line.Quantity);
                return new { first.ProductId, first.Sku, first.Name, first.ProductUnit, first.MarkedAs, Ordered = ordered };
            })
            .ToList();
        if (matchingProducts.Count == 0)
            return [];

        if (state == LocationOrderState.Accepted)
        {
            Dictionary<(int OrderId, Guid ProductId), decimal> released =
                await ReadReleasedAsync(db, [orderId], null, cancellationToken);
            matchingProducts =
            [
                .. matchingProducts.Where(p =>
                    p.Ordered - Math.Max(
                        despatches[p.ProductId].Sum(d => d.Quantity),
                        released.GetValueOrDefault((orderId, p.ProductId))) > 0m)
            ];
            if (matchingProducts.Count == 0)
                return [];
        }

        Guid[] candidateIds = [.. matchingProducts.Select(p => p.ProductId)];
        Dictionary<Guid, decimal> tracked = await db.ProductStocks.AsNoTracking()
            .Where(s => candidateIds.Contains(s.ProductId))
            .ToDictionaryAsync(s => s.ProductId, s => s.OnHand, cancellationToken);

        List<RunOutCandidate> untrackedRunOuts = [];
        if (state == LocationOrderState.Accepted)
        {
            Guid[] untrackedRunOutIds =
            [
                .. matchingProducts
                    .Where(p => !tracked.ContainsKey(p.ProductId) && p.MarkedAs == ProductAvailability.RunOut)
                    .Select(p => p.ProductId)
            ];
            if (untrackedRunOutIds.Length > 0)
            {
                var runOutMeta = await db.CatalogItems.AsNoTracking()
                    .Where(i => untrackedRunOutIds.Contains(i.Id) && i.RunOutQuantity != null)
                    .Select(i => new { i.Id, i.Unit, i.RunOutQuantity, i.RunOutSinceUtc })
                    .ToListAsync(cancellationToken);
                untrackedRunOuts =
                [
                    .. runOutMeta.Select(m => new RunOutCandidate(m.Id, m.Unit, m.RunOutQuantity!.Value, m.RunOutSinceUtc))
                ];
            }
        }

        Dictionary<Guid, UnitOfMeasure> neededUnits = matchingProducts
            .Where(p => tracked.ContainsKey(p.ProductId) || untrackedRunOuts.Any(r => r.ProductId == p.ProductId))
            .ToDictionary(p => p.ProductId, p => p.ProductUnit);
        if (neededUnits.Count == 0)
            return [];

        Dictionary<Guid, OutstandingSummary> acceptedOutstanding = await ReadAcceptedOutstandingAsync(
            db, neededUnits, cancellationToken);

        List<StockShortfallProduct> shortfalls = [];
        if (state == LocationOrderState.Accepted)
        {
            Dictionary<Guid, decimal> runOutOversold = await ReadRunOutOversoldAsync(
                db, untrackedRunOuts, cancellationToken);
            foreach (var product in matchingProducts)
            {
                if (!acceptedOutstanding.TryGetValue(product.ProductId, out OutstandingSummary? summary) ||
                    summary.Total <= 0m)
                    continue;

                decimal onHand;
                if (tracked.TryGetValue(product.ProductId, out decimal recorded))
                {
                    onHand = recorded;
                }
                else if (runOutOversold.TryGetValue(product.ProductId, out decimal oversold))
                {
                    onHand = Math.Max(0m, summary.Total - oversold);
                }
                else
                {
                    continue;
                }

                decimal shortBy = summary.Total - onHand;
                if (shortBy <= 0m)
                    continue;

                shortfalls.Add(new StockShortfallProduct(
                    product.ProductId, product.Sku, product.Name, shortBy, summary.Total, onHand, product.ProductUnit,
                    IsRouted: true));
            }
        }
        else
        {
            Guid[] trackedIds = [.. tracked.Keys];
            var openLines = await db.LocationOrders.AsNoTracking()
                .Where(order => order.State == LocationOrderState.Pending || order.State == LocationOrderState.Held)
                .SelectMany(
                    order => order.Lines.Where(line => trackedIds.Contains(line.ProductId)),
                    (_, line) => new { line.ProductId, line.Unit, line.Quantity })
                .ToListAsync(cancellationToken);

            Dictionary<Guid, decimal> openPendingHeld = [];
            foreach (var line in openLines)
            {
                if (!neededUnits.TryGetValue(line.ProductId, out UnitOfMeasure unit) || line.Unit != unit)
                    continue;

                openPendingHeld[line.ProductId] = openPendingHeld.GetValueOrDefault(line.ProductId) + line.Quantity;
            }

            foreach (var product in matchingProducts)
            {
                if (!tracked.TryGetValue(product.ProductId, out decimal onHand))
                    continue;

                decimal demand = (acceptedOutstanding.TryGetValue(product.ProductId, out OutstandingSummary? summary)
                    ? summary.Total
                    : 0m) + openPendingHeld.GetValueOrDefault(product.ProductId);
                decimal shortBy = demand - onHand;
                if (shortBy <= 0m)
                    continue;

                shortfalls.Add(new StockShortfallProduct(
                    product.ProductId, product.Sku, product.Name, shortBy, demand, onHand, product.ProductUnit,
                    IsRouted: false));
            }
        }

        return
        [
            .. shortfalls
                .OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(s => s.Sku, StringComparer.Ordinal)
        ];
    }

    private static async Task<Dictionary<Guid, OutstandingSummary>> ReadAcceptedOutstandingAsync(
        OrderingDbContext db,
        IReadOnlyDictionary<Guid, UnitOfMeasure> productUnits,
        CancellationToken cancellationToken)
    {
        if (productUnits.Count == 0)
            return [];

        Guid[] ids = [.. productUnits.Keys];
        var orderedRows = await db.LocationOrders.AsNoTracking()
            .Where(order => order.State == LocationOrderState.Accepted &&
                order.Despatched != DespatchProgress.All &&
                order.Lines.Any(line => ids.Contains(line.ProductId)))
            .SelectMany(
                order => order.Lines.Where(line => ids.Contains(line.ProductId)),
                (order, line) => new
                {
                    order.Id,
                    line.ProductId,
                    line.Unit,
                    line.Quantity,
                    WaitingAt = order.AcceptedAtUtc ?? order.SubmittedAtUtc ?? order.CapturedAtUtc
                })
            .ToListAsync(cancellationToken);

        var matching = orderedRows
            .Where(row => productUnits.TryGetValue(row.ProductId, out UnitOfMeasure unit) && row.Unit == unit)
            .ToList();
        if (matching.Count == 0)
            return [];

        int[] orderIds = [.. matching.Select(r => r.Id).Distinct()];
        var despatchRows = await db.Despatches.AsNoTracking()
            .Where(despatch => orderIds.Contains(despatch.OrderId))
            .SelectMany(
                despatch => despatch.Lines.Where(line => ids.Contains(line.ProductId)),
                (despatch, line) => new { despatch.OrderId, line.ProductId, line.Quantity })
            .ToListAsync(cancellationToken);

        Dictionary<(int OrderId, Guid ProductId), decimal> despatched = [];
        foreach (var row in despatchRows)
        {
            var key = (row.OrderId, row.ProductId);
            despatched[key] = despatched.GetValueOrDefault(key) + row.Quantity;
        }

        Dictionary<(int OrderId, Guid ProductId), decimal> released =
            await ReadReleasedAsync(db, orderIds, ids, cancellationToken);

        Dictionary<(int OrderId, Guid ProductId), (decimal Ordered, DateTimeOffset WaitingAt)> perOrderProduct = [];
        foreach (var row in matching)
        {
            var key = (row.Id, row.ProductId);
            if (perOrderProduct.TryGetValue(key, out var existing))
                perOrderProduct[key] = (existing.Ordered + row.Quantity, existing.WaitingAt);
            else
                perOrderProduct[key] = (row.Quantity, row.WaitingAt);
        }

        Dictionary<Guid, (decimal Total, int OrderCount, DateTimeOffset Oldest)> totals = [];
        foreach (var ((orderId, productId), (ordered, waitingAt)) in perOrderProduct)
        {
            decimal outstanding = ordered - Math.Max(
                despatched.GetValueOrDefault((orderId, productId)),
                released.GetValueOrDefault((orderId, productId)));
            if (outstanding <= 0m)
                continue;

            if (totals.TryGetValue(productId, out var current))
            {
                DateTimeOffset oldest = waitingAt < current.Oldest ? waitingAt : current.Oldest;
                totals[productId] = (current.Total + outstanding, current.OrderCount + 1, oldest);
            }
            else
            {
                totals[productId] = (outstanding, 1, waitingAt);
            }
        }

        return totals.ToDictionary(
            pair => pair.Key,
            pair => new OutstandingSummary(pair.Value.Total, pair.Value.OrderCount, pair.Value.Oldest));
    }

    private static async Task<Dictionary<Guid, decimal>> ReadRunOutOversoldAsync(
        OrderingDbContext db,
        IReadOnlyList<RunOutCandidate> runOuts,
        CancellationToken cancellationToken)
    {
        if (runOuts.Count == 0)
            return [];

        Dictionary<Guid, RunOutCandidate> byId = runOuts.ToDictionary(r => r.ProductId);
        Guid[] ids = [.. byId.Keys];

        var acceptedLines = await db.LocationOrders.AsNoTracking()
            .Where(order => order.State == LocationOrderState.Accepted)
            .SelectMany(
                order => order.Lines.Where(line =>
                    ids.Contains(line.ProductId) && line.Quantity > line.QuantityBeforeRunOut),
                (_, line) => new { line.ProductId, line.Unit, line.Quantity, line.QuantityBeforeRunOut })
            .ToListAsync(cancellationToken);

        var publicOrders = await db.Orders.AsNoTracking()
            .Where(order => ids.Contains(order.CatalogItemId))
            .Select(order => new { order.CatalogItemId, order.Unit, order.Quantity, order.CreatedAtUtc })
            .ToListAsync(cancellationToken);

        Dictionary<Guid, decimal> demand = [];
        foreach (var line in acceptedLines)
        {
            RunOutCandidate candidate = byId[line.ProductId];
            if (line.Unit != candidate.Unit)
                continue;

            demand[line.ProductId] = demand.GetValueOrDefault(line.ProductId) + (line.Quantity - line.QuantityBeforeRunOut);
        }

        foreach (var order in publicOrders)
        {
            RunOutCandidate candidate = byId[order.CatalogItemId];
            if (order.Unit != candidate.Unit || candidate.RunOutSinceUtc is not { } since || order.CreatedAtUtc < since)
                continue;

            demand[order.CatalogItemId] = demand.GetValueOrDefault(order.CatalogItemId) + order.Quantity;
        }

        Dictionary<Guid, decimal> oversold = [];
        foreach (RunOutCandidate candidate in runOuts)
        {
            decimal excess = demand.GetValueOrDefault(candidate.ProductId) - candidate.RunOutQuantity;
            if (excess > 0m)
                oversold[candidate.ProductId] = excess;
        }

        return oversold;
    }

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

        Dictionary<int, decimal> requested = entries
            .GroupBy(e => e.OrderId)
            .ToDictionary(g => g.Key, g => g.Sum(e => e.Quantity));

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

    public async Task<SaveDraftResult> SaveDraftAsync(
        Guid productId,
        string userId,
        IReadOnlyCollection<ReleaseAllocationEntry> entries,
        IReadOnlyCollection<int>? includeIncomingIds = null,
        CancellationToken cancellationToken = default)
    {
        var item = await db.CatalogItems.AsNoTracking()
            .Where(i => i.Id == productId)
            .Select(i => new { i.Id, i.Unit })
            .SingleOrDefaultAsync(cancellationToken);
        if (item is null)
            return new SaveDraftResult(SaveDraftStatus.NotFound);

        if (item.Unit == UnitOfMeasure.Each && entries.Any(e => !decimal.IsInteger(e.Quantity)))
            return new SaveDraftResult(
                SaveDraftStatus.NotWhole, ErrorMessage: "Enter a whole number for a product sold as Each.");

        AllocationView view = (await LoadAllocationAsync(
            productId, includeIncomingIds, ignoreDraft: true, rankBlockers: false, cancellationToken))!;
        Dictionary<int, decimal> requested = entries
            .GroupBy(e => e.OrderId)
            .ToDictionary(g => g.Key, g => g.Sum(e => e.Quantity));
        Dictionary<int, decimal> waitingByOrder = view.Orders.ToDictionary(o => o.OrderId, o => o.Outstanding);

        foreach (var (orderId, qty) in requested)
        {
            if (qty > waitingByOrder.GetValueOrDefault(orderId))
                return new SaveDraftResult(
                    SaveDraftStatus.ExceedsWaiting,
                    ErrorMessage: $"Order {orderId} cannot have more than its current waiting quantity allocated.");
        }

        DateTimeOffset now = timeProvider.GetUtcNow();
        AllocationDraft? draft = await db.AllocationDrafts
            .Include(d => d.Lines)
            .Include(d => d.IncludedIncoming)
            .AsSplitQuery()
            .SingleOrDefaultAsync(d => d.ProductId == productId, cancellationToken);
        if (draft is null)
        {
            draft = new AllocationDraft
            {
                ProductId = productId,
                SavedAtUtc = now,
                SavedById = userId,
                Revision = 1
            };
            db.AllocationDrafts.Add(draft);
        }
        else
        {
            draft.SavedAtUtc = now;
            draft.SavedById = userId;
            draft.Revision++;
            draft.Lines.Clear();
            draft.IncludedIncoming.Clear();
        }

        foreach (AllocationWaitingOrder order in view.Orders)
        {
            draft.Lines.Add(new AllocationDraftLine
            {
                ProductId = productId,
                OrderId = order.OrderId,
                AllocatedQuantity = requested.GetValueOrDefault(order.OrderId)
            });
        }

        foreach (int incomingId in view.IncludedIncomingIds)
        {
            draft.IncludedIncoming.Add(new AllocationDraftIncoming
            {
                ProductId = productId,
                IncomingStockId = incomingId
            });
        }

        await db.SaveChangesAsync(cancellationToken);
        return new SaveDraftResult(
            SaveDraftStatus.Saved,
            new SavedAllocationDraft(productId, BusinessCalendar.ToLocal(now), draft.Revision));
    }

    public async Task<bool> DiscardDraftAsync(Guid productId, CancellationToken cancellationToken = default)
    {
        bool exists = await db.CatalogItems.AsNoTracking().AnyAsync(i => i.Id == productId, cancellationToken);
        if (!exists)
            return false;

        AllocationDraft? draft = await db.AllocationDrafts
            .SingleOrDefaultAsync(d => d.ProductId == productId, cancellationToken);
        if (draft is not null)
        {
            db.AllocationDrafts.Remove(draft);
            await db.SaveChangesAsync(cancellationToken);
        }

        return true;
    }

    public static async Task<Dictionary<Guid, decimal>> ReadOrderWarehouseReleasesAsync(
        OrderingDbContext db,
        int orderId,
        ILookup<Guid, LineDespatch> despatches,
        CancellationToken cancellationToken = default)
    {
        var rows = await (
                from line in db.AllocationReleaseLines.AsNoTracking()
                join release in db.AllocationReleases.AsNoTracking() on line.ReleaseId equals release.Id
                where line.OrderId == orderId
                select new { release.ProductId, line.ReleasedQuantity })
            .ToListAsync(cancellationToken);
        if (rows.Count == 0)
            return [];

        Dictionary<Guid, decimal> unshipped = [];
        foreach (var group in rows.GroupBy(r => r.ProductId))
        {
            decimal released = group.Sum(r => r.ReleasedQuantity);
            decimal shipped = despatches[group.Key].Sum(d => d.Quantity);
            decimal queued = released - shipped;
            if (queued > 0m)
                unshipped[group.Key] = queued;
        }

        return unshipped;
    }

    private static async Task<Dictionary<(int OrderId, Guid ProductId), decimal>> ReadReleasedAsync(
        OrderingDbContext db,
        IReadOnlyCollection<int> orderIds,
        IReadOnlyCollection<Guid>? productIds,
        CancellationToken cancellationToken)
    {
        if (orderIds.Count == 0)
            return [];

        var query =
            from line in db.AllocationReleaseLines.AsNoTracking()
            join release in db.AllocationReleases.AsNoTracking() on line.ReleaseId equals release.Id
            where orderIds.Contains(line.OrderId)
            select new { line.OrderId, release.ProductId, line.ReleasedQuantity };
        if (productIds is { Count: > 0 })
            query = query.Where(x => productIds.Contains(x.ProductId));

        var rows = await query.ToListAsync(cancellationToken);
        Dictionary<(int OrderId, Guid ProductId), decimal> totals = [];
        foreach (var row in rows)
        {
            var key = (row.OrderId, row.ProductId);
            totals[key] = totals.GetValueOrDefault(key) + row.ReleasedQuantity;
        }

        return totals;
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
