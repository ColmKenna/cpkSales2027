using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Visits;

/// <summary>
///     The visit that a location waits for while a manager reassigns it. One Call completes everything that is open there,
///     so it is one visit however many visits due that is.
/// </summary>
/// <param name="EndsOn">The first deadline.</param>
/// <param name="IsOverdue">Whether that has passed.</param>
/// <param name="ScheduledOn">The next day that a rep plans to visit on, or null.</param>
/// <param name="HeldBy">Who has the visit now when it is not the owner: a covering rep, or one it was left with.</param>
internal sealed record OpenVisit(
    int LocationId, DateOnly EndsOn, bool IsOverdue, DateOnly? ScheduledOn, string? HeldBy);

/// <summary>An open visit at a location that is about to go to another rep.</summary>
internal sealed record MovingVisit(BatchLocation At, OpenVisit Visit);

/// <summary>The open visits at all the locations that go to another rep together.</summary>
/// <param name="Items">First deadline first. Empty when there are too many to choose from one by one.</param>
internal sealed record MovingVisits(int Count, IReadOnlyList<MovingVisit> Items)
{
    public static readonly MovingVisits None = new(0, []);
}

/// <summary>What a manager decided about the open visits of locations that go to another rep.</summary>
/// <param name="LeaveAll">Whether every visit stays with the rep who has it now.</param>
/// <param name="LeaveAt">The locations whose visits stay when not all do. Those of the others move.</param>
internal sealed record VisitChoice(bool LeaveAll, HashSet<int>? LeaveAt)
{
    public bool LeavesAny => LeaveAll || LeaveAt is { Count: > 0 };

    public bool Leaves(int locationId) => LeaveAll || LeaveAt?.Contains(locationId) == true;
}

/// <summary>
///     What happens to open visits when their location goes to another rep. They move with it, without the day that the
///     previous rep chose, or a manager leaves them with that rep, who then finishes them.
/// </summary>
internal static class VisitHandovers
{
    /// <summary>
    ///     The visits that a rep has to finish at locations that went to somebody else, and those that they made today or
    ///     before the deadline.
    /// </summary>
    public static IQueryable<VisitDue> LeftVisits(this OrderingDbContext db, string repId, DateOnly today) =>
        db.VisitsElsewhere(repId, today).Where(due => due.LeftWithId == repId);

    /// <summary>
    ///     The visits that a rep has to make at locations that are not theirs, because they were left with them or routed
    ///     to them, and those that they made today or before the deadline. They give access to the location, also after
    ///     the visit, so that the rep can finish the order that they took.
    /// </summary>
    public static IQueryable<VisitDue> VisitsElsewhere(this OrderingDbContext db, string repId, DateOnly today)
    {
        DateTimeOffset startOfToday = BusinessCalendar.StartOf(today);
        return db.VisitDues.AsNoTracking().Where(due => (due.LeftWithId == repId || due.RoutedToId == repId) &&
            (due.State == VisitDueState.Open ||
                (due.State == VisitDueState.Done && db.Calls.Any(call =>
                    call.Id == due.CallId && call.RepId == repId &&
                    (due.EndsOn >= today || call.CapturedAtUtc >= startOfToday)))));
    }

    /// <summary>Reads which of some locations have an open visit to decide about, by location.</summary>
    public static async Task<IReadOnlyList<OpenVisit>> ReadOpenVisitsAsync(
        this OrderingDbContext db, IQueryable<Location> locations, DateOnly today, CancellationToken cancellationToken)
    {
        IQueryable<VisitCover> covers = db.CoversNow(today);
        var visits = await db.VisitsToHandOver(locations, today)
            .OrderBy(due => due.EndsOn)
            .Select(due => new
            {
                due.LocationId,
                due.EndsOn,
                ScheduledOn = due.ScheduledOn >= today ? due.ScheduledOn : null,
                CoveredBy = covers.Where(cover => cover.VisitDueId == due.Id).Select(cover => cover.RepName)
                    .FirstOrDefault(),
                LeftWith = due.LeftWith!.Name
            })
            .ToListAsync(cancellationToken);
        return
        [
            .. visits.GroupBy(visit => visit.LocationId).Select(visit => new OpenVisit(
                visit.Key,
                visit.First().EndsOn,
                visit.First().EndsOn < today,
                visit.Min(due => due.ScheduledOn),
                visit.Select(due => due.CoveredBy ?? due.LeftWith).FirstOrDefault(name => name is not null)))
        ];
    }

    /// <summary>
    ///     Reads who the open visits at some locations were left with, by location. Null among them stands for the owner.
    /// </summary>
    public static async Task<ILookup<int, string?>> ReadVisitHoldersAsync(
        this OrderingDbContext db, IQueryable<Location> locations, DateOnly today, CancellationToken cancellationToken) =>
        (await db.VisitsToHandOver(locations, today)
            .Select(due => new { due.LocationId, due.LeftWithId })
            .Distinct()
            .ToListAsync(cancellationToken))
        .ToLookup(visit => visit.LocationId, visit => visit.LeftWithId);

