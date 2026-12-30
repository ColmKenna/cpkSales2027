using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Visits;

/// <summary>A visit due with the day that the rep chose for it, or null while they have not.</summary>
/// <param name="Id">What a tablet names it by when the rep moves it there.</param>
/// <param name="IsOverdue">Whether it is still open after its last day.</param>
/// <param name="NeedsDay">Whether the rep still has to choose a day, or another one because that day has passed.</param>
/// <param name="ScheduledAtUtc">When it got its day. Those in the same town are made in this order unless the rep chose another.</param>
/// <param name="SequenceNumber">Where the rep put it in the sequence of its day, or null.</param>
/// <param name="Minutes">How long the rep expects it to take, or null for the location's Visit Duration.</param>
/// <param name="IsLeft">Whether the location is somebody else's now, and the visit was left with the rep to finish.</param>
/// <param name="InheritedFrom">Who had it before the location changed hands, while it is open. Otherwise null.</param>
/// <param name="Campaign">The campaign that it is for, or null.</param>
internal sealed record PlannedVisit(
    int Id,
    DateOnly StartsOn,
    DateOnly EndsOn,
    VisitDueState State,
    bool IsOverdue,
    DateOnly? ScheduledOn,
    bool NeedsDay,
    DateTimeOffset? ScheduledAtUtc,
    int? SequenceNumber,
    int? Minutes,
    bool IsLeft,
    string? InheritedFrom,
    CampaignSummary? Campaign);

/// <summary>A rep's part at a location where they cover visits.</summary>
/// <param name="ForRepName">The owner, who is off.</param>
/// <param name="EndsOn">The last day on which the rep can work there.</param>
internal sealed record RepCover(string ForRepName, DateOnly EndsOn);

/// <summary>A visit of the rep's own that another rep makes, because the rep is off.</summary>
/// <param name="RepName">Who makes it.</param>
/// <param name="ScheduledOn">The day that they chose, or null while they have not.</param>
/// <param name="CoverEndsOn">The last day on which they can make it.</param>
internal sealed record HandedOverVisit(
    int LocationId, string Location, string Town, string RepName, DateOnly? ScheduledOn, DateOnly CoverEndsOn);

/// <summary>
///     A stop that the planner shows, with its visits, first deadline first: a location, or a single one-off there. A
///     location with one-offs comes several times.
/// </summary>
/// <param name="TownPosition">Where Head Office put the town on the map, or null.</param>
/// <param name="Position">The location's own position, or null while it has none.</param>
/// <param name="Closure">When it is closed for a while, now or later, or null.</param>
/// <param name="Minutes">What the manager expects for a single one-off, or the location's Visit Duration. Null when nobody has said.</param>
/// <param name="Cover">Null when it is the rep's own, or when the cover has ended.</param>
/// <param name="OneOff">What a manager asked for, or null when these are the location's usual visits.</param>
internal sealed record PlannedLocation(
    LocationSummary Location,
    string Customer,
    GeoPosition? TownPosition,
    GeoPosition? Position,
    ClosedDays? Closure,
    int? Minutes,
    RepCover? Cover,
    OneOffSummary? OneOff,
    IReadOnlyList<PlannedVisit> Visits);

/// <param name="Today">The day in Ireland that this was read on.</param>
/// <param name="WeekStartsOn">The Monday of the week.</param>
/// <param name="WorkingDay">How much fits in each of the rep's days.</param>
/// <param name="Absences">When the rep is off in the week or the next one, to which visits can move. They can begin before and end after.</param>
/// <param name="HandedOver">The rep's own visits that others still have to make, first end of the cover first.</param>
internal sealed record RepPlanner(
    DateOnly Today,
    DateOnly WeekStartsOn,
    WorkingDay WorkingDay,
    IReadOnlyList<AbsentDays> Absences,
    IReadOnlyList<PlannedLocation> Locations,
    IReadOnlyList<HandedOverVisit> HandedOver)
{
    /// <summary>The moves that the rep made on a tablet and that the office overtook, while they are open.</summary>
    public IReadOnlyList<ScheduleConflictSummary> Conflicts { get; init; } = [];
}

