using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.StockAllocation;

internal sealed record OutstandingSummary(decimal Total, int OrderCount, DateTimeOffset OldestWaitingAt);

internal sealed record RunOutCandidate(
    Guid ProductId, UnitOfMeasure Unit, decimal RunOutQuantity, DateTimeOffset? RunOutSinceUtc);

internal static class StockQuantityCalculator
{
    public static Dictionary<int, decimal> RequestedByOrder(IEnumerable<ReleaseAllocationEntry> entries) =>
        entries.GroupBy(entry => entry.OrderId)
            .ToDictionary(group => group.Key, group => group.Sum(entry => entry.Quantity));

    // A despatch can fulfil the same units as a release. Only the larger figure reduces open demand.
    public static decimal Outstanding(decimal ordered, decimal despatched, decimal released) =>
        ordered - Math.Max(despatched, released);

    public static bool IsInvalidWholeUnit(UnitOfMeasure unit, decimal quantity) =>
        unit == UnitOfMeasure.Each && !decimal.IsInteger(quantity);

    public static bool HasInvalidWholeUnit(UnitOfMeasure unit, IEnumerable<ReleaseAllocationEntry> entries) =>
        unit == UnitOfMeasure.Each && entries.Any(entry => !decimal.IsInteger(entry.Quantity));

    public static bool TryResolveEffectiveOnHand(
        decimal totalOutstanding,
        decimal? recordedOnHand,
        decimal? runOutOversold,
        out decimal effectiveOnHand)
    {
        if (recordedOnHand is { } recorded)
        {
            effectiveOnHand = recorded;
            return true;
        }

        if (runOutOversold is { } oversold)
        {
            effectiveOnHand = Math.Max(0m, totalOutstanding - oversold);
            return true;
        }

        effectiveOnHand = totalOutstanding;
        return false;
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

        DistributeLeftover(ref remaining, sortedOrders, split);
        return split;
    }

    private static void DistributeLeftover(
        ref decimal remaining,
        IReadOnlyList<(int OrderId, decimal Outstanding)> sortedOrders,
        Dictionary<int, decimal> split)
    {
        if (remaining <= 0m)
            return;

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
            decimal queued = group.Sum(r => r.ReleasedQuantity) - despatches[group.Key].Sum(d => d.Quantity);
            if (queued > 0m)
                unshipped[group.Key] = queued;
        }

        return unshipped;
    }

    public static async Task<Dictionary<(int OrderId, Guid ProductId), decimal>> ReadReleasedAsync(
        OrderingDbContext db,
        IReadOnlyCollection<int> orderIds,
        IReadOnlyCollection<Guid>? productIds,
        CancellationToken cancellationToken) =>
        orderIds.Count == 0
            ? []
            : await SumReleasedAsync(
                db, db.AllocationReleaseLines.Where(line => orderIds.Contains(line.OrderId)), productIds, cancellationToken);

    /// <summary>Does the same for the orders that a query finds.</summary>
    public static Task<Dictionary<(int OrderId, Guid ProductId), decimal>> ReadReleasedAsync(
        OrderingDbContext db,
        IQueryable<LocationOrder> orders,
        IReadOnlyCollection<Guid>? productIds,
        CancellationToken cancellationToken) =>
        SumReleasedAsync(
            db,
            db.AllocationReleaseLines.Where(line => orders.Any(order => order.Id == line.OrderId)),
            productIds,
            cancellationToken);

    private static async Task<Dictionary<(int OrderId, Guid ProductId), decimal>> SumReleasedAsync(
        OrderingDbContext db,
        IQueryable<AllocationReleaseLine> lines,
        IReadOnlyCollection<Guid>? productIds,
        CancellationToken cancellationToken)
    {
        var query =
            from line in lines.AsNoTracking()
            join release in db.AllocationReleases.AsNoTracking() on line.ReleaseId equals release.Id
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
}
