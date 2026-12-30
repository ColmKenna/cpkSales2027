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
    /// <summary>The most locations whose profiles one query reads.</summary>
    private const int LocationsPerRead = 500;

    private sealed class LineAmount
    {
        public required int OrderId { get; init; }
        public required decimal Value { get; init; }
        public required decimal Units { get; init; }
    }

    private sealed record CaptureOrderRow(
        int Id,
        string RepId,
        int LocationId,
        string LocationName,
        int CustomerId,
        int TownId,
        int CountyId,
        int RegionId,
        DateTimeOffset CapturedAtUtc,
        string? AttributedRepId,
        string? OrderedBy,
        string? AttributedTo,
        decimal Value,
        decimal Units)
    {
        public bool IsOwnLocation => AttributedRepId == RepId;
    }

    private sealed record SpecialistScope(
        string RepId,
        DateTimeOffset AssignedAtUtc,
        DateTimeOffset? EndedAtUtc,
        int? CustomerId,
        int? TownId,
        int? CountyId,
        int? RegionId,
        List<int> ProfileIds)
    {
        /// <summary>Whether it was current and matched the order's place. The location's profiles are not checked.</summary>
        public bool MatchesPlaceOf(CaptureOrderRow order) =>
            AssignedAtUtc <= order.CapturedAtUtc && (EndedAtUtc is null || EndedAtUtc > order.CapturedAtUtc) &&
            (CustomerId is null || CustomerId == order.CustomerId) &&
            (TownId is null || TownId == order.TownId) &&
            (CountyId is null || CountyId == order.CountyId) &&
            (RegionId is null || RegionId == order.RegionId);
    }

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
        CapturedOrder[] captures = captured ? await ReadCapturesAsync(ids, period.StartsOn, start, end, cancellationToken) : [];
        return new TeamPerformance(sheet, CalculatePace(period, calendar.Today), actuals, captures);
    }

    private static decimal CalculatePace(TargetPeriodInfo period, DateOnly today)
    {
        int days = period.EndsOn.DayNumber - period.StartsOn.DayNumber + 1;
        return Math.Clamp(today.DayNumber - period.StartsOn.DayNumber + 1, 0, days) / (decimal)days;
    }

    private Task<TeamActual[]> ReadActualsAsync(
        string[] ids, DateTimeOffset start, DateTimeOffset end, CancellationToken cancellationToken) =>
        (from order in db.LocationOrders.AsNoTracking()
            where order.State == LocationOrderState.Accepted && !order.Location.Customer.IsProspect &&
                order.CapturedAtUtc >= start && order.CapturedAtUtc < end &&
                order.AttributedRepId != null && ids.Contains(order.AttributedRepId)
            join line in LineAmounts() on order.Id equals line.OrderId
            group line by order.AttributedRepId
            into rep
            select new TeamActual(rep.Key, rep.Sum(line => line.Value), rep.Sum(line => line.Units)))
        .ToArrayAsync(cancellationToken);

    /// <summary>What each order line adds to a total. The database rounds each line as Quantities.Cost does.</summary>
    private IQueryable<LineAmount> LineAmounts()
    {
        var lines = db.LocationOrderLines.AsNoTracking().Select(l => new
        {
            l.OrderId, Amount = l.Quantity * (l.UnitPrice ?? 0m), Units = l.IsFree || l.IsReward ? 0m : l.Quantity
        });

        // SQL Server's ROUND rounds away from zero. SQLite's uses floating point, so add half a cent and truncate.
        return db.Database.IsSqlServer()
            ? lines.Select(l => new LineAmount
            {
                OrderId = l.OrderId, Value = Math.Round(l.Amount, 2), Units = l.Units
            })
            : lines.Select(l => new { l.OrderId, l.Units, Shifted = l.Amount + (l.Amount < 0 ? -0.005m : 0.005m) })
                .Select(l => new LineAmount
                {
                    OrderId = l.OrderId, Value = l.Shifted - l.Shifted % 0.01m, Units = l.Units
                });
    }

    private async Task<CapturedOrder[]> ReadCapturesAsync(
        string[] ids, DateOnly startsOn, DateTimeOffset start, DateTimeOffset end, CancellationToken cancellationToken)
    {
        List<CaptureOrderRow> orders = await ReadCaptureOrdersAsync(ids, start, end, cancellationToken);
        if (orders.Count == 0)
            return [];

        List<CoverWindow> covers = await ReadCoverWindowsAsync(ids, startsOn, end, cancellationToken);
        ILookup<(string?, int), CoverWindow> coversByLocation = covers.ToLookup(c => (c.CoveringRepId, c.LocationId));
        HashSet<int> covering =
            [.. orders.Where(order => IsCovering(order, coversByLocation)).Select(order => order.Id)];
        CaptureOrderRow[] candidates =
            [.. orders.Where(order => !order.IsOwnLocation && !covering.Contains(order.Id))];
        HashSet<int> specialist = await FindSpecialistOrdersAsync(candidates, start, end, cancellationToken);
        return
        [
            .. orders.Select(order => new CapturedOrder(
                order.Id, order.RepId, order.LocationName, order.OrderedBy, order.AttributedTo,
                BusinessCalendar.DayOf(order.CapturedAtUtc), order.Value, order.Units,
                ClassifyRole(order, covering.Contains(order.Id), specialist.Contains(order.Id))))
        ];
    }

    private Task<List<CaptureOrderRow>> ReadCaptureOrdersAsync(
        string[] ids, DateTimeOffset start, DateTimeOffset end, CancellationToken cancellationToken)
    {
        IQueryable<LineAmount> lines = LineAmounts();
        return db.LocationOrders.AsNoTracking()
            .Where(o => o.State == LocationOrderState.Accepted && !o.Location.Customer.IsProspect &&
                o.CapturedAtUtc >= start && o.CapturedAtUtc < end && ids.Contains(o.RepId))
            .OrderByDescending(o => o.CapturedAtUtc).ThenByDescending(o => o.Id)
            .Select(o => new CaptureOrderRow(
                o.Id,
                o.RepId!,
                o.LocationId,
                o.Location.Name,
                o.Location.CustomerId,
                o.Location.TownId,
                o.Location.Town.CountyId,
                o.Location.Town.County.RegionId,
                o.CapturedAtUtc,
                o.AttributedRepId,
                o.OrderedBy == null ? null : o.OrderedBy.Name,
                o.AttributedRep == null ? null : o.AttributedRep.Name,
                lines.Where(l => l.OrderId == o.Id).Sum(l => l.Value),
                lines.Where(l => l.OrderId == o.Id).Sum(l => l.Units)))
            .ToListAsync(cancellationToken);
    }

    private Task<List<CoverWindow>> ReadCoverWindowsAsync(
        string[] ids, DateOnly startsOn, DateTimeOffset end, CancellationToken cancellationToken) =>
        (from visit in db.AbsenceVisits.AsNoTracking()
            join due in db.VisitDues on visit.VisitDueId equals due.Id
            where visit.Decision == AbsenceDecision.Cover && visit.DecidedAtUtc < end &&
                visit.CoveringRepId != null && ids.Contains(visit.CoveringRepId) &&
                due.State != VisitDueState.Cancelled &&
                (due.EndsOn >= startsOn || visit.Absence.EndsOn >= startsOn)
            select new CoverWindow(
                visit.CoveringRepId,
                due.LocationId,
                visit.DecidedAtUtc!.Value,
                due.EndsOn > visit.Absence.EndsOn ? due.EndsOn : visit.Absence.EndsOn))
            .ToListAsync(cancellationToken);

    /// <summary>The orders that their reps took as specialists, by the scopes that were current at the time.</summary>
    private async Task<HashSet<int>> FindSpecialistOrdersAsync(
        CaptureOrderRow[] orders, DateTimeOffset start, DateTimeOffset end, CancellationToken cancellationToken)
    {
        if (orders.Length == 0)
            return [];

        string[] reps = [.. orders.Select(order => order.RepId).Distinct()];
        List<SpecialistScope> scopes = await db.SpecialistScopeGroups.AsNoTracking()
            .Where(g => reps.Contains(g.Assignment.RepId) && g.Assignment.AssignedAtUtc < end &&
                (g.Assignment.EndedAtUtc == null || g.Assignment.EndedAtUtc > start))
            .Select(g => new SpecialistScope(
                g.Assignment.RepId,
                g.Assignment.AssignedAtUtc,
                g.Assignment.EndedAtUtc,
                g.CustomerId,
                g.TownId,
                g.CountyId,
                g.RegionId,
                g.Profiles.Select(p => p.ProfileId).ToList()))
            .ToListAsync(cancellationToken);
        ILookup<string, SpecialistScope> scopesByRep = scopes.ToLookup(scope => scope.RepId);
        var matches = orders
            .Select(order => (Order: order, Scopes: scopesByRep[order.RepId].Where(s => s.MatchesPlaceOf(order)).ToArray()))
            .Where(match => match.Scopes.Length > 0)
            .ToArray();

        int[] locationIds =
        [
            .. matches.Where(match => match.Scopes.All(scope => scope.ProfileIds.Count > 0))
                .Select(match => match.Order.LocationId).Distinct()
        ];
        HashSet<(int LocationId, int ProfileId)> profiles = await ReadProfilesAsync(locationIds, cancellationToken);
        return
        [
            .. matches.Where(match => match.Scopes.Any(scope =>
                    scope.ProfileIds.All(profile => profiles.Contains((match.Order.LocationId, profile)))))
                .Select(match => match.Order.Id)
        ];
    }

    private async Task<HashSet<(int LocationId, int ProfileId)>> ReadProfilesAsync(
        int[] locationIds, CancellationToken cancellationToken)
    {
        HashSet<(int, int)> profiles = [];
        foreach (int[] batch in locationIds.Chunk(LocationsPerRead))
        {
            var links = await db.LocationProfileLinks.AsNoTracking()
                .Where(link => batch.Contains(link.LocationId))
                .Select(link => new { link.LocationId, link.ProfileId })
                .ToListAsync(cancellationToken);
            profiles.UnionWith(links.Select(link => (link.LocationId, link.ProfileId)));
        }

        return profiles;
    }

    private static bool IsCovering(CaptureOrderRow order, ILookup<(string?, int), CoverWindow> coversByLocation)
    {
        DateOnly day = BusinessCalendar.DayOf(order.CapturedAtUtc);
        return coversByLocation[(order.RepId, order.LocationId)]
            .Any(cover => cover.DecidedAtUtc <= order.CapturedAtUtc && day <= cover.Until);
    }

    private static string ClassifyRole(CaptureOrderRow order, bool isCovering, bool isSpecialist)
    {
        if (order.IsOwnLocation)
            return "Own location";
        if (isCovering)
            return "Covering";
        if (isSpecialist)
            return "Specialist";
        return order.OrderedBy is not null ? "Multi-branch" : "Other";
    }
}
