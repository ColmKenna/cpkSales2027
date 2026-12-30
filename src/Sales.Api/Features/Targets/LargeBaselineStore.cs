using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Targets;

internal enum BaselineSource { Location, Range, PriorYear }

internal sealed record LargeBaseline(DateOnly Month, decimal Expected, decimal Gross, BaselineSource Source)
{
    public decimal Multiple => Gross / Expected;
}

/// <summary>Monthly comparators for a page of submitted orders, always keyed by the receiving location.</summary>
internal sealed class LargeBaselineStore(OrderingDbContext db)
{
    private sealed record Line(Guid ProductId, decimal Quantity, decimal Price)
    {
        public decimal Amount => Quantities.Cost(Quantity, Price);
    }

    private sealed record OrderBatchItem(
        int Id,
        int LocationId,
        DateOnly Month,
        string? AttributedRepId,
        LocationOrderState State,
        List<Line> Lines);

    private sealed record RangeTargetRow(
        string RepId, int RangeId, TargetPeriod Period, decimal Value, Guid ProductId);

    public async Task<Dictionary<int, LargeBaseline>> ReadAsync(int[] orderIds, CancellationToken token = default)
    {
        Dictionary<int, LargeBaseline> result = [];
        if (orderIds.Length == 0)
            return result;

        List<OrderBatchItem> orders = await db.LocationOrders.AsNoTracking()
            .Where(o => orderIds.Contains(o.Id) && o.SubmittedAtUtc != null && !o.Location.Customer.IsProspect)
            .Select(o => new OrderBatchItem(
                o.Id,
                o.LocationId,
                MonthOf(o.CapturedAtUtc),
                o.AttributedRepId,
                o.State,
                o.Lines.Select(l => new Line(l.ProductId, l.Quantity, l.UnitPrice ?? 0m)).ToList()))
            .ToListAsync(token);

        if (orders.Count == 0)
            return result;

        OrderBatchItem[] missing = await ApplyLocationTargetsAsync(orders, result, token);
        if (missing.Length == 0)
            return result;

        await ApplyRangeTargetsAsync(missing, result, token);
        OrderBatchItem[] fallback = [.. missing.Where(o => !result.ContainsKey(o.Id))];
        if (fallback.Length > 0)
            await ApplyPriorYearFallbackAsync(fallback, result, token);
        return result;
    }

    private static (int[] Years, int[] Months, int[] Quarters) Periods(IEnumerable<OrderBatchItem> orders)
    {
        DateOnly[] months = [.. orders.Select(order => order.Month).Distinct()];
        return ([.. months.Select(m => m.Year).Distinct()],
            [.. months.Select(m => m.Month).Distinct()],
            [.. months.Select(m => TargetPeriod.CurrentQuarter(m).Number).Distinct()]);
    }

    private async Task<OrderBatchItem[]> ApplyLocationTargetsAsync(
        List<OrderBatchItem> orders, Dictionary<int, LargeBaseline> result, CancellationToken token)
    {
        int[] locations = [.. orders.Select(o => o.LocationId).Distinct()];
        var (years, months, quarters) = Periods(orders);
        var targets = await db.LocationTargets.AsNoTracking()
            .Where(t => locations.Contains(t.LocationId) && years.Contains(t.Year) && t.ValueTarget != null &&
                (t.PeriodKind == TargetPeriodKind.Month && months.Contains(t.PeriodNumber) ||
                 t.PeriodKind == TargetPeriodKind.Quarter && quarters.Contains(t.PeriodNumber)))
            .Select(t => new { t.LocationId, t.PeriodKind, t.Year, t.PeriodNumber, Value = t.ValueTarget!.Value })
            .ToDictionaryAsync(t => (t.LocationId, new TargetPeriod(t.PeriodKind, t.Year, t.PeriodNumber)),
                t => Monthly(t.PeriodKind, t.Value), token);

        List<OrderBatchItem> missing = [];
        foreach (OrderBatchItem order in orders)
        {
            TargetPeriod month = TargetPeriod.CurrentMonth(order.Month);
            if (targets.TryGetValue((order.LocationId, month), out decimal expected) ||
                targets.TryGetValue((order.LocationId, month.ToQuarter()), out expected))
                result[order.Id] = new(order.Month, expected, order.Lines.Sum(l => l.Amount), BaselineSource.Location);
            else
                missing.Add(order);
        }
        return [.. missing];
    }

