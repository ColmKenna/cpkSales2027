using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Targets;

internal sealed record TeamActual(string RepId, decimal Value, decimal Units);

internal sealed record TeamPerformance(RepTargetSheet Sheet, decimal Pace, TeamActual[] Actuals);

internal sealed class TeamPerformanceStore(OrderingDbContext db, BusinessCalendar calendar)
{
    public async Task<TeamPerformance> ReadAsync(RepTargetSheet sheet, CancellationToken cancellationToken = default)
    {
        TargetPeriodInfo period = sheet.Period;
        int days = period.EndsOn.DayNumber - period.StartsOn.DayNumber + 1;
        decimal pace = Math.Clamp(calendar.Today.DayNumber - period.StartsOn.DayNumber + 1, 0, days) / (decimal)days;
        DateTimeOffset start = BusinessCalendar.StartOf(period.StartsOn);
        DateTimeOffset end = BusinessCalendar.StartOf(period.EndsOn.AddDays(1));
        string[] ids = [.. sheet.Reps.Select(rep => rep.RepId)];

        var lines = await db.LocationOrders.AsNoTracking()
            .Where(o => o.State == LocationOrderState.Accepted && !o.Location.Customer.IsProspect &&
                o.CapturedAtUtc >= start && o.CapturedAtUtc < end &&
                o.AttributedRepId != null && ids.Contains(o.AttributedRepId))
            .SelectMany(o => o.Lines.Select(l => new
            {
                RepId = o.AttributedRepId!, l.Quantity, l.UnitPrice, l.IsFree, l.IsReward
            }))
            .ToListAsync(cancellationToken);

        TeamActual[] actuals = [.. lines.GroupBy(l => l.RepId).Select(group => new TeamActual(
            group.Key, group.Sum(l => Quantities.Cost(l.Quantity, l.UnitPrice ?? 0m)),
            group.Where(l => !l.IsFree && !l.IsReward).Sum(l => l.Quantity)))];
        return new TeamPerformance(sheet, pace, actuals);
    }
}
