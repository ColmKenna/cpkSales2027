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
    private sealed record CaptureLine(decimal Quantity, decimal? UnitPrice, bool IsFree, bool IsReward);

    private sealed record CaptureOrderRow(
        int Id,
        string RepId,
        int LocationId,
        string LocationName,
        DateTimeOffset CapturedAtUtc,
        string? AttributedRepId,
        string? OrderedBy,
        string? AttributedTo,
        bool IsSpecialist,
        List<CaptureLine> Lines);

    private sealed record CoverWindow(
        string? CoveringRepId, int LocationId, DateTimeOffset DecidedAtUtc, DateOnly Until);

    public async Task<TeamPerformance> ReadAsync(RepTargetSheet sheet, CancellationToken cancellationToken = default,
        bool captured = false)
    {
        TargetPeriodInfo period = sheet.Period;
        DateTimeOffset start = BusinessCalendar.StartOf(period.StartsOn);
        DateTimeOffset end = BusinessCalendar.StartOf(period.EndsOn.AddDays(1));
        string[] ids = [.. sheet.Reps.Select(rep => rep.RepId)];
        TeamActual[] actuals = await ReadActualsAsync(ids, start, end, cancellationToken);
        CapturedOrder[] captures = captured ? await ReadCapturesAsync(ids, start, end, cancellationToken) : [];
        return new TeamPerformance(sheet, CalculatePace(period, calendar.Today), actuals, captures);
    }

    private static decimal CalculatePace(TargetPeriodInfo period, DateOnly today)
    {
        int days = period.EndsOn.DayNumber - period.StartsOn.DayNumber + 1;
        return Math.Clamp(today.DayNumber - period.StartsOn.DayNumber + 1, 0, days) / (decimal)days;
    }

    private async Task<TeamActual[]> ReadActualsAsync(
        string[] ids, DateTimeOffset start, DateTimeOffset end, CancellationToken cancellationToken)
    {
        var lines = await db.LocationOrders.AsNoTracking()
            .Where(o => o.State == LocationOrderState.Accepted && !o.Location.Customer.IsProspect &&
                o.CapturedAtUtc >= start && o.CapturedAtUtc < end &&
                o.AttributedRepId != null && ids.Contains(o.AttributedRepId))
            .SelectMany(o => o.Lines, (o, l) => new
            {
                RepId = o.AttributedRepId!, l.Quantity, l.UnitPrice, l.IsFree, l.IsReward
            })
            .ToListAsync(cancellationToken);

        return
        [
            .. lines.GroupBy(l => l.RepId).Select(group => new TeamActual(
                group.Key,
                group.Sum(l => Quantities.Cost(l.Quantity, l.UnitPrice ?? 0m)),
                group.Where(l => !l.IsFree && !l.IsReward).Sum(l => l.Quantity)))
        ];
    }

    private async Task<CapturedOrder[]> ReadCapturesAsync(
        string[] ids, DateTimeOffset start, DateTimeOffset end, CancellationToken cancellationToken)
    {
        List<CaptureOrderRow> orders = await ReadCaptureOrdersAsync(ids, start, end, cancellationToken);
        List<CoverWindow> covers = await ReadCoverWindowsAsync(ids, end, cancellationToken);
        ILookup<(string?, int), CoverWindow> coversByLocation = covers.ToLookup(c => (c.CoveringRepId, c.LocationId));
        return [.. orders.Select(order => BuildCapturedOrder(order, coversByLocation))];
    }

    private Task<List<CaptureOrderRow>> ReadCaptureOrdersAsync(
        string[] ids, DateTimeOffset start, DateTimeOffset end, CancellationToken cancellationToken) =>
        db.LocationOrders.AsNoTracking()
            .Where(o => o.State == LocationOrderState.Accepted && !o.Location.Customer.IsProspect &&
                o.CapturedAtUtc >= start && o.CapturedAtUtc < end && ids.Contains(o.RepId))
            .OrderByDescending(o => o.CapturedAtUtc).ThenByDescending(o => o.Id)
            .Select(o => new CaptureOrderRow(
                o.Id,
                o.RepId!,
                o.LocationId,
                o.Location.Name,
                o.CapturedAtUtc,
                o.AttributedRepId,
                o.OrderedBy == null ? null : o.OrderedBy.Name,
                o.AttributedRep == null ? null : o.AttributedRep.Name,
                db.SpecialistScopeGroups.Any(g =>
                    g.Assignment.RepId == o.RepId && g.Assignment.AssignedAtUtc <= o.CapturedAtUtc &&
                    (g.Assignment.EndedAtUtc == null || g.Assignment.EndedAtUtc > o.CapturedAtUtc) &&
                    (g.CustomerId == null || g.CustomerId == o.Location.CustomerId) &&
                    (g.TownId == null || g.TownId == o.Location.TownId) &&
                    (g.CountyId == null || g.CountyId == o.Location.Town.CountyId) &&
                    (g.RegionId == null || g.RegionId == o.Location.Town.County.RegionId) &&
                    !g.Profiles.Any(p => !db.LocationProfileLinks.Any(link =>
                        link.LocationId == o.LocationId && link.ProfileId == p.ProfileId))),
                o.Lines.Select(l => new CaptureLine(l.Quantity, l.UnitPrice, l.IsFree, l.IsReward)).ToList()))
            .ToListAsync(cancellationToken);

    private Task<List<CoverWindow>> ReadCoverWindowsAsync(
        string[] ids, DateTimeOffset end, CancellationToken cancellationToken) =>
        (from visit in db.AbsenceVisits.AsNoTracking()
            join due in db.VisitDues on visit.VisitDueId equals due.Id
            where visit.Decision == AbsenceDecision.Cover && visit.DecidedAtUtc < end &&
                visit.CoveringRepId != null && ids.Contains(visit.CoveringRepId) &&
                due.State != VisitDueState.Cancelled
            select new CoverWindow(
                visit.CoveringRepId,
                due.LocationId,
                visit.DecidedAtUtc!.Value,
                due.EndsOn > visit.Absence.EndsOn ? due.EndsOn : visit.Absence.EndsOn))
            .ToListAsync(cancellationToken);

    private static CapturedOrder BuildCapturedOrder(
        CaptureOrderRow order, ILookup<(string?, int), CoverWindow> coversByLocation)
    {
        DateOnly day = BusinessCalendar.DayOf(order.CapturedAtUtc);
        bool isCovering = coversByLocation[(order.RepId, order.LocationId)]
            .Any(cover => cover.DecidedAtUtc <= order.CapturedAtUtc && day <= cover.Until);
        decimal value = order.Lines.Sum(l => Quantities.Cost(l.Quantity, l.UnitPrice ?? 0m));
        decimal units = order.Lines.Where(l => !l.IsFree && !l.IsReward).Sum(l => l.Quantity);
        return new CapturedOrder(
            order.Id, order.RepId, order.LocationName, order.OrderedBy, order.AttributedTo, day, value, units,
            ClassifyRole(order, isCovering));
    }

    private static string ClassifyRole(CaptureOrderRow order, bool isCovering)
    {
        if (order.AttributedRepId == order.RepId)
            return "Own location";
        if (isCovering)
            return "Covering";
        if (order.IsSpecialist)
            return "Specialist";
        return order.OrderedBy is not null ? "Multi-branch" : "Other";
    }
}
