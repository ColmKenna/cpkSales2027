using Microsoft.EntityFrameworkCore;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Visits;

/// <summary>A visit due that a rep's absence affects.</summary>
/// <param name="EndsOn">Its deadline without the extension that was decided for this absence.</param>
/// <param name="WasScheduledOn">The day off that it was scheduled on, or null.</param>
/// <param name="ScheduledOn">The day that the rep has chosen since, or null while it needs one.</param>
/// <param name="SuggestedExtension">The deadline that it gets when nobody chooses another.</param>
/// <param name="NeedsDecision">Whether nobody has decided, or the absence has grown past the new deadline.</param>
internal sealed record AffectedVisit(
    int Id,
    LocationSummary Location,
    DateOnly StartsOn,
    DateOnly EndsOn,
    DateOnly? WasScheduledOn,
    DateOnly? ScheduledOn,
    AbsenceDecision? Decision,
    DateOnly? ExtendedTo,
    string? CoveringRepId,
    string? CoveringRepName,
    DateOnly SuggestedExtension,
    bool NeedsDecision);

/// <summary>An absence with the visits that it affects, first deadline first.</summary>
/// <param name="Today">The day in Ireland that this was read on.</param>
internal sealed record AbsenceDecisions(
    DateOnly Today, int Id, string RepId, string RepName, AbsentDays Days, IReadOnlyList<AffectedVisit> Visits);

/// <param name="ExtendTo">The new deadline, or null to give each visit the one that is suggested for it.</param>
/// <param name="CoveringRep">Who makes the visits, only for <see cref="AbsenceDecision.Cover" />.</param>
internal sealed record VisitDecision(AbsenceDecision Kind, DateOnly? ExtendTo = null, StaffMember? CoveringRep = null);

internal enum DecideVisitsStatus
{
    Decided,

    /// <summary>The absence was removed or has other days than the caller saw.</summary>
    AbsenceChanged,

    /// <summary>The visits can't get this decision. Nothing is saved.</summary>
    NotAllowed
}

/// <param name="Count">How many visits have the decision now.</param>
/// <param name="Skipped">How many of the chosen visits were left alone, because they don't need it any more.</param>
/// <param name="Problem">Why the decision is not allowed, when that is so.</param>
internal sealed record DecideVisitsResult(
    DecideVisitsStatus Status, int Count = 0, int Skipped = 0, string? Problem = null);

