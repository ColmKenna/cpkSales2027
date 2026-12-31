using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.StockAllocation;

/// <summary>Computes live stock shortfalls across Accepted orders and open-demand previews for Pending/Held orders.</summary>
internal sealed class StockShortfallQueryService(OrderingDbContext db)
{
    /// <summary>
    ///     How many products a query names at most. SQL Server looks up each named product on each waiting order, which takes
    ///     seconds for a whole product list. Reading what all those orders wait for takes a few milliseconds.
    /// </summary>
    internal const int MaxNamedProducts = 50;

    private sealed record ShortfallCandidate(
        Guid Id, string Sku, string Name, UnitOfMeasure Unit, ProductAvailability MarkedAs,
        decimal? RunOutQuantity, DateTimeOffset? RunOutSinceUtc);

    private sealed record OrderProductDemand(
        Guid ProductId, string Sku, string Name, UnitOfMeasure ProductUnit, ProductAvailability MarkedAs, decimal Ordered);

    private sealed record OrderedLineRow(
        int OrderId, Guid ProductId, decimal Quantity, DateTimeOffset WaitingAt);

    public async Task<IReadOnlyList<ShortProductSummary>> ReadShortProductsAsync(CancellationToken cancellationToken = default) =>
        await DescribeShortfallsAsync(await ReadShortfallsAsync(null, cancellationToken), cancellationToken);

    internal async Task<List<ShortProductSummary>> ReadShortfallsAsync(Guid[]? productIds, CancellationToken cancellationToken)
    {
        (Dictionary<Guid, decimal> tracked, List<ShortfallCandidate> candidates) =
            await LoadShortfallCandidatesAsync(productIds, cancellationToken);
        if (candidates.Count == 0)
            return [];

        Dictionary<Guid, OutstandingSummary> outstanding = await ReadAcceptedOutstandingAsync(
            db, candidates.ToDictionary(c => c.Id, c => c.Unit), cancellationToken);
        if (outstanding.Count == 0)
            return [];

        List<RunOutCandidate> untrackedRunOuts =
        [
            .. candidates
                .Where(c => !tracked.ContainsKey(c.Id) && c.MarkedAs == ProductAvailability.RunOut &&
                    c.RunOutQuantity != null && outstanding.ContainsKey(c.Id))
                .Select(c => new RunOutCandidate(c.Id, c.Unit, c.RunOutQuantity!.Value, c.RunOutSinceUtc))
        ];
        Dictionary<Guid, decimal> runOutOversold = await ReadRunOutOversoldAsync(db, untrackedRunOuts, cancellationToken);
        return BuildShortfallSummaries(candidates, tracked, outstanding, runOutOversold);
    }

    private async Task<(Dictionary<Guid, decimal> Tracked, List<ShortfallCandidate> Candidates)> LoadShortfallCandidatesAsync(
        Guid[]? productIds, CancellationToken cancellationToken)
    {
        var stocks = db.ProductStocks.AsNoTracking();
        var products = db.CatalogItems.AsNoTracking();
        if (productIds is not null)
        {
            stocks = stocks.Where(stock => productIds.Contains(stock.ProductId));
            products = products.Where(item => productIds.Contains(item.Id));
        }

        Dictionary<Guid, decimal> tracked = await stocks.ToDictionaryAsync(s => s.ProductId, s => s.OnHand, cancellationToken);
        List<ShortfallCandidate> candidates = await products
            .Where(item => tracked.Keys.Contains(item.Id) ||
                (item.MarkedAs == ProductAvailability.RunOut && item.RunOutQuantity != null))
            .Select(item => new ShortfallCandidate(
                item.Id, item.Sku, item.Name, item.Unit, item.MarkedAs, item.RunOutQuantity, item.RunOutSinceUtc))
            .ToListAsync(cancellationToken);
        return (tracked, candidates);
    }

