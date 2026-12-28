using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Targets;

internal sealed record RepRangePerformanceRow(
    int RangeId,
    string RangeName,
    bool IsArchived,
    decimal ActualValue,
    decimal? ValueTarget,
    decimal? ValuePercent,
    decimal ActualUnits,
    decimal? UnitsTarget,
    decimal? UnitsPercent);

internal sealed record RepLocationPerformanceRow(
    int LocationId,
    string LocationName,
    string Town,
    string County,
    string CustomerName,
    bool CanOpen,
    int? MasterLocationId,
    string? MasterLocationName,
    decimal ActualValue,
    decimal? ValueTarget,
    decimal? ValuePercent,
    decimal ActualUnits,
    decimal? UnitsTarget,
    decimal? UnitsPercent,
    int OwnedBranchCount,
    decimal? ChainActualValue,
    decimal? ChainValueTarget,
    decimal? ChainValuePercent);

internal sealed record RepPerformanceView(
    TargetPeriodInfo Period,
    string TimeLeftText,
    decimal ActualValue,
    decimal? ValueTarget,
    decimal? ValuePercent,
    decimal ActualUnits,
    decimal? UnitsTarget,
    decimal? UnitsPercent,
    decimal UnfulfilledValue,
    int UnfulfilledOrderCount,
    IReadOnlyList<RepRangePerformanceRow> Ranges,
    IReadOnlyList<RepLocationPerformanceRow> Locations);

