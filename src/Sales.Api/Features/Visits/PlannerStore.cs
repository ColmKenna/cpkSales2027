using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Visits;

/// <summary>A visit due with the day that the rep chose for it, or null while they have not.</summary>
/// <param name="IsOverdue">Whether it is still open after its last day.</param>
/// <param name="NeedsDay">Whether the rep still has to choose a day, or another one because that day has passed.</param>
/// <param name="Minutes">How long the rep expects it to take, or null for the location's Visit Duration.</param>
internal sealed record PlannedVisit(
    DateOnly StartsOn,
    DateOnly EndsOn,
    VisitDueState State,
    bool IsOverdue,
    DateOnly? ScheduledOn,
    bool NeedsDay,
    int? Minutes);

/// <summary>A location that the planner shows, with its visits, first deadline first.</summary>
/// <param name="TownPosition">Where Head Office put the town on the map, or null.</param>
/// <param name="Position">The location's own position, or null while it has none.</param>
/// <param name="Closure">When it is closed for a while, now or later, or null.</param>
/// <param name="Minutes">Its Visit Duration, or null when nobody has said.</param>
internal sealed record PlannedLocation(
    LocationSummary Location,
    string Customer,
    GeoPosition? TownPosition,
    GeoPosition? Position,
    ClosedDays? Closure,
    int? Minutes,
    IReadOnlyList<PlannedVisit> Visits);

/// <param name="Today">The day in Ireland that this was read on.</param>
/// <param name="WeekStartsOn">The Monday of the week.</param>
/// <param name="WorkingDay">How much fits in each of the rep's days.</param>
/// <param name="Absences">When the rep is off in the week. They can begin before it and end after it.</param>
internal sealed record RepPlanner(
    DateOnly Today,
    DateOnly WeekStartsOn,
    WorkingDay WorkingDay,
    IReadOnlyList<AbsentDays> Absences,
    IReadOnlyList<PlannedLocation> Locations);

/// <summary>Reads a week of a rep's planner.</summary>
internal sealed class PlannerStore(
    OrderingDbContext db,
    CoverageStore coverage,
    LocationSetupStore setups,
    RepWorkingDayStore workingDays,
    BusinessCalendar calendar)
{
    /// <summary>
    ///     Reads the visits that are scheduled in a week, and those that need a day and can be made by the end of it,
    ///     overdue ones included. They are the visits at the locations that the rep owns: a specialist only helps
    ///     there. Locations without such visits are left out.
    /// </summary>
    /// <param name="day">Any day of the week, or null for this week. It is kept within a year from today.</param>
    public async Task<RepPlanner> ReadAsync(
        string repId, DateOnly? day, CancellationToken cancellationToken = default)
    {
        DateOnly today = calendar.Today;
        DateOnly shown = day ?? today;
        shown = shown < today.AddYears(-1) ? today.AddYears(-1) : shown > today.AddYears(1) ? today.AddYears(1) : shown;
        DateOnly monday = shown.AddDays(-(((int)shown.DayOfWeek + 6) % 7)), sunday = monday.AddDays(6);

        IQueryable<Location> owned = coverage.OwnedBy(repId);
        ILookup<int, PlannedVisit> visits = (await db.VisitDues.AsNoTracking()
                .Where(due => owned.Any(own => own.Id == due.LocationId))
                .Where(due =>
                    (due.State == VisitDueState.Open && (due.ScheduledOn == null || due.ScheduledOn < today) &&
                        due.StartsOn <= sunday) ||
                    (due.State != VisitDueState.Cancelled && due.ScheduledOn >= monday && due.ScheduledOn <= sunday))
                .OrderBy(due => due.EndsOn)
                .Select(due => new
                {
                    due.LocationId,
                    Visit = new PlannedVisit(
                        due.StartsOn,
                        due.EndsOn,
                        due.State,
                        due.State == VisitDueState.Open && due.EndsOn < today,
                        due.ScheduledOn,
                        due.State == VisitDueState.Open && (due.ScheduledOn == null || due.ScheduledOn < today),
                        due.Minutes)
                })
                .ToListAsync(cancellationToken))
            .ToLookup(row => row.LocationId, row => row.Visit);

        int[] locationIds = [.. visits.Select(location => location.Key)];
        var locations = await db.Locations.AsNoTracking()
            .Where(l => locationIds.Contains(l.Id))
            .InListOrder()
            .Select(l => new
            {
                Summary = new LocationSummary(
                    l.Id,
                    l.Name,
                    new TownSummary(l.TownId, l.Town.Name, l.Town.County.Name, l.Town.County.Region.Name),
                    l.PermanentClosures.Any(c => c.ReopenedAtUtc == null)),
                Customer = l.Customer.Name,
                TownLatitude = l.Town.Latitude,
                TownLongitude = l.Town.Longitude,
                Position = db.LocationPositions
                    .Where(p => p.LocationId == l.Id && p.RevertedAtUtc == null)
                    .OrderByDescending(p => p.Id)
                    .Select(p => new { p.Latitude, p.Longitude })
                    .FirstOrDefault(),
                Closure = db.TemporaryClosures
                    .Where(c => c.LocationId == l.Id && c.EndsOn >= today)
                    .Select(c => new { c.StartsOn, c.EndsOn })
                    .FirstOrDefault()
            })
            .ToListAsync(cancellationToken);

        IReadOnlyDictionary<int, int> minutes = await setups.ReadVisitMinutesAsync(locationIds, cancellationToken);
        return new RepPlanner(
            today,
            monday,
            await workingDays.ReadAsync(repId, cancellationToken),
            await db.PlannedAbsences.AsNoTracking()
                .Where(a => a.RepId == repId && a.StartsOn <= sunday && a.EndsOn >= monday)
                .OrderBy(a => a.StartsOn)
                .Select(a => new AbsentDays(a.StartsOn, a.EndsOn, a.MinutesOff))
                .ToListAsync(cancellationToken),
            locations.ConvertAll(l => new PlannedLocation(
                l.Summary,
                l.Customer,
                l is { TownLatitude: { } latitude, TownLongitude: { } longitude }
                    ? new GeoPosition(latitude, longitude)
                    : null,
                l.Position is { } position ? new GeoPosition(position.Latitude, position.Longitude) : null,
                l.Closure is { } closure ? new ClosedDays(closure.StartsOn, closure.EndsOn) : null,
                minutes.TryGetValue(l.Summary.Id, out int duration) ? duration : null,
                [.. visits[l.Summary.Id]])));
    }
}