    private static List<ShortProductSummary> BuildShortfallSummaries(
        List<ShortfallCandidate> candidates,
        Dictionary<Guid, decimal> tracked,
        Dictionary<Guid, OutstandingSummary> outstanding,
        Dictionary<Guid, decimal> runOutOversold)
    {
        List<ShortProductSummary> shortProducts = [];
        foreach (ShortfallCandidate candidate in candidates)
        {
            if (!outstanding.TryGetValue(candidate.Id, out OutstandingSummary? summary) || summary.OrderCount == 0)
                continue;
            decimal? recorded = tracked.TryGetValue(candidate.Id, out decimal r) ? r : null;
            decimal? oversold = runOutOversold.TryGetValue(candidate.Id, out decimal o) ? o : null;
            if (!StockQuantityCalculator.TryResolveEffectiveOnHand(summary.Total, recorded, oversold, out decimal onHand))
                continue;

            decimal shortBy = summary.Total - onHand;
            if (shortBy > 0m)
                shortProducts.Add(new ShortProductSummary(
                    candidate.Id, candidate.Sku, candidate.Name, candidate.Unit, summary.Total, onHand, shortBy,
                    summary.OrderCount, BusinessCalendar.ToLocal(summary.OldestWaitingAt),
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
        Dictionary<Guid, (decimal Total, DateOnly NextOn)> incomingByProduct = await ReadIncomingTotalsAsync(shortIds, cancellationToken);
        Dictionary<Guid, DateTimeOffset> draftsByProduct = await db.AllocationDrafts.AsNoTracking()
            .Where(d => shortIds.Contains(d.ProductId))
            .ToDictionaryAsync(d => d.ProductId, d => d.SavedAtUtc, cancellationToken);

        return
        [
            .. shortProducts
                .Select(p => EnrichSummary(p, incomingByProduct, draftsByProduct))
                .OrderByDescending(p => p.WaitingOrderCount)
                .ThenBy(p => p.OldestWaitingAt)
                .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(p => p.Sku, StringComparer.Ordinal)
        ];
    }

    private async Task<Dictionary<Guid, (decimal Total, DateOnly NextOn)>> ReadIncomingTotalsAsync(
        Guid[] shortIds, CancellationToken cancellationToken)
    {
        var rows = await db.IncomingStocks.AsNoTracking()
            .Where(i => shortIds.Contains(i.ProductId) && i.RemovedAtUtc == null)
            .Select(i => new { i.ProductId, i.Quantity, i.ExpectedOn })
            .ToListAsync(cancellationToken);
        Dictionary<Guid, (decimal Total, DateOnly NextOn)> result = [];
        foreach (var row in rows)
            result[row.ProductId] = result.TryGetValue(row.ProductId, out var current)
                ? (current.Total + row.Quantity, row.ExpectedOn < current.NextOn ? row.ExpectedOn : current.NextOn)
                : (row.Quantity, row.ExpectedOn);
        return result;
    }

    private static ShortProductSummary EnrichSummary(
        ShortProductSummary product,
        Dictionary<Guid, (decimal Total, DateOnly NextOn)> incomingByProduct,
        Dictionary<Guid, DateTimeOffset> draftsByProduct)
    {
        ShortProductSummary updated = incomingByProduct.TryGetValue(product.ProductId, out var incoming)
            ? product with { IncomingTotal = incoming.Total, NextIncomingOn = incoming.NextOn }
            : product;
        return draftsByProduct.TryGetValue(product.ProductId, out DateTimeOffset savedAt)
            ? updated with { HasDraft = true, DraftSavedAt = BusinessCalendar.ToLocal(savedAt) }
            : updated;
    }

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

        List<OrderProductDemand> matching = AggregateOrderLineDemand(orderLines);
        if (matching.Count == 0)
            return [];
        if (state == LocationOrderState.Accepted &&
            (matching = await FilterAcceptedWaitingDemandAsync(db, orderId, matching, despatches, cancellationToken)).Count == 0)
            return [];

        Guid[] candidateIds = [.. matching.Select(p => p.ProductId)];
        Dictionary<Guid, decimal> tracked = await db.ProductStocks.AsNoTracking()
            .Where(s => candidateIds.Contains(s.ProductId))
            .ToDictionaryAsync(s => s.ProductId, s => s.OnHand, cancellationToken);
        List<RunOutCandidate> untrackedRunOuts = state == LocationOrderState.Accepted
            ? await ReadUntrackedRunOutsAsync(db, matching, tracked, cancellationToken)
            : [];
        Dictionary<Guid, UnitOfMeasure> neededUnits = matching
            .Where(p => tracked.ContainsKey(p.ProductId) || untrackedRunOuts.Any(r => r.ProductId == p.ProductId))
            .ToDictionary(p => p.ProductId, p => p.ProductUnit);
        if (neededUnits.Count == 0)
            return [];

        Dictionary<Guid, OutstandingSummary> accepted = await ReadAcceptedOutstandingAsync(db, neededUnits, cancellationToken);
        List<StockShortfallProduct> shortfalls = state == LocationOrderState.Accepted
            ? await BuildAcceptedOrderShortfallsAsync(db, matching, tracked, untrackedRunOuts, accepted, cancellationToken)
            : await BuildPendingOrderShortfallsAsync(db, matching, tracked, neededUnits, accepted, cancellationToken);
        return [.. shortfalls.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ThenBy(s => s.Sku, StringComparer.Ordinal)];
    }

    private static List<OrderProductDemand> AggregateOrderLineDemand(IReadOnlyList<OrderLineDemand> orderLines) =>
    [
        .. orderLines.Where(line => line.Unit == line.ProductUnit).GroupBy(line => line.ProductId)
            .Select(group =>
            {
                OrderLineDemand first = group.First();
                return new OrderProductDemand(
                    first.ProductId, first.Sku, first.Name, first.ProductUnit, first.MarkedAs, group.Sum(l => l.Quantity));
            })
    ];

    private static async Task<List<OrderProductDemand>> FilterAcceptedWaitingDemandAsync(
        OrderingDbContext db, int orderId, List<OrderProductDemand> matching,
        ILookup<Guid, LineDespatch> despatches, CancellationToken cancellationToken)
    {
        Dictionary<(int OrderId, Guid ProductId), decimal> released =
            await StockQuantityCalculator.ReadReleasedAsync(db, [orderId], null, cancellationToken);
        return
        [
            .. matching.Where(p => StockQuantityCalculator.Outstanding(
                p.Ordered, despatches[p.ProductId].Sum(d => d.Quantity), released.GetValueOrDefault((orderId, p.ProductId))) > 0m)
        ];
    }

    private static async Task<List<RunOutCandidate>> ReadUntrackedRunOutsAsync(
        OrderingDbContext db, List<OrderProductDemand> matching,
        Dictionary<Guid, decimal> tracked, CancellationToken cancellationToken)
    {
        Guid[] ids = [.. matching.Where(p => !tracked.ContainsKey(p.ProductId) && p.MarkedAs == ProductAvailability.RunOut).Select(p => p.ProductId)];
        if (ids.Length == 0)
            return [];

        return await db.CatalogItems.AsNoTracking()
            .Where(i => ids.Contains(i.Id) && i.RunOutQuantity != null)
            .Select(i => new RunOutCandidate(i.Id, i.Unit, i.RunOutQuantity!.Value, i.RunOutSinceUtc))
            .ToListAsync(cancellationToken);
    }

    private static async Task<List<StockShortfallProduct>> BuildAcceptedOrderShortfallsAsync(
        OrderingDbContext db, List<OrderProductDemand> matching, Dictionary<Guid, decimal> tracked,
        List<RunOutCandidate> untrackedRunOuts, Dictionary<Guid, OutstandingSummary> accepted, CancellationToken cancellationToken)
    {
        Dictionary<Guid, decimal> runOutOversold = await ReadRunOutOversoldAsync(db, untrackedRunOuts, cancellationToken);
        List<StockShortfallProduct> shortfalls = [];
        foreach (OrderProductDemand product in matching)
        {
            if (!accepted.TryGetValue(product.ProductId, out OutstandingSummary? summary) || summary.Total <= 0m)
                continue;
            decimal? recorded = tracked.TryGetValue(product.ProductId, out decimal r) ? r : null;
            decimal? oversold = runOutOversold.TryGetValue(product.ProductId, out decimal o) ? o : null;
            if (!StockQuantityCalculator.TryResolveEffectiveOnHand(summary.Total, recorded, oversold, out decimal onHand))
                continue;
            decimal shortBy = summary.Total - onHand;
            if (shortBy > 0m)
                shortfalls.Add(new StockShortfallProduct(
                    product.ProductId, product.Sku, product.Name, shortBy, summary.Total, onHand, product.ProductUnit, IsRouted: true));
        }

        return shortfalls;
    }

    private static async Task<List<StockShortfallProduct>> BuildPendingOrderShortfallsAsync(
        OrderingDbContext db, List<OrderProductDemand> matching, Dictionary<Guid, decimal> tracked,
        Dictionary<Guid, UnitOfMeasure> neededUnits, Dictionary<Guid, OutstandingSummary> accepted, CancellationToken cancellationToken)
    {
        Guid[] trackedIds = [.. tracked.Keys];
        var openLines = await db.LocationOrders.AsNoTracking()
            .Where(order => order.State == LocationOrderState.Pending || order.State == LocationOrderState.Held)
            .SelectMany(order => order.Lines.Where(line => trackedIds.Contains(line.ProductId)),
                (_, line) => new { line.ProductId, line.Unit, line.Quantity })
            .ToListAsync(cancellationToken);
        Dictionary<Guid, decimal> openPendingHeld = [];
        foreach (var line in openLines)
            if (neededUnits.TryGetValue(line.ProductId, out UnitOfMeasure unit) && line.Unit == unit)
                openPendingHeld[line.ProductId] = openPendingHeld.GetValueOrDefault(line.ProductId) + line.Quantity;

        List<StockShortfallProduct> shortfalls = [];
        foreach (OrderProductDemand product in matching)
        {
            if (!tracked.TryGetValue(product.ProductId, out decimal onHand))
                continue;
            decimal demand = (accepted.TryGetValue(product.ProductId, out OutstandingSummary? summary) ? summary.Total : 0m) +
                openPendingHeld.GetValueOrDefault(product.ProductId);
            if (demand - onHand > 0m)
                shortfalls.Add(new StockShortfallProduct(
                    product.ProductId, product.Sku, product.Name, demand - onHand, demand, onHand, product.ProductUnit, IsRouted: false));
        }

        return shortfalls;
    }

    internal static async Task<Dictionary<Guid, OutstandingSummary>> ReadAcceptedOutstandingAsync(
        OrderingDbContext db, IReadOnlyDictionary<Guid, UnitOfMeasure> productUnits, CancellationToken cancellationToken)
    {
        if (productUnits.Count == 0)
            return [];

        Guid[]? named = productUnits.Count <= MaxNamedProducts ? [.. productUnits.Keys] : null;
        IQueryable<LocationOrder> waiting = db.LocationOrders.AsNoTracking()
            .Where(order => order.State == LocationOrderState.Accepted && order.Despatched != DespatchProgress.All);

        // What left comes first. An order whose last goods leave between the reads is then missing from the lines, and
        // does not look as if nothing had left.
        Dictionary<(int OrderId, Guid ProductId), decimal> despatched =
            await ReadDespatchedMapAsync(db, waiting, named, cancellationToken);
        Dictionary<(int OrderId, Guid ProductId), decimal> released =
            await StockQuantityCalculator.ReadReleasedAsync(db, waiting, named, cancellationToken);

        var lines = waiting.SelectMany(order => order.Lines, (order, line) => new
        {
            order.Id,
            line.ProductId,
            line.Unit,
            line.Quantity,
            WaitingAt = order.AcceptedAtUtc ?? order.SubmittedAtUtc ?? order.CapturedAtUtc
        });
        if (named is not null)
            lines = lines.Where(line => named.Contains(line.ProductId));
        List<OrderedLineRow> matching =
        [
            .. (await lines.ToListAsync(cancellationToken))
                .Where(line => productUnits.TryGetValue(line.ProductId, out UnitOfMeasure unit) && line.Unit == unit)
                .Select(line => new OrderedLineRow(line.Id, line.ProductId, line.Quantity, line.WaitingAt))
        ];
        return SummarizeOutstandingByProduct(AggregateOrderedByOrderProduct(matching), despatched, released);
    }

    private static async Task<Dictionary<(int OrderId, Guid ProductId), decimal>> ReadDespatchedMapAsync(
        OrderingDbContext db, IQueryable<LocationOrder> orders, Guid[]? named, CancellationToken cancellationToken)
    {
        var lines = db.Despatches.AsNoTracking()
            .Where(despatch => orders.Any(order => order.Id == despatch.OrderId))
            .SelectMany(despatch => despatch.Lines, (despatch, line) => new { despatch.OrderId, line.ProductId, line.Quantity });
        if (named is not null)
            lines = lines.Where(line => named.Contains(line.ProductId));
        var rows = await lines.ToListAsync(cancellationToken);
        Dictionary<(int OrderId, Guid ProductId), decimal> despatched = [];
        foreach (var row in rows)
            despatched[(row.OrderId, row.ProductId)] = despatched.GetValueOrDefault((row.OrderId, row.ProductId)) + row.Quantity;
        return despatched;
    }

    private static Dictionary<(int OrderId, Guid ProductId), (decimal Ordered, DateTimeOffset WaitingAt)> AggregateOrderedByOrderProduct(
        List<OrderedLineRow> matching)
    {
        Dictionary<(int OrderId, Guid ProductId), (decimal Ordered, DateTimeOffset WaitingAt)> perOrderProduct = [];
        foreach (OrderedLineRow row in matching)
        {
            var key = (row.OrderId, row.ProductId);
            perOrderProduct[key] = perOrderProduct.TryGetValue(key, out var existing)
                ? (existing.Ordered + row.Quantity, existing.WaitingAt)
                : (row.Quantity, row.WaitingAt);
        }

        return perOrderProduct;
    }

    private static Dictionary<Guid, OutstandingSummary> SummarizeOutstandingByProduct(
        Dictionary<(int OrderId, Guid ProductId), (decimal Ordered, DateTimeOffset WaitingAt)> perOrderProduct,
        Dictionary<(int OrderId, Guid ProductId), decimal> despatched,
        Dictionary<(int OrderId, Guid ProductId), decimal> released)
    {
        Dictionary<Guid, (decimal Total, int OrderCount, DateTimeOffset Oldest)> totals = [];
        foreach (var ((orderId, productId), (ordered, waitingAt)) in perOrderProduct)
        {
            decimal outstanding = StockQuantityCalculator.Outstanding(
                ordered, despatched.GetValueOrDefault((orderId, productId)), released.GetValueOrDefault((orderId, productId)));
            if (outstanding <= 0m)
                continue;
            totals[productId] = totals.TryGetValue(productId, out var current)
                ? (current.Total + outstanding, current.OrderCount + 1, waitingAt < current.Oldest ? waitingAt : current.Oldest)
                : (outstanding, 1, waitingAt);
        }

        return totals.ToDictionary(pair => pair.Key, pair => new OutstandingSummary(pair.Value.Total, pair.Value.OrderCount, pair.Value.Oldest));
    }

    internal static async Task<Dictionary<Guid, decimal>> ReadRunOutOversoldAsync(
        OrderingDbContext db, IReadOnlyList<RunOutCandidate> runOuts, CancellationToken cancellationToken)
    {
        if (runOuts.Count == 0)
            return [];

        Dictionary<Guid, RunOutCandidate> byId = runOuts.ToDictionary(r => r.ProductId);
        Guid[] ids = [.. byId.Keys];
        Dictionary<Guid, decimal> demand = await AccumulateRunOutDemandAsync(db, ids, byId, cancellationToken);
        Dictionary<Guid, decimal> oversold = [];
        foreach (RunOutCandidate candidate in runOuts)
        {
            decimal excess = demand.GetValueOrDefault(candidate.ProductId) - candidate.RunOutQuantity;
            if (excess > 0m)
                oversold[candidate.ProductId] = excess;
        }

        return oversold;
    }

    private static async Task<Dictionary<Guid, decimal>> AccumulateRunOutDemandAsync(
        OrderingDbContext db, Guid[] ids, Dictionary<Guid, RunOutCandidate> byId, CancellationToken cancellationToken)
    {
        var acceptedLines = await db.LocationOrders.AsNoTracking()
            .Where(order => order.State == LocationOrderState.Accepted)
            .SelectMany(order => order.Lines.Where(line => ids.Contains(line.ProductId) && line.Quantity > line.QuantityBeforeRunOut),
                (_, line) => new { line.ProductId, line.Unit, line.Quantity, line.QuantityBeforeRunOut })
            .ToListAsync(cancellationToken);
        var publicOrders = await db.Orders.AsNoTracking()
            .Where(order => ids.Contains(order.CatalogItemId))
            .Select(order => new { order.CatalogItemId, order.Unit, order.Quantity, order.CreatedAtUtc })
            .ToListAsync(cancellationToken);

        Dictionary<Guid, decimal> demand = [];
        foreach (var line in acceptedLines)
            if (line.Unit == byId[line.ProductId].Unit)
                demand[line.ProductId] = demand.GetValueOrDefault(line.ProductId) + (line.Quantity - line.QuantityBeforeRunOut);
        foreach (var order in publicOrders)
            if (byId[order.CatalogItemId] is { } c && order.Unit == c.Unit && c.RunOutSinceUtc is { } since && order.CreatedAtUtc >= since)
                demand[order.CatalogItemId] = demand.GetValueOrDefault(order.CatalogItemId) + order.Quantity;
        return demand;
    }
}
