using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Targets;

internal sealed record TeamActual(string RepId, decimal Value, decimal Units);

internal sealed record TeamPerformance(RepTargetSheet Sheet, decimal Pace, TeamActual[] Actuals, CapturedOrder[] Captures);

internal sealed record CapturedOrder(int Id, string RepId, string Location, string? OrderedBy,
    string? AttributedTo, DateOnly Day, decimal Value, decimal Units, string Role);

internal sealed class TeamPerformanceStore(OrderingDbContext db, BusinessCalendar calendar)
{
    public async Task<TeamPerformance> ReadAsync(RepTargetSheet sheet, CancellationToken cancellationToken = default,
        bool captured = false)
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
            .SelectMany(o => o.Lines, (o, l) => new
            {
                RepId = o.AttributedRepId!, l.Quantity, l.UnitPrice, l.IsFree, l.IsReward
            })
            .ToListAsync(cancellationToken);

        TeamActual[] actuals = [.. lines.GroupBy(l => l.RepId).Select(group => new TeamActual(
            group.Key, group.Sum(l => Quantities.Cost(l.Quantity, l.UnitPrice ?? 0m)),
            group.Where(l => !l.IsFree && !l.IsReward).Sum(l => l.Quantity)))];
        return new TeamPerformance(sheet, pace, actuals,
            captured ? await ReadCapturesAsync(ids, start, end, cancellationToken) : []);
    }

    private async Task<CapturedOrder[]> ReadCapturesAsync(
        string[] ids, DateTimeOffset start, DateTimeOffset end, CancellationToken cancellationToken)
    {
        var orders = await db.LocationOrders.AsNoTracking()
            .Where(o => o.State == LocationOrderState.Accepted && !o.Location.Customer.IsProspect &&
                o.CapturedAtUtc >= start && o.CapturedAtUtc < end && ids.Contains(o.RepId))
            .OrderByDescending(o => o.CapturedAtUtc).ThenByDescending(o => o.Id)
            .Select(o => new
            {
                o.Id, RepId = o.RepId!, o.LocationId, o.Location.Name, o.CapturedAtUtc, o.AttributedRepId,
                OrderedBy = o.OrderedBy == null ? null : o.OrderedBy.Name,
                AttributedTo = o.AttributedRep == null ? null : o.AttributedRep.Name,
                Specialist = db.SpecialistScopeGroups.Any(g =>
                    g.Assignment.RepId == o.RepId && g.Assignment.AssignedAtUtc <= o.CapturedAtUtc &&
                    (g.Assignment.EndedAtUtc == null || g.Assignment.EndedAtUtc > o.CapturedAtUtc) &&
                    (g.CustomerId == null || g.CustomerId == o.Location.CustomerId) &&
                    (g.TownId == null || g.TownId == o.Location.TownId) &&
                    (g.CountyId == null || g.CountyId == o.Location.Town.CountyId) &&
                    (g.RegionId == null || g.RegionId == o.Location.Town.County.RegionId) &&
                    !g.Profiles.Any(p => !db.LocationProfileLinks.Any(link =>
                        link.LocationId == o.LocationId && link.ProfileId == p.ProfileId))),
                Lines = o.Lines.Select(l => new { l.Quantity, l.UnitPrice, l.IsFree, l.IsReward }).ToList()
            }).ToListAsync(cancellationToken);

        var covers = await (from visit in db.AbsenceVisits.AsNoTracking()
            join due in db.VisitDues on visit.VisitDueId equals due.Id
            where visit.Decision == AbsenceDecision.Cover && visit.DecidedAtUtc < end &&
                visit.CoveringRepId != null && ids.Contains(visit.CoveringRepId) &&
                due.State != VisitDueState.Cancelled
            select new
            {
                visit.CoveringRepId, due.LocationId, visit.DecidedAtUtc,
                Until = due.EndsOn > visit.Absence.EndsOn ? due.EndsOn : visit.Absence.EndsOn
            }).ToListAsync(cancellationToken);
        var byLocation = covers.ToLookup(c => (c.CoveringRepId, c.LocationId));
        return [.. orders.Select(o =>
        {
            DateOnly day = BusinessCalendar.DayOf(o.CapturedAtUtc);
            bool covering = byLocation[(o.RepId, o.LocationId)].Any(c =>
                c.DecidedAtUtc <= o.CapturedAtUtc && day <= c.Until);
            string role = o.AttributedRepId == o.RepId ? "Own location"
                : covering ? "Covering" : o.Specialist ? "Specialist"
                : o.OrderedBy != null ? "Multi-branch" : "Other";
            return new CapturedOrder(o.Id, o.RepId, o.Name, o.OrderedBy, o.AttributedTo, day,
                o.Lines.Sum(l => Quantities.Cost(l.Quantity, l.UnitPrice ?? 0m)),
                o.Lines.Where(l => !l.IsFree && !l.IsReward).Sum(l => l.Quantity), role);
        })];
    }
}