    private async Task ApplyRangeTargetsAsync(
        OrderBatchItem[] missing, Dictionary<int, LargeBaseline> result, CancellationToken token)
    {
        // Accepted orders keep their attribution, even when nobody owned the location.
        int[] locations = [.. missing.Where(o => o.State != LocationOrderState.Accepted && o.AttributedRepId is null)
            .Select(o => o.LocationId).Distinct()];
        Dictionary<int, string?> owners = locations.Length == 0 ? [] : await db.OwnersNow()
            .Where(o => locations.Contains(o.Location.Id))
            .Select(o => new { o.Location.Id, o.RepId })
            .ToDictionaryAsync(o => o.Id, o => o.RepId, token);
        string[] reps = [.. missing.Select(o => ResolveOwner(o, owners)).OfType<string>().Distinct()];
        Guid[] products = [.. missing.SelectMany(o => o.Lines).Select(l => l.ProductId).Distinct()];
        if (reps.Length == 0 || products.Length == 0)
            return;

        var (years, months, quarters) = Periods(missing);
        List<RangeTargetRow> ranges = await (from t in db.RepRangeTargets.AsNoTracking()
            join link in db.RangeProducts on t.RangeId equals link.RangeId
            where products.Contains(link.ProductId) && reps.Contains(t.RepId) &&
                years.Contains(t.Year) && t.ValueTarget != null &&
                (t.PeriodKind == TargetPeriodKind.Month && months.Contains(t.PeriodNumber) ||
                 t.PeriodKind == TargetPeriodKind.Quarter && quarters.Contains(t.PeriodNumber))
            select new RangeTargetRow(t.RepId, t.RangeId, new TargetPeriod(t.PeriodKind, t.Year, t.PeriodNumber),
                t.ValueTarget!.Value, link.ProductId))
            .ToListAsync(token);
        var byRepAndYear = ranges.ToLookup(t => (t.RepId, t.Period.Year));
        foreach (OrderBatchItem order in missing)
        {
            if (ResolveOwner(order, owners) is not { } repId)
                continue;
            TargetPeriod month = TargetPeriod.CurrentMonth(order.Month);
            TargetPeriod quarter = month.ToQuarter();
            var matching = byRepAndYear[(repId, month.Year)].Where(t => t.Period == month || t.Period == quarter);
            if (SelectBestRangeBaseline(order.Month, order, matching) is { } best)
                result[order.Id] = best;
        }
    }

    // Compare matching lines only. Overlapping ranges compete, never add their amounts together.
    private static LargeBaseline? SelectBestRangeBaseline(
        DateOnly month, OrderBatchItem order, IEnumerable<RangeTargetRow> ownerRanges)
    {
        LargeBaseline? best = null;
        foreach (IGrouping<int, RangeTargetRow> range in ownerRanges.GroupBy(t => t.RangeId))
        {
            RangeTargetRow target = range.OrderByDescending(t => t.Period.Kind == TargetPeriodKind.Month).First();
            HashSet<Guid> rangeProducts = [.. range.Select(t => t.ProductId)];
            decimal gross = order.Lines.Where(l => rangeProducts.Contains(l.ProductId)).Sum(l => l.Amount);
            if (gross <= 0)
                continue;

            var candidate = new LargeBaseline(month, Monthly(target.Period.Kind, target.Value), gross, BaselineSource.Range);
            if (best is null || candidate.Multiple > best.Multiple)
                best = candidate;
        }

        return best;
    }

    private async Task ApplyPriorYearFallbackAsync(
        OrderBatchItem[] missing, Dictionary<int, LargeBaseline> result, CancellationToken token)
    {
        // Compose disjoint UTC windows into one UNION ALL. Each branch can seek by location and captured time.
        var lines = missing.GroupBy(order => order.Month).Select(group =>
        {
            DateOnly month = group.Key;
            DateOnly prior = month.AddYears(-1);
            DateTimeOffset start = BusinessCalendar.StartOf(prior);
            DateTimeOffset end = BusinessCalendar.StartOf(prior.AddMonths(1));
            int[] locations = [.. group.Select(order => order.LocationId).Distinct()];
            return db.LocationOrders.AsNoTracking()
                .Where(o => locations.Contains(o.LocationId) && o.State == LocationOrderState.Accepted &&
                    o.CapturedAtUtc >= start && o.CapturedAtUtc < end)
                .SelectMany(o => o.Lines, (o, line) => new
                {
                    Month = month, o.LocationId, Amount = line.Quantity * (line.UnitPrice ?? 0m)
                });
        }).Aggregate((left, right) => left.Concat(right));

        // SQL Server ROUND uses commercial rounding. SQLite's native ROUND uses floating point,
        // so shift by half a cent and truncate with EF's exact decimal remainder instead.
        var rounded = db.Database.IsSqlServer()
            ? lines.Select(l => new { l.Month, l.LocationId, Cost = Math.Round(l.Amount, 2) })
            : lines.Select(l => new { l.Month, l.LocationId, Shifted = l.Amount + (l.Amount < 0 ? -0.005m : 0.005m) })
                .Select(l => new { l.Month, l.LocationId, Cost = l.Shifted - l.Shifted % 0.01m });
        var totals = await rounded.GroupBy(l => new { l.Month, l.LocationId })
            .Select(g => new { g.Key.Month, g.Key.LocationId, Total = g.Sum(l => l.Cost) })
            .ToDictionaryAsync(row => (row.Month, row.LocationId), row => row.Total, token);
        foreach (OrderBatchItem order in missing)
            if (totals.TryGetValue((order.Month, order.LocationId), out decimal amount) && amount > 0)
                result[order.Id] = new(order.Month, amount, order.Lines.Sum(l => l.Amount), BaselineSource.PriorYear);
    }

    private static string? ResolveOwner(OrderBatchItem order, Dictionary<int, string?> owners) =>
        order.State == LocationOrderState.Accepted
            ? order.AttributedRepId
            : order.AttributedRepId ?? owners.GetValueOrDefault(order.LocationId);

    private static DateOnly MonthOf(DateTimeOffset captured)
    {
        var day = BusinessCalendar.DayOf(captured);
        return new DateOnly(day.Year, day.Month, 1);
    }

    private static decimal Monthly(TargetPeriodKind kind, decimal amount) =>
        kind == TargetPeriodKind.Month ? amount : amount / 3m;
}
