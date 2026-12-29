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
        DateTimeOffset CapturedAtUtc,
        string? AttributedRepId,
        LocationOrderState State,
        List<Line> Lines);

    private sealed record RangeTargetRow(
        string RepId, int RangeId, TargetPeriodKind PeriodKind, decimal Value, Guid ProductId);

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
                o.CapturedAtUtc,
                o.AttributedRepId,
                o.State,
                o.Lines.Select(l => new Line(l.ProductId, l.Quantity, l.UnitPrice ?? 0m)).ToList()))
            .ToListAsync(token);

        foreach (IGrouping<DateOnly, OrderBatchItem> batch in orders.GroupBy(o => MonthOf(o.CapturedAtUtc)))
            await ResolveMonthBatchAsync(batch.Key, [.. batch], result, token);

        return result;
    }

    private async Task ResolveMonthBatchAsync(
        DateOnly month, OrderBatchItem[] batch, Dictionary<int, LargeBaseline> result, CancellationToken token)
    {
        int quarter = (month.Month - 1) / 3 + 1;
        int[] locations = [.. batch.Select(o => o.LocationId).Distinct()];
        OrderBatchItem[] missing = await ApplyLocationTargetsAsync(month, quarter, locations, batch, result, token);
        if (missing.Length == 0)
            return;

        await ApplyRangeTargetsAsync(month, quarter, locations, missing, result, token);
        OrderBatchItem[] fallback = [.. missing.Where(o => !result.ContainsKey(o.Id))];
        if (fallback.Length > 0)
            await ApplyPriorYearFallbackAsync(month, fallback, result, token);
    }

    private async Task<OrderBatchItem[]> ApplyLocationTargetsAsync(
        DateOnly month,
        int quarter,
        int[] locations,
        OrderBatchItem[] batch,
        Dictionary<int, LargeBaseline> result,
        CancellationToken token)
    {
        var targets = await db.LocationTargets.AsNoTracking()
            .Where(t => locations.Contains(t.LocationId) && t.Year == month.Year && t.ValueTarget != null &&
                (t.PeriodKind == TargetPeriodKind.Month && t.PeriodNumber == month.Month ||
                 t.PeriodKind == TargetPeriodKind.Quarter && t.PeriodNumber == quarter))
            .Select(t => new { t.LocationId, t.PeriodKind, Value = t.ValueTarget!.Value })
            .ToListAsync(token);
        Dictionary<int, decimal> expected = targets.GroupBy(t => t.LocationId).ToDictionary(
            g => g.Key,
            g => g.OrderByDescending(t => t.PeriodKind == TargetPeriodKind.Month)
                .Select(t => Monthly(t.PeriodKind, t.Value)).First());

        List<OrderBatchItem> missing = [];
        foreach (OrderBatchItem order in batch)
            if (expected.TryGetValue(order.LocationId, out decimal target))
                result[order.Id] = new(month, target, order.Lines.Sum(l => l.Amount), BaselineSource.Location);
            else
                missing.Add(order);
        return [.. missing];
    }

    private async Task ApplyRangeTargetsAsync(
        DateOnly month,
        int quarter,
        int[] locations,
        OrderBatchItem[] missing,
        Dictionary<int, LargeBaseline> result,
        CancellationToken token)
    {
        // Pending orders have no frozen attribution yet. Never use the capturing rep as a proxy.
        Dictionary<int, string?> owners = await db.OwnersNow()
            .Where(o => locations.Contains(o.Location.Id))
            .Select(o => new { o.Location.Id, o.RepId })
            .ToDictionaryAsync(o => o.Id, o => o.RepId, token);
        string[] reps = [.. missing.Select(o => ResolveOwner(o, owners)).OfType<string>().Distinct()];
        Guid[] products = [.. missing.SelectMany(o => o.Lines).Select(l => l.ProductId).Distinct()];
        List<RangeTargetRow> ranges = await (from t in db.RepRangeTargets.AsNoTracking()
            join link in db.RangeProducts on t.RangeId equals link.RangeId
            where products.Contains(link.ProductId) && reps.Contains(t.RepId) &&
                t.Year == month.Year && t.ValueTarget != null &&
                (t.PeriodKind == TargetPeriodKind.Month && t.PeriodNumber == month.Month ||
                 t.PeriodKind == TargetPeriodKind.Quarter && t.PeriodNumber == quarter)
            select new RangeTargetRow(t.RepId, t.RangeId, t.PeriodKind, t.ValueTarget!.Value, link.ProductId))
            .ToListAsync(token);

        foreach (OrderBatchItem order in missing)
            if (SelectBestRangeBaseline(month, order, ranges.Where(t => t.RepId == ResolveOwner(order, owners))) is { } best)
                result[order.Id] = best;
    }

    // Compare matching lines only. Overlapping ranges compete, never add their amounts together.
    private static LargeBaseline? SelectBestRangeBaseline(
        DateOnly month, OrderBatchItem order, IEnumerable<RangeTargetRow> ownerRanges)
    {
        LargeBaseline? best = null;
        foreach (IGrouping<int, RangeTargetRow> range in ownerRanges.GroupBy(t => t.RangeId))
        {
            RangeTargetRow target = range.OrderByDescending(t => t.PeriodKind == TargetPeriodKind.Month).First();
            HashSet<Guid> rangeProducts = [.. range.Select(t => t.ProductId)];
            decimal gross = order.Lines.Where(l => rangeProducts.Contains(l.ProductId)).Sum(l => l.Amount);
            if (gross <= 0)
                continue;

            var candidate = new LargeBaseline(month, Monthly(target.PeriodKind, target.Value), gross, BaselineSource.Range);
            if (best is null || candidate.Multiple > best.Multiple)
                best = candidate;
        }

        return best;
    }

    private async Task ApplyPriorYearFallbackAsync(
        DateOnly month, OrderBatchItem[] missing, Dictionary<int, LargeBaseline> result, CancellationToken token)
    {
        int[] locationIds = [.. missing.Select(o => o.LocationId).Distinct()];
        DateOnly prior = month.AddYears(-1);
        DateTimeOffset start = BusinessCalendar.StartOf(prior);
        DateTimeOffset end = BusinessCalendar.StartOf(prior.AddMonths(1));
        var lines = await db.LocationOrders.AsNoTracking()
            .Where(o => locationIds.Contains(o.LocationId) && o.State == LocationOrderState.Accepted &&
                o.CapturedAtUtc >= start && o.CapturedAtUtc < end)
            .SelectMany(o => o.Lines, (o, l) => new { o.LocationId, l.Quantity, l.UnitPrice })
            .ToListAsync(token);
        Dictionary<int, decimal> totals = lines.GroupBy(l => l.LocationId).ToDictionary(
            g => g.Key, g => g.Sum(l => Quantities.Cost(l.Quantity, l.UnitPrice ?? 0m)));
        foreach (OrderBatchItem order in missing)
            if (totals.TryGetValue(order.LocationId, out decimal amount) && amount > 0)
                result[order.Id] = new(month, amount, order.Lines.Sum(l => l.Amount), BaselineSource.PriorYear);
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
