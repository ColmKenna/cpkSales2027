using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Visits;

/// <param name="CoverEndsOn">The last day on which the covering rep can work at the location.</param>
internal sealed record TeamCoverVisit(int LocationId, string Location, string Town, string County, DateOnly CoverEndsOn);

/// <summary>The visits that a rep covers for another one because of one absence.</summary>
/// <param name="Visits">Those that are still to be made, first end first.</param>
internal sealed record TeamCover(
    int AbsenceId, string RepName, string AbsentRepName, IReadOnlyList<TeamCoverVisit> Visits);

/// <param name="NeedsArea">
///     Whether other managers have decided covers, but nobody can say if they are about the manager's reps until the
///     manager chooses an area.
/// </param>
internal sealed record TeamCovers(bool NeedsArea, IReadOnlyList<TeamCover> Covers);

/// <summary>
///     Finds the visits that a manager's reps make for another team because another manager decided so. No rep belongs to a
///     manager, so a manager's reps are those who own an open location in the area that the manager looks after.
/// </summary>
internal sealed class TeamCoverStore(OrderingDbContext db, ManagedAreaStore areas, BusinessCalendar calendar)
{
    public async Task<TeamCovers> ReadAsync(string managerId, CancellationToken cancellationToken = default)
    {
        DateOnly today = calendar.Today;
        var covers = await (
                from cover in db.CoversNow(today)
                where cover.IsOpen && cover.DecidedById != managerId
                join location in db.Locations on cover.LocationId equals location.Id
                orderby cover.EndsOn, location.Name, cover.VisitDueId
                select new
                {
                    cover.AbsenceId,
                    cover.RepId,
                    cover.RepName,
                    cover.AbsentRepId,
                    cover.AbsentRepName,
                    Visit = new TeamCoverVisit(
                        location.Id, location.Name, location.Town.Name, location.Town.County.Name, cover.EndsOn)
                })
            .ToListAsync(cancellationToken);
        if (covers.Count == 0)
            return new TeamCovers(false, []);
        if (!await db.ManagedAreas.AnyAsync(area => area.ManagerId == managerId, cancellationToken))
            return new TeamCovers(true, []);

        string[] repIds = [.. covers.SelectMany(cover => new[] { cover.RepId, cover.AbsentRepId }).Distinct()];
        int[] locationIds = [.. covers.Select(cover => cover.Visit.LocationId).Distinct()];
        IQueryable<Location> own = areas.In(managerId, db.Locations.AsNoTracking().NotClosedForGood());
        HashSet<string?> ownReps =
        [
            .. await db.OwnersNow()
                .Where(owner => repIds.Contains(owner.RepId) && own.Any(l => l.Id == owner.Location.Id))
                .Select(owner => owner.RepId)
                .Distinct()
                .ToListAsync(cancellationToken)
        ];

        // A visit that was left with its earlier owner can be in the area while that rep owns nothing there.
        HashSet<int> ownLocations =
        [
            .. await own.Where(l => locationIds.Contains(l.Id)).Select(l => l.Id).ToListAsync(cancellationToken)
        ];
        return new TeamCovers(false,
        [
            .. covers
                .Where(cover => ownReps.Contains(cover.RepId) && !ownReps.Contains(cover.AbsentRepId) &&
                    !ownLocations.Contains(cover.Visit.LocationId))
                .GroupBy(cover => new { cover.AbsenceId, cover.RepId, cover.RepName, cover.AbsentRepName })
                .OrderBy(group => group.Key.RepName, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(group => group.Key.AbsentRepName, StringComparer.CurrentCultureIgnoreCase)
                .Select(group => new TeamCover(
                    group.Key.AbsenceId,
                    group.Key.RepName,
                    group.Key.AbsentRepName,
                    [.. group.Select(cover => cover.Visit)]))
        ]);
    }
}
