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

    public async Task<Dictionary<int, LargeBaseline>> ReadAsync(int[] orderIds, CancellationToken token = default)
    {
        Dictionary<int, LargeBaseline> result = [];
        if (orderIds.Length == 0)
            return result;

        var orders = await db.LocationOrders.AsNoTracking()
            .Where(o => orderIds.Contains(o.Id) && o.SubmittedAtUtc != null && !o.Location.Customer.IsProspect)
            .Select(o => new
            {
                o.Id, o.LocationId, o.CapturedAtUtc, o.AttributedRepId, o.State,
                Lines = o.Lines.Select(l => new Line(l.ProductId, l.Quantity, l.UnitPrice ?? 0m)).ToList()
            }).ToListAsync(token);

        foreach (var batch in orders.GroupBy(o => MonthOf(o.CapturedAtUtc)))
        {
            DateOnly month = batch.Key;
            int quarter = (month.Month - 1) / 3 + 1;
            int[] locations = [.. batch.Select(o => o.LocationId).Distinct()];
            var targets = await db.LocationTargets.AsNoTracking()
                .Where(t => locations.Contains(t.LocationId) && t.Year == month.Year && t.ValueTarget != null &&
                    (t.PeriodKind == TargetPeriodKind.Month && t.PeriodNumber == month.Month ||
                     t.PeriodKind == TargetPeriodKind.Quarter && t.PeriodNumber == quarter))
                .Select(t => new { t.LocationId, t.PeriodKind, Value = t.ValueTarget!.Value })
                .ToListAsync(token);
            var expected = targets.GroupBy(t => t.LocationId).ToDictionary(g => g.Key,
                g => g.OrderByDescending(t => t.PeriodKind == TargetPeriodKind.Month)
                    .Select(t => Monthly(t.PeriodKind, t.Value)).First());
            var missing = batch.Where(o => !expected.ContainsKey(o.LocationId)).ToArray();
            foreach (var order in batch.Except(missing))
                result[order.Id] = new(month, expected[order.LocationId], order.Lines.Sum(l => l.Amount), BaselineSource.Location);
            if (missing.Length == 0)
                continue;

            // Pending orders have no frozen attribution yet. Never use the capturing rep as a proxy.
            var owners = await db.OwnersNow().Where(o => locations.Contains(o.Location.Id))
                .Select(o => new { o.Location.Id, o.RepId }).ToDictionaryAsync(o => o.Id, o => o.RepId, token);
            string? Owner(int id, LocationOrderState state, string? frozen) =>
                state == LocationOrderState.Accepted ? frozen : frozen ?? owners.GetValueOrDefault(id);
            string[] reps = [.. missing.Select(o => Owner(o.LocationId, o.State, o.AttributedRepId)).OfType<string>().Distinct()];
            Guid[] products = [.. missing.SelectMany(o => o.Lines).Select(l => l.ProductId).Distinct()];
            var ranges = await (from t in db.RepRangeTargets.AsNoTracking()
                join link in db.RangeProducts on t.RangeId equals link.RangeId
                where products.Contains(link.ProductId) && reps.Contains(t.RepId) &&
                    t.Year == month.Year && t.ValueTarget != null &&
                    (t.PeriodKind == TargetPeriodKind.Month && t.PeriodNumber == month.Month ||
                     t.PeriodKind == TargetPeriodKind.Quarter && t.PeriodNumber == quarter)
                select new { t.RepId, t.RangeId, t.PeriodKind, Value = t.ValueTarget!.Value, link.ProductId })
                .ToListAsync(token);

            foreach (var order in missing)
            {
                string? owner = Owner(order.LocationId, order.State, order.AttributedRepId);
                // Compare matching lines only. Overlapping ranges compete, never add their amounts together.
                foreach (var range in ranges.Where(t => t.RepId == owner).GroupBy(t => t.RangeId))
                {
                    var target = range.OrderByDescending(t => t.PeriodKind == TargetPeriodKind.Month).First();
                    decimal gross = order.Lines.Where(l => range.Any(t => t.ProductId == l.ProductId)).Sum(l => l.Amount);
                    if (gross <= 0)
                        continue;
                    var candidate = new LargeBaseline(month, Monthly(target.PeriodKind, target.Value), gross, BaselineSource.Range);
                    if (!result.TryGetValue(order.Id, out var current) || candidate.Multiple > current.Multiple)
                        result[order.Id] = candidate;
                }
            }

            int[] fallback = [.. missing.Where(o => !result.ContainsKey(o.Id)).Select(o => o.LocationId).Distinct()];
            if (fallback.Length == 0)
                continue;
            var prior = month.AddYears(-1);
            var start = BusinessCalendar.StartOf(prior);
            var end = BusinessCalendar.StartOf(prior.AddMonths(1));
            var lines = await db.LocationOrders.AsNoTracking()
                .Where(o => fallback.Contains(o.LocationId) && o.State == LocationOrderState.Accepted &&
                    o.CapturedAtUtc >= start && o.CapturedAtUtc < end)
                .SelectMany(o => o.Lines, (o, l) => new { o.LocationId, l.Quantity, l.UnitPrice })
                .ToListAsync(token);
            var totals = lines.GroupBy(l => l.LocationId).ToDictionary(g => g.Key,
                g => g.Sum(l => Quantities.Cost(l.Quantity, l.UnitPrice ?? 0m)));
            foreach (var order in missing.Where(o => !result.ContainsKey(o.Id)))
                if (totals.TryGetValue(order.LocationId, out decimal amount) && amount > 0)
                    result[order.Id] = new(month, amount, order.Lines.Sum(l => l.Amount), BaselineSource.PriorYear);
        }
        return result;
    }

    private static DateOnly MonthOf(DateTimeOffset captured)
    {
        var day = BusinessCalendar.DayOf(captured);
        return new DateOnly(day.Year, day.Month, 1);
    }

    private static decimal Monthly(TargetPeriodKind kind, decimal amount) =>
        kind == TargetPeriodKind.Month ? amount : amount / 3m;
}
