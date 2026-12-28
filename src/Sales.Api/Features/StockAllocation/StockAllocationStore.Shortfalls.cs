using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.StockAllocation;

internal sealed partial class StockAllocationStore
{
    private sealed record OutstandingSummary(decimal Total, int OrderCount, DateTimeOffset OldestWaitingAt);

    private sealed record RunOutCandidate(
        Guid ProductId, UnitOfMeasure Unit, decimal RunOutQuantity, DateTimeOffset? RunOutSinceUtc);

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
                    Outstanding(p.Ordered,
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
            decimal outstanding = Outstanding(ordered,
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
}
