using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.StockAllocation;

internal sealed partial class StockAllocationStore
{
    private static Dictionary<int, decimal> RequestedByOrder(IEnumerable<ReleaseAllocationEntry> entries) =>
        entries.GroupBy(entry => entry.OrderId).ToDictionary(group => group.Key, group => group.Sum(entry => entry.Quantity));

    // A despatch can fulfil the same units as a release. Only the larger figure reduces open demand.
    private static decimal Outstanding(decimal ordered, decimal despatched, decimal released) =>
        ordered - Math.Max(despatched, released);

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
}