/// <summary>
///     Finds the visits that an absence affects, and keeps what a manager decides about them. An absence affects an open
///     visit of the rep's that has no day when it was scheduled on a day off, or when its deadline falls while they are
///     off. Those that the rep has scheduled again need no decision.
/// </summary>
internal sealed class AbsenceVisitStore(
    OrderingDbContext db, CoverageStore coverage, RepStore reps, TimeProvider timeProvider)
{
    private readonly BusinessCalendar _calendar = new(timeProvider);

    /// <summary>Returns null when there is no such absence for whole days. Part of a day off affects no visits.</summary>
    public async Task<AbsenceDecisions?> FindAsync(int absenceId, CancellationToken cancellationToken = default)
    {
        var absence = await db.PlannedAbsences.AsNoTracking()
            .Where(a => a.Id == absenceId && a.MinutesOff == null)
            .Select(a => new { a.RepId, RepName = a.Rep.Name, a.StartsOn, a.EndsOn })
            .SingleOrDefaultAsync(cancellationToken);
        return absence is null
            ? null
            : new AbsenceDecisions(
                _calendar.Today,
                absenceId,
                absence.RepId,
                absence.RepName,
                new AbsentDays(absence.StartsOn, absence.EndsOn, null),
                await ListAsync(absenceId, absence.RepId, absence.StartsOn, absence.EndsOn, cancellationToken));
    }

    /// <summary>Lists the visits that whole days off affect, first deadline first.</summary>
    public async Task<IReadOnlyList<AffectedVisit>> ListAsync(
        int absenceId, string repId, DateOnly startsOn, DateOnly endsOn, CancellationToken cancellationToken = default)
    {
        DateOnly today = _calendar.Today, lastDeadline = AbsenceRules.LastDeadline(endsOn);
        IQueryable<Location> owned = coverage.OwnedBy(repId);
        var rows = await (
                from due in db.VisitDues.AsNoTracking()
                where due.State == VisitDueState.Open && owned.Any(own => own.Id == due.LocationId)
                join own in db.AbsenceVisits.Where(visit => visit.AbsenceId == absenceId)
                    on due.Id equals own.VisitDueId into decided
                from visit in decided.DefaultIfEmpty()
                where visit.Decision != null ||
                    ((due.ScheduledOn == null || due.ScheduledOn < today) &&
                        (visit != null || (due.EndsOn >= startsOn && due.EndsOn <= lastDeadline)))
                join location in db.Locations on due.LocationId equals location.Id
                orderby due.ExtendedFrom ?? due.EndsOn, location.Name, due.Id
                select new
                {
                    due.Id,
                    Location = new LocationSummary(
                        location.Id,
                        location.Name,
                        new TownSummary(
                            location.TownId,
                            location.Town.Name,
                            location.Town.County.Name,
                            location.Town.County.Region.Name),
                        false),
                    due.StartsOn,
                    PeriodEndsOn = due.ExtendedFrom ?? due.EndsOn,
                    OtherExtension = db.AbsenceVisits
                        .Where(other => other.VisitDueId == due.Id && other.AbsenceId != absenceId)
                        .Max(other => other.ExtendedTo),
                    WasScheduledOn = visit == null ? null : visit.WasScheduledOn,
                    due.ScheduledOn,
                    Decision = visit == null ? null : visit.Decision,
                    ExtendedTo = visit == null ? null : visit.ExtendedTo,
                    CoveringRepId = visit == null ? null : visit.CoveringRepId,
                    CoveringRepName = visit == null ? null : visit.CoveringRep!.Name
                })
            .ToListAsync(cancellationToken);

        return rows.ConvertAll(row =>
        {
            DateOnly deadline = row.OtherExtension > row.PeriodEndsOn ? row.OtherExtension.Value : row.PeriodEndsOn;
            DateOnly? day = row.ScheduledOn >= today ? row.ScheduledOn : null;
            return new AffectedVisit(
                row.Id,
                row.Location,
                row.StartsOn,
                deadline,
                row.WasScheduledOn,
                day,
                row.Decision,
                row.ExtendedTo,
                row.CoveringRepId,
                row.CoveringRepName,
                AbsenceRules.SuggestExtension(deadline, startsOn, endsOn, today),
                day is null && (row.Decision is null || row.ExtendedTo <= endsOn));
        });
    }

    /// <summary>
    ///     Decides about visits that an absence affects, all or none of them. Another decision replaces an earlier one,
    ///     and takes back the deadline that it extended. Doing it again is safe.
    /// </summary>
    /// <param name="seen">The days off that the caller saw, which the decision was based on.</param>
    /// <param name="visitIds">The visits that the caller chose. Those that are not affected any more are skipped.</param>
    /// <param name="onlyUndecided">Whether to skip those that have a decision by now.</param>
    /// <param name="userId">The manager who decides.</param>
    public async Task<DecideVisitsResult> DecideAsync(
        int absenceId,
        AbsentDays seen,
        IReadOnlyCollection<int> visitIds,
        VisitDecision decision,
        bool onlyUndecided,
        string userId,
        CancellationToken cancellationToken = default)
    {
        if (decision is { Kind: AbsenceDecision.Cover, CoveringRep: { } coveringRep })
            await reps.SaveAsync(coveringRep, cancellationToken);
        return await db.InSerializableTransactionAsync(async cancellation =>
        {
            if (await FindAsync(absenceId, cancellation) is not { } absence || absence.Days != seen)
                return new DecideVisitsResult(DecideVisitsStatus.AbsenceChanged);
            if (decision.Kind == AbsenceDecision.Cover &&
                (decision.CoveringRep is null || decision.CoveringRep.Id == absence.RepId))
                return new DecideVisitsResult(
                    DecideVisitsStatus.NotAllowed, Problem: "Choose another rep to cover the visit.");

            HashSet<int> chosenIds = [.. visitIds];
            AffectedVisit[] chosen =
            [
                .. absence.Visits.Where(visit =>
                    chosenIds.Contains(visit.Id) && (!onlyUndecided || visit.NeedsDecision))
            ];
            if (decision is { Kind: AbsenceDecision.Extend, ExtendTo: { } newDeadline } &&
                chosen.Select(visit => AbsenceRules.FindExtensionProblem(
                        newDeadline, visit.EndsOn, seen.EndsOn, _calendar.Today))
                    .FirstOrDefault(problem => problem is not null) is { } problem)
                return new DecideVisitsResult(DecideVisitsStatus.NotAllowed, Problem: problem);

            Dictionary<int, AbsenceVisit> saved = await db.AbsenceVisits
                .Where(visit => visit.AbsenceId == absenceId)
                .ToDictionaryAsync(visit => visit.VisitDueId, cancellation);
            foreach (AffectedVisit visit in chosen)
            {
                if (!saved.TryGetValue(visit.Id, out AbsenceVisit? row))
                    db.AbsenceVisits.Add(row = new AbsenceVisit { AbsenceId = absenceId, VisitDueId = visit.Id });
                row.Decision = decision.Kind;
                row.ExtendedTo = decision.Kind == AbsenceDecision.Extend
                    ? decision.ExtendTo ?? visit.SuggestedExtension
                    : null;
                row.CoveringRepId = decision.Kind == AbsenceDecision.Cover ? decision.CoveringRep!.Id : null;
                (row.DecidedById, row.DecidedAtUtc) = (userId, timeProvider.GetUtcNow());
            }

            await db.SaveChangesAsync(cancellation);
            await UpdateDeadlinesAsync([.. chosen.Select(visit => visit.Id)], cancellation);
            return new DecideVisitsResult(
                DecideVisitsStatus.Decided, chosen.Length, chosenIds.Count - chosen.Length);
        }, cancellationToken);
    }

    /// <summary>
    ///     Gives visits the latest deadline that the decisions about them say, or the end of their Cycle Period when none
    ///     extends it. The caller has saved the decisions, in its serializable transaction.
    /// </summary>
    public async Task UpdateDeadlinesAsync(int[] visitIds, CancellationToken cancellationToken)
    {
        if (visitIds.Length == 0)
            return;

        var visits = await db.VisitDues.Where(due => visitIds.Contains(due.Id))
            .Select(due => new
            {
                Due = due,
                ExtendedTo = db.AbsenceVisits.Where(visit => visit.VisitDueId == due.Id).Max(visit => visit.ExtendedTo)
            })
            .ToListAsync(cancellationToken);
        foreach (var visit in visits)
            visit.Due.SetDeadline(visit.Due.PeriodEndsOn, visit.ExtendedTo);
        await db.SaveChangesAsync(cancellationToken);
    }
}
