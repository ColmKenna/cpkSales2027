using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;

namespace Sales.Api.Features.Visits;

/// <summary>
///     A visit due that another rep makes while the location's owner is off, because a manager decided so. See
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

    /// <summary>The owner, who is off.</summary>
    public required string AbsentRepId { get; init; }
    public required string AbsentRepName { get; init; }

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
    ///     The visits that are a rep's to make: those at the locations that they own, without the ones that somebody else
    ///     covers, and those that they cover. One that was not made is the owner's again when the cover has ended, and one
    ///     that was made stays with the rep who covered it.
    /// </summary>
    public static IQueryable<VisitDue> VisitsOf(this OrderingDbContext db, string repId, DateOnly today)
    {
        IQueryable<LocationOwner> owned = db.OwnersNow().Where(owner => owner.RepId == repId);
        IQueryable<VisitCover> covers = db.AllCovers().Where(cover => cover.EndsOn >= today || cover.IsDone);
        return db.VisitDues.AsNoTracking().Where(due =>
            covers.Any(cover => cover.VisitDueId == due.Id && cover.RepId == repId) ||
            (owned.Any(own => own.Location.Id == due.LocationId) && !covers.Any(cover => cover.VisitDueId == due.Id)));
    }

    /// <summary>
    ///     Every cover, ended ones included. There is none when the location went to another owner, who is not the one that
    ///     is off, or when it was closed for good before the visit.
    /// </summary>
    private static IQueryable<VisitCover> AllCovers(this OrderingDbContext db) =>
        from visit in db.AbsenceVisits.AsNoTracking()
        where visit.Decision == AbsenceDecision.Cover
        join due in db.VisitDues on visit.VisitDueId equals due.Id
        where due.State != VisitDueState.Cancelled &&
            db.OwnersNow().Any(owner => owner.Location.Id == due.LocationId && owner.RepId == visit.Absence.RepId)
        select new VisitCover
        {
            AbsenceId = visit.AbsenceId,
            VisitDueId = due.Id,
            LocationId = due.LocationId,
            RepId = visit.CoveringRepId!,
            RepName = visit.CoveringRep!.Name,
            AbsentRepId = visit.Absence.RepId,
            AbsentRepName = visit.Absence.Rep.Name,
            EndsOn = due.EndsOn > visit.Absence.EndsOn ? due.EndsOn : visit.Absence.EndsOn,
            IsDone = due.State == VisitDueState.Done,
            IsOpen = due.State == VisitDueState.Open
        };
}
