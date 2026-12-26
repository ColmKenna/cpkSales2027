using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;

namespace Sales.Api.Features.Visits;

/// <summary>
///     A visit due that another rep makes while the one who has it is off, because a manager decided so. See
///     <see cref="AbsenceDecision.Cover" />.
/// </summary>
internal sealed class VisitCover
{
    public required int AbsenceId { get; init; }
    public required int VisitDueId { get; init; }
    public required int LocationId { get; init; }

    /// <summary>The rep who makes the visit.</summary>
    public required string RepId { get; init; }
    public required string RepName { get; init; }

    /// <summary>The rep who has the visit and is off: the owner, or the one it was left with or routed to.</summary>
    public required string AbsentRepId { get; init; }
    public required string AbsentRepName { get; init; }

    /// <summary>The manager who decided it last.</summary>
    public required string? DecidedById { get; init; }

    /// <summary>The last day on which the rep can work at the location, as <see cref="AbsenceRules.LastCoverDay" /> says.</summary>
    public required DateOnly EndsOn { get; init; }

    /// <summary>Whether the visit was made.</summary>
    public required bool IsDone { get; init; }

    /// <summary>Whether the visit is still to be made.</summary>
    public required bool IsOpen { get; init; }
}

internal static class VisitCovers
{
    /// <summary>
    ///     The covers that give a rep access to a location today. That begins as soon as a manager decides, and lasts until
    ///     the cover ends, also after the visit, so that the rep can finish the order that they took.
    /// </summary>
    public static IQueryable<VisitCover> CoversNow(this OrderingDbContext db, DateOnly today) =>
        db.AllCovers().Where(cover => cover.EndsOn >= today);

    /// <summary>
    ///     The covers that say who makes a visit: those that go on, and those of visits that were made. Of every other
    ///     visit, that is the rep who has it.
    /// </summary>
    public static IQueryable<VisitCover> CoversThatCount(this OrderingDbContext db, DateOnly today) =>
        db.AllCovers().Where(cover => cover.EndsOn >= today || cover.IsDone);

    /// <summary>
    ///     The visits that are a rep's to make: those that they have, without the ones that somebody else covers, and those
    ///     that they cover. One that was not made is theirs again when the cover has ended, and one that was made stays with
    ///     the rep who covered it.
    /// </summary>
    public static IQueryable<VisitDue> VisitsOf(this OrderingDbContext db, string repId, DateOnly today)
    {
        IQueryable<VisitDue> held = db.VisitsHeldBy(repId);
        IQueryable<VisitCover> covers = db.CoversThatCount(today);
        return db.VisitDues.AsNoTracking().Where(due =>
            covers.Any(cover => cover.VisitDueId == due.Id && cover.RepId == repId) ||
            (held.Any(own => own.Id == due.Id) && !covers.Any(cover => cover.VisitDueId == due.Id)));
    }

    /// <summary>
    ///     The visits that a rep has, whoever covers them: those at the locations that they own, without the ones that were
    ///     left with an earlier owner or routed to somebody else, and those that were left with them or routed to them.
    /// </summary>
    public static IQueryable<VisitDue> VisitsHeldBy(this OrderingDbContext db, string repId)
    {
        IQueryable<LocationOwner> owned = db.OwnersNow().Where(owner => owner.RepId == repId);
        return db.VisitDues.AsNoTracking().Where(due => due.LeftWithId == repId || due.RoutedToId == repId ||
            (due.LeftWithId == null && due.RoutedToId == null && owned.Any(own => own.Location.Id == due.LocationId)));
    }

    /// <summary>
    ///     Every cover, ended ones included. There is none when the visit went to another rep, who is not the one that is
    ///     off, or when the location was closed for good before the visit.
    /// </summary>
    private static IQueryable<VisitCover> AllCovers(this OrderingDbContext db) =>
        from visit in db.AbsenceVisits.AsNoTracking()
        where visit.Decision == AbsenceDecision.Cover
        join due in db.VisitDues on visit.VisitDueId equals due.Id
        where due.State != VisitDueState.Cancelled &&
            (due.LeftWithId == visit.Absence.RepId || due.RoutedToId == visit.Absence.RepId ||
                (due.LeftWithId == null && due.RoutedToId == null && db.OwnersNow().Any(owner =>
                    owner.Location.Id == due.LocationId && owner.RepId == visit.Absence.RepId)))
        select new VisitCover
        {
            AbsenceId = visit.AbsenceId,
            VisitDueId = due.Id,
            LocationId = due.LocationId,
            RepId = visit.CoveringRepId!,
            RepName = visit.CoveringRep!.Name,
            AbsentRepId = visit.Absence.RepId,
            AbsentRepName = visit.Absence.Rep.Name,
            DecidedById = visit.DecidedById,
            EndsOn = due.EndsOn > visit.Absence.EndsOn ? due.EndsOn : visit.Absence.EndsOn,
            IsDone = due.State == VisitDueState.Done,
            IsOpen = due.State == VisitDueState.Open
        };
}