    /// <summary>Reads the open visits that <see cref="SaveNewOwnersAsync" /> would hand over, for a manager to decide about.</summary>
    /// <param name="locations">The locations that get another owner.</param>
    public static async Task<MovingVisits> ReadMovingVisitsAsync(
        this OrderingDbContext db, IQueryable<Location> locations, DateOnly today, CancellationToken cancellationToken)
    {
        IReadOnlyList<OpenVisit> visits = await db.ReadOpenVisitsAsync(locations, today, cancellationToken);
        if (visits.Count is 0 or > BatchLimits.MaxLocations)
            return new MovingVisits(visits.Count, []);

        int[] ids = [.. visits.Select(visit => visit.LocationId)];
        Dictionary<int, BatchLocation> places = await db.Locations.AsNoTracking()
            .Where(location => ids.Contains(location.Id))
            .ToBatchLocations()
            .ToDictionaryAsync(place => place.Location.Id, cancellationToken);
        return new MovingVisits(
            visits.Count, [.. visits.Select(visit => new MovingVisit(places[visit.LocationId], visit))]);
    }

    /// <summary>
    ///     Saves new assignments, and hands over the open visits of the locations that get another owner by them. The
    ///     caller has a serializable transaction, and has not saved the assignments yet.
    /// </summary>
    /// <param name="locations">Every location that can get another owner.</param>
    /// <param name="choice">
    ///     Which visits stay with the rep who has them now. Null when nobody was asked: then all move, except those that
    ///     were left with a rep before.
    /// </param>
    public static async Task SaveNewOwnersAsync(
        this OrderingDbContext db,
        IQueryable<Location> locations,
        DateOnly today,
        VisitChoice? choice,
        CancellationToken cancellationToken)
    {
        IQueryable<VisitCover> covers = db.CoversNow(today);
        IQueryable<LocationOwner> owners = db.OwnersNow();
        var before = await db.VisitsToHandOver(locations, today)
            .Select(due => new
            {
                due.Id,
                due.LocationId,
                OwnerId = owners.Where(owner => owner.Location.Id == due.LocationId).Select(owner => owner.RepId)
                    .FirstOrDefault(),
                CoveringRepId = covers.Where(cover => cover.VisitDueId == due.Id).Select(cover => cover.RepId)
                    .FirstOrDefault()
            })
            .ToDictionaryAsync(visit => visit.Id, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        if (before.Count == 0)
            return;

        int[] locationIds = [.. before.Values.Select(visit => visit.LocationId).Distinct()];
        Dictionary<int, string?> newOwners = await owners.Where(owner => locationIds.Contains(owner.Location.Id))
            .Select(owner => new { owner.Location.Id, owner.RepId })
            .ToDictionaryAsync(owner => owner.Id, owner => owner.RepId, cancellationToken);
        int[] changedIds =
            [.. before.Values.Where(visit => visit.OwnerId != newOwners[visit.LocationId]).Select(visit => visit.Id)];

        List<int> moved = [];
        foreach (VisitDue due in await db.VisitDues.Where(due => changedIds.Contains(due.Id)).ToListAsync(cancellationToken))
        {
            string? newOwnerId = newOwners[due.LocationId], holderId = due.LeftWithId ?? before[due.Id].OwnerId;
            bool stays = choice?.Leaves(due.LocationId) ?? due.LeftWithId is not null;
            if (stays || holderId == newOwnerId)
            {
                // Someone who owns the location has nothing to finish for anybody else.
                due.LeftWithId = holderId == newOwnerId ? null : holderId;
                continue;
            }

            moved.Add(due.Id);
            (due.LeftWithId, due.InheritedFromId) = (null, holderId ?? due.InheritedFromId);

            // The rep who makes the visit chooses the day.
            if ((before[due.Id].CoveringRepId ?? holderId) != newOwnerId)
                (due.ScheduledOn, due.Minutes) = (null, null);
        }

        // Covers were for the previous rep, and must not come back when the location does.
        foreach (AbsenceVisit cover in await db.AbsenceVisits
                     .Where(visit => moved.Contains(visit.VisitDueId) && visit.Decision == AbsenceDecision.Cover)
                     .ToListAsync(cancellationToken))
            (cover.Decision, cover.CoveringRepId) = (AbsenceDecision.Keep, null);
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    ///     The open visits that have begun, that a rep chose a day for or that were left with one. Later ones are not
    ///     anybody's yet, so they are simply the next owner's. One-offs that were routed to a rep don't depend on the owner.
    /// </summary>
    private static IQueryable<VisitDue> VisitsToHandOver(
        this OrderingDbContext db, IQueryable<Location> locations, DateOnly today) =>
        db.VisitDues.AsNoTracking().Where(due => due.State == VisitDueState.Open && due.RoutedToId == null &&
            (due.StartsOn <= today || due.ScheduledOn != null || due.LeftWithId != null) &&
            locations.Any(location => location.Id == due.LocationId));
}