/// <summary>Reads a week of a rep's planner.</summary>
internal sealed class PlannerStore(
    OrderingDbContext db,
    LocationSetupStore setups,
    RepWorkingDayStore workingDays,
    BusinessCalendar calendar)
{
    /// <summary>
    ///     Reads the visits that are scheduled in a week, and those that need a day and can be made by the end of it,
    ///     overdue ones included. They are the visits at the locations that the rep owns, those that they cover and those
    ///     that were left with them or routed to them: otherwise a specialist only helps there. Locations without such visits are left out.
    /// </summary>
    /// <param name="day">Any day of the week, or null for this week. It is kept within a year from today.</param>
    /// <param name="weeks">How many weeks to read, from that one on.</param>
    public async Task<RepPlanner> ReadAsync(
        string repId, DateOnly? day, int weeks = 1, CancellationToken cancellationToken = default)
    {
        DateOnly today = calendar.Today;
        DateOnly shown = day ?? today;
        shown = shown < today.AddYears(-1) ? today.AddYears(-1) : shown > today.AddYears(1) ? today.AddYears(1) : shown;
        DateOnly monday = shown.AddDays(-(((int)shown.DayOfWeek + 6) % 7)), sunday = monday.AddDays(weeks * 7 - 1);

        ILookup<int, (int Id, OneOffSummary? OneOff, PlannedVisit Visit)> visits =
            await ReadVisitsAsync(repId, today, monday, sunday, cancellationToken);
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
                    .OrderByDescending(p => p.RepId != null)
                    .ThenByDescending(p => p.CapturedAtUtc)
                    .ThenByDescending(p => p.Id)
                    .Select(p => new { p.Latitude, p.Longitude })
                    .FirstOrDefault(),
                Closure = db.TemporaryClosures
                    .Where(c => c.LocationId == l.Id && c.EndsOn >= today)
                    .Select(c => new { c.StartsOn, c.EndsOn })
                    .FirstOrDefault()
            })
            .ToListAsync(cancellationToken);

        ILookup<int, VisitCover> covers =
            (await db.CoversNow(today).Where(cover => cover.RepId == repId).ToListAsync(cancellationToken))
            .ToLookup(cover => cover.LocationId);
        IReadOnlyDictionary<int, int> minutes = await setups.ReadVisitMinutesAsync(locationIds, cancellationToken);
        return new RepPlanner(
            today,
            monday,
            await workingDays.ReadAsync(repId, cancellationToken),
            await db.PlannedAbsences.AsNoTracking()
                .Where(a => a.RepId == repId && a.StartsOn <= sunday.AddDays(7) && a.EndsOn >= monday)
                .OrderBy(a => a.StartsOn)
                .Select(a => new AbsentDays(a.StartsOn, a.EndsOn, a.MinutesOff))
                .ToListAsync(cancellationToken),
            [
                .. from l in locations
                from stop in visits[l.Summary.Id].GroupBy(row => row.OneOff?.Id).OrderBy(stop => stop.Key is not null)
                let oneOff = stop.First().OneOff
                select new PlannedLocation(
                    l.Summary,
                    l.Customer,
                    l is { TownLatitude: { } latitude, TownLongitude: { } longitude }
                        ? new GeoPosition(latitude, longitude)
                        : null,
                    l.Position is { } position ? new GeoPosition(position.Latitude, position.Longitude) : null,
                    l.Closure is { } closure ? new ClosedDays(closure.StartsOn, closure.EndsOn) : null,
                    oneOff?.Minutes ?? (minutes.TryGetValue(l.Summary.Id, out int duration) ? duration : null),
                    Describe(covers[l.Summary.Id].Where(cover => stop.Any(row => row.Id == cover.VisitDueId))),
                    oneOff,
                    [.. stop.Select(row => row.Visit)])
            ],
            await ReadHandedOverAsync(repId, today, cancellationToken));
    }

    /// <summary>Reads the visits of the weeks that are shown and those that need a day by then, by location.</summary>
    private async Task<ILookup<int, (int Id, OneOffSummary? OneOff, PlannedVisit Visit)>> ReadVisitsAsync(
        string repId, DateOnly today, DateOnly monday, DateOnly sunday, CancellationToken cancellationToken)
    {
        IQueryable<CampaignSummary> campaigns = db.CampaignSummaries();
        IQueryable<OneOffSummary> oneOffs = db.OneOffSummaries();
        return (await db.VisitsOf(repId, today)
                .Where(due =>
                    (due.State == VisitDueState.Open && (due.ScheduledOn == null || due.ScheduledOn < today) &&
                        due.StartsOn <= sunday) ||
                    (due.State != VisitDueState.Cancelled && due.ScheduledOn >= monday && due.ScheduledOn <= sunday))
                .OrderBy(due => due.EndsOn)
                .Select(due => new
                {
                    due.Id,
                    due.LocationId,
                    OneOff = oneOffs.FirstOrDefault(oneOff => oneOff.Id == due.Id),
                    Visit = new PlannedVisit(
                        due.Id,
                        due.StartsOn,
                        due.EndsOn,
                        due.State,
                        due.State == VisitDueState.Open && due.EndsOn < today,
                        due.ScheduledOn,
                        due.State == VisitDueState.Open && (due.ScheduledOn == null || due.ScheduledOn < today),
                        due.ScheduledAtUtc,
                        due.SequenceNumber,
                        due.Minutes,
                        due.LeftWithId == repId,
                        due.State == VisitDueState.Open ? due.InheritedFrom!.Name : null,
                        campaigns.FirstOrDefault(campaign => campaign.Id == due.CampaignId))
                })
                .ToListAsync(cancellationToken))
            .ToLookup(row => row.LocationId, row => (row.Id, row.OneOff, row.Visit));
    }

    /// <summary>Puts some of a rep's covers at one location together. Returns null when there are none.</summary>
    public static RepCover? Describe(IEnumerable<VisitCover> covers) =>
        covers.MaxBy(cover => cover.EndsOn) is { } last ? new RepCover(last.AbsentRepName, last.EndsOn) : null;

    private async Task<IReadOnlyList<HandedOverVisit>> ReadHandedOverAsync(
        string repId, DateOnly today, CancellationToken cancellationToken) =>
        await (
                from cover in db.CoversNow(today)
                where cover.AbsentRepId == repId && cover.IsOpen
                join due in db.VisitDues on cover.VisitDueId equals due.Id
                join location in db.Locations on cover.LocationId equals location.Id
                orderby cover.EndsOn, location.Name, due.Id
                select new HandedOverVisit(
                    location.Id,
                    location.Name,
                    location.Town.Name,
                    cover.RepName,
                    due.ScheduledOn >= today ? due.ScheduledOn : null,
                    cover.EndsOn))
            .ToListAsync(cancellationToken);
}