/// <summary>
///     Computes a rep's own targets, actuals (gross line value before Spend Threshold discounts on Accepted orders
///     where AttributedRepId == repId), Range targets, per-Location breakdown sorted lowest % attainment first,
///     and the informational Unfulfilled Note. Never includes team totals or Captured By orders for other reps' Locations.
/// </summary>
internal sealed class RepPerformanceStore(
    OrderingDbContext db,
    RepProductStore products,
    BusinessCalendar calendar)
{
    private sealed record OrderFact(
        int OrderId,
        int LocationId,
        DespatchProgress Despatched,
        List<LineFact> Lines);

    private sealed record LineFact(
        Guid ProductId,
        bool IsFree,
        bool IsReward,
        decimal Quantity,
        decimal UnitPrice);

    private sealed record StoredTarget(decimal? ValueTarget, decimal? UnitsTarget);

    private sealed record Actuals(
        decimal TotalValue, decimal TotalUnits, decimal UnfulfilledValue, int UnfulfilledCount,
        Dictionary<int, (decimal Value, decimal Units)> LocationActuals,
        Dictionary<Guid, (decimal Value, decimal Units)> ProductActuals);

    private static Actuals AddUp(List<OrderFact> orders)
    {
        decimal totalValue = 0m;
        decimal totalUnits = 0m;
        decimal unfulfilledValue = 0m;
        int unfulfilledCount = 0;

        Dictionary<int, (decimal Value, decimal Units)> locationActuals = [];
        Dictionary<Guid, (decimal Value, decimal Units)> productActuals = [];

        foreach (OrderFact order in orders)
        {
            decimal orderValue = 0m;
            decimal orderUnits = 0m;
            foreach (LineFact line in order.Lines)
            {
                decimal lineValue = Quantities.Cost(line.Quantity, line.UnitPrice);
                decimal lineUnits = line is { IsFree: false, IsReward: false } ? line.Quantity : 0m;
                orderValue += lineValue;
                orderUnits += lineUnits;

                productActuals.TryGetValue(line.ProductId, out (decimal Value, decimal Units) pa);
                productActuals[line.ProductId] = (pa.Value + lineValue, pa.Units + lineUnits);
            }

            totalValue += orderValue;
            totalUnits += orderUnits;

            locationActuals.TryGetValue(order.LocationId, out (decimal Value, decimal Units) la);
            locationActuals[order.LocationId] = (la.Value + orderValue, la.Units + orderUnits);

            if (order.Despatched != DespatchProgress.All)
            {
                unfulfilledValue += orderValue;
                unfulfilledCount++;
            }
        }

        return new Actuals(totalValue, totalUnits, unfulfilledValue, unfulfilledCount, locationActuals, productActuals);
    }

    public async Task<RepPerformanceView> ReadAsync(
        string repId,
        TargetPeriod? requestedPeriod,
        CancellationToken cancellationToken = default)
    {
        DateOnly today = calendar.Today;
        List<int> ownedOpenIds = await db.OwnersNow()
            .Where(o => o.RepId == repId && !o.Location.Customer.IsProspect &&
                o.Location.PermanentClosures.All(c => c.ReopenedAtUtc != null))
            .Select(o => o.Location.Id)
            .ToListAsync(cancellationToken);

        TargetPeriod period = requestedPeriod ?? await PickDefaultPeriodAsync(repId, ownedOpenIds, today, cancellationToken);
        DateTimeOffset startUtc = BusinessCalendar.StartOf(period.StartsOn);
        DateTimeOffset endUtc = BusinessCalendar.StartOf(period.EndsOn.AddDays(1));

        // Project accepted orders attributed to this rep and aggregate all decimals in C# (SQLite limitation).
        List<OrderFact> orders = await db.LocationOrders.AsNoTracking()
            .Where(o => o.State == LocationOrderState.Accepted &&
                o.AttributedRepId == repId &&
                o.CapturedAtUtc >= startUtc &&
                o.CapturedAtUtc < endUtc)
            .Select(o => new OrderFact(
                o.Id,
                o.LocationId,
                o.Despatched,
                o.Lines.Select(l => new LineFact(l.ProductId, l.IsFree, l.IsReward, l.Quantity, l.UnitPrice ?? 0m)).ToList()))
            .ToListAsync(cancellationToken);

        Actuals actuals = AddUp(orders);

        var repTarget = await db.RepTargets.AsNoTracking()
            .Where(t => t.RepId == repId &&
                t.PeriodKind == period.Kind &&
                t.Year == period.Year &&
                t.PeriodNumber == period.Number)
            .Select(t => new StoredTarget(t.ValueTarget, t.UnitsTarget))
            .SingleOrDefaultAsync(cancellationToken);

        IReadOnlyList<RepRangePerformanceRow> rangeRows =
            await ReadRangeRowsAsync(repId, period, actuals.ProductActuals, cancellationToken);

        IReadOnlyList<RepLocationPerformanceRow> locationRows =
            await ReadLocationRowsAsync(period, ownedOpenIds, actuals.LocationActuals, cancellationToken);

        return new RepPerformanceView(
            TargetPeriodInfo.From(period, today),
            period.DescribeTimeLeft(today),
            actuals.TotalValue,
            repTarget?.ValueTarget,
            Percent(actuals.TotalValue, repTarget?.ValueTarget),
            actuals.TotalUnits,
            repTarget?.UnitsTarget,
            Percent(actuals.TotalUnits, repTarget?.UnitsTarget),
            actuals.UnfulfilledValue,
            actuals.UnfulfilledCount,
            rangeRows,
            locationRows);
    }

    private async Task<TargetPeriod> PickDefaultPeriodAsync(
        string repId, List<int> ownedOpenIds, DateOnly today, CancellationToken cancellationToken)
    {
        TargetPeriod quarter = TargetPeriod.CurrentQuarter(today);
        if (await HasAnyTargetAsync(repId, ownedOpenIds, quarter, cancellationToken))
            return quarter;

        TargetPeriod month = TargetPeriod.CurrentMonth(today);
        if (await HasAnyTargetAsync(repId, ownedOpenIds, month, cancellationToken))
            return month;

        return quarter;
    }

    private async Task<bool> HasAnyTargetAsync(
        string repId, List<int> ownedOpenIds, TargetPeriod period, CancellationToken cancellationToken)
    {
        if (await db.RepTargets.AsNoTracking().AnyAsync(t =>
                t.RepId == repId && t.PeriodKind == period.Kind && t.Year == period.Year && t.PeriodNumber == period.Number,
                cancellationToken))
            return true;

        if (await db.RepRangeTargets.AsNoTracking().AnyAsync(t =>
                t.RepId == repId && t.PeriodKind == period.Kind && t.Year == period.Year && t.PeriodNumber == period.Number,
                cancellationToken))
            return true;

        return ownedOpenIds.Count > 0 &&
            await db.LocationTargets.AsNoTracking().AnyAsync(t =>
                ownedOpenIds.Contains(t.LocationId) && t.PeriodKind == period.Kind && t.Year == period.Year && t.PeriodNumber == period.Number,
                cancellationToken);
    }

    private async Task<IReadOnlyList<RepRangePerformanceRow>> ReadRangeRowsAsync(
        string repId,
        TargetPeriod period,
        Dictionary<Guid, (decimal Value, decimal Units)> productActuals,
        CancellationToken cancellationToken)
    {
        IQueryable<ProductRange> nameable = products.NameableTo(repId);
        var targets = await db.RepRangeTargets.AsNoTracking()
            .Where(t => t.RepId == repId &&
                t.PeriodKind == period.Kind &&
                t.Year == period.Year &&
                t.PeriodNumber == period.Number &&
                nameable.Any(r => r.Id == t.RangeId))
            .Select(t => new { t.RangeId, t.Range.Name, t.Range.IsArchived, t.ValueTarget, t.UnitsTarget })
            .ToListAsync(cancellationToken);

        if (targets.Count == 0)
            return [];

        int[] rangeIds = [.. targets.Select(t => t.RangeId)];
        var links = await db.RangeProducts.AsNoTracking()
            .Where(link => rangeIds.Contains(link.RangeId))
            .Select(link => new { link.RangeId, link.ProductId })
            .ToListAsync(cancellationToken);

        ILookup<int, Guid> productsByRange = links.ToLookup(l => l.RangeId, l => l.ProductId);

        return
        [
            .. targets
                .Select(t =>
                {
                    decimal value = 0m;
                    decimal units = 0m;
                    foreach (Guid productId in productsByRange[t.RangeId])
                    {
                        if (!productActuals.TryGetValue(productId, out (decimal Value, decimal Units) pa))
                            continue;
                        value += pa.Value;
                        units += pa.Units;
                    }

                    return new RepRangePerformanceRow(
                        t.RangeId,
                        t.Name,
                        t.IsArchived,
                        value,
                        t.ValueTarget,
                        Percent(value, t.ValueTarget),
                        units,
                        t.UnitsTarget,
                        Percent(units, t.UnitsTarget));
                })
                .OrderBy(r => r.ValuePercent ?? r.UnitsPercent ?? decimal.MaxValue)
                .ThenBy(r => r.RangeName, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(r => r.RangeId)
        ];
    }

    private async Task<IReadOnlyList<RepLocationPerformanceRow>> ReadLocationRowsAsync(
        TargetPeriod period,
        List<int> ownedOpenIds,
        Dictionary<int, (decimal Value, decimal Units)> locationActuals,
        CancellationToken cancellationToken)
    {
        HashSet<int> ownedSet = [.. ownedOpenIds];
        int[] candidateIds = [.. ownedOpenIds.Concat(locationActuals.Keys).Distinct()];
        if (candidateIds.Length == 0)
            return [];

        var locations = await db.Locations.AsNoTracking()
            .Where(l => candidateIds.Contains(l.Id) && !l.Customer.IsProspect)
            .Select(l => new
            {
                l.Id,
                l.Name,
                Town = l.Town.Name,
                County = l.Town.County.Name,
                CustomerName = l.Customer.Name,
                l.MasterLocationId,
                MasterName = l.MasterLocation != null ? l.MasterLocation.Name : null
            })
            .ToListAsync(cancellationToken);

        Dictionary<int, StoredTarget> targetMap = await db.LocationTargets.AsNoTracking()
            .Where(t => candidateIds.Contains(t.LocationId) &&
                t.PeriodKind == period.Kind &&
                t.Year == period.Year &&
                t.PeriodNumber == period.Number)
            .ToDictionaryAsync(
                t => t.LocationId,
                t => new StoredTarget(t.ValueTarget, t.UnitsTarget),
                cancellationToken);

        ILookup<int, int> branchesByMaster = locations
            .Where(l => l.MasterLocationId != null)
            .ToLookup(l => l.MasterLocationId!.Value, l => l.Id);

        List<RepLocationPerformanceRow> rows =
        [
            .. locations.Select(loc =>
            {
                locationActuals.TryGetValue(loc.Id, out (decimal Value, decimal Units) actual);
                targetMap.TryGetValue(loc.Id, out StoredTarget? target);

                int[] ownedBranches = [.. branchesByMaster[loc.Id]];
                decimal? chainActual = null;
                decimal? chainTarget = null;
                if (ownedBranches.Length > 0)
                {
                    decimal cv = actual.Value;
                    decimal ct = target?.ValueTarget ?? 0m;
                    bool hasChainTarget = target?.ValueTarget is not null;
                    foreach (int branchId in ownedBranches)
                    {
                        if (locationActuals.TryGetValue(branchId, out (decimal Value, decimal Units) ba))
                            cv += ba.Value;
                        if (targetMap.TryGetValue(branchId, out StoredTarget? bt) && bt.ValueTarget is { } bvt)
                        {
                            ct += bvt;
                            hasChainTarget = true;
                        }
                    }

                    chainActual = cv;
                    chainTarget = hasChainTarget ? ct : null;
                }

                return new RepLocationPerformanceRow(
                    loc.Id,
                    loc.Name,
                    loc.Town,
                    loc.County,
                    loc.CustomerName,
                    ownedSet.Contains(loc.Id),
                    loc.MasterLocationId,
                    loc.MasterName,
                    actual.Value,
                    target?.ValueTarget,
                    Percent(actual.Value, target?.ValueTarget),
                    actual.Units,
                    target?.UnitsTarget,
                    Percent(actual.Units, target?.UnitsTarget),
                    ownedBranches.Length,
                    chainActual,
                    chainTarget,
                    Percent(chainActual ?? 0m, chainTarget));
            })
        ];

        return
        [
            .. rows
                .OrderBy(r => (r.ValueTarget is null && r.UnitsTarget is null) ? 1 : 0)
                .ThenBy(r => r.ValuePercent ?? r.UnitsPercent ?? decimal.MaxValue)
                .ThenByDescending(r => r.ValueTarget is { } vt ? vt - r.ActualValue : 0m)
                .ThenBy(r => r.LocationName, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(r => r.LocationId)
        ];
    }

    private static decimal? Percent(decimal actual, decimal? target) =>
        target is { } t and > 0m ? TargetRules.AttainmentPercent(actual, t) : null;
}
