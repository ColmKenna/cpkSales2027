using Microsoft.EntityFrameworkCore;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Visits;

/// <summary>The first and the last day on which a rep is off.</summary>
/// <param name="MinutesOff">How much of that one day the rep is off, or null for whole days.</param>
internal sealed record AbsentDays(DateOnly StartsOn, DateOnly EndsOn, int? MinutesOff);

/// <param name="AffectedVisits">How many visits the rep can't make as planned, decided ones included.</param>
/// <param name="UndecidedVisits">How many of them need a manager's decision.</param>
/// <param name="CoveredVisits">How many of them another rep still covers.</param>
internal sealed record RepAbsence(
    int Id,
    string RepName,
    AbsentDays Days,
    int AffectedVisits = 0,
    int UndecidedVisits = 0,
    int CoveredVisits = 0);

/// <summary>A visit that waits for a manager's decision, because the rep who has it is off.</summary>
internal sealed record UndecidedVisit(int AbsenceId, string RepId, AffectedVisit Visit);

internal enum RecordAbsenceStatus
{
    /// <summary>The rep is off on these days now.</summary>
    Recorded,

    /// <summary>The days can't be saved. See <see cref="AbsenceRules" />.</summary>
    NotAllowed,

    /// <summary>The rep is already off on some of the days. Nothing is saved until the caller extends that absence.</summary>
    Overlaps
}

/// <param name="Problem">Why the days can't be saved, when that is so.</param>
/// <param name="Days">What is recorded now, which is more than was asked for when an absence was extended.</param>
/// <param name="VisitsOffTheirDay">How many visits lost their day and need another.</param>
/// <param name="Existing">The absences in the way, first day first, when there are any.</param>
/// <param name="Extended">What they would become together, or null when they have all of the days already.</param>
internal sealed record RecordAbsenceResult(
    RecordAbsenceStatus Status,
    string? Problem = null,
    AbsentDays? Days = null,
    int VisitsOffTheirDay = 0,
    IReadOnlyList<AbsentDays>? Existing = null,
    AbsentDays? Extended = null);

internal enum EndAbsenceStatus
{
    /// <summary>The rep works again from today. The days before that stay.</summary>
    Ended,

    /// <summary>It had not begun before today, so nothing is left of it.</summary>
    Removed,

    /// <summary>It was removed, has ended or has other days than the caller saw.</summary>
    AbsenceChanged
}

/// <summary>Records, extends and ends the Planned Absences of reps.</summary>
internal sealed class PlannedAbsenceStore(
    OrderingDbContext db,
    RepStore reps,
    RepWorkingDayStore workingDays,
    AbsenceVisitStore visits,
    TimeProvider timeProvider)
{
    /// <summary>How long an absence that has ended is listed while visits still need a decision.</summary>
    private const int DaysToDecide = 28;

    private readonly BusinessCalendar _calendar = new(timeProvider);

    public DateOnly Today => _calendar.Today;

    /// <summary>
    ///     Lists the absences of all reps that have not ended, first day first, those that ended lately and still need a
    ///     decision about a visit, and those because of which another rep still covers one.
    /// </summary>
    public async Task<IReadOnlyList<RepAbsence>> ListAsync(CancellationToken cancellationToken = default)
    {
        DateOnly today = Today;
        List<RepAbsence> listed = [];
        foreach ((RepAbsence absence, _, IReadOnlyList<AffectedVisit> affected) in await ReadAsync(cancellationToken))
        {
            int undecided = affected.Count(visit => visit.NeedsDecision);
            int covered = affected.Count(visit => visit.CoverEndsOn >= today);
            if (absence.Days.EndsOn >= today || undecided > 0 || covered > 0)
                listed.Add(absence with
                {
                    AffectedVisits = affected.Count, UndecidedVisits = undecided, CoveredVisits = covered
                });
        }

        return listed;
    }

    /// <summary>Lists the visits that <see cref="ListAsync" /> counts as undecided, those of the first absence first.</summary>
    public Task<IReadOnlyList<UndecidedVisit>> ListUndecidedAsync(CancellationToken cancellationToken = default) =>
        ListUndecidedAsync(null, null, cancellationToken);

    /// <summary>Restricts decisions by the visit's location and the absent rep, independently of who covers it.</summary>
    public Task<IReadOnlyList<UndecidedVisit>> ListUndecidedAsync(
        IQueryable<Location>? area, string? repId, CancellationToken cancellationToken = default)
    {
        IQueryable<PlannedAbsence> wholeDays = Listable().Where(absence => absence.MinutesOff == null);
        if (repId is not null)
            wholeDays = wholeDays.Where(absence => absence.RepId == repId);
        IQueryable<VisitDue> dues = db.VisitDues.AsNoTracking();
        if (area is not null)
            dues = dues.Where(due => area.Any(location => location.Id == due.LocationId));
        return visits.ListUndecidedAsync(wholeDays, dues, cancellationToken);
    }

    private IQueryable<PlannedAbsence> Listable()
    {
        DateOnly today = Today, earliest = today.AddDays(-DaysToDecide);
        IQueryable<VisitCover> covers = db.CoversNow(today);
        return db.PlannedAbsences.AsNoTracking().Where(absence => absence.EndsOn >= earliest ||
            covers.Any(cover => cover.AbsenceId == absence.Id && cover.IsOpen));
    }

    /// <summary>Reads the absences that <see cref="ListAsync" /> can list, with the visits that they affect.</summary>
    private async Task<IReadOnlyList<(RepAbsence Absence, string RepId, IReadOnlyList<AffectedVisit> Visits)>> ReadAsync(
        CancellationToken cancellationToken)
    {
        var absences = await Listable()
            .OrderBy(absence => absence.StartsOn).ThenBy(absence => absence.Rep.Name).ThenBy(absence => absence.Id)
            .Select(absence => new
            {
                absence.Id,
                absence.RepId,
                RepName = absence.Rep.Name,
                Days = new AbsentDays(absence.StartsOn, absence.EndsOn, absence.MinutesOff)
            })
            .ToListAsync(cancellationToken);

        List<(RepAbsence, string, IReadOnlyList<AffectedVisit>)> read = [];
        foreach (var absence in absences)
        {
            IReadOnlyList<AffectedVisit> affected = absence.Days.MinutesOff is null
                ? await visits.ListAsync(
                    absence.Id, absence.RepId, absence.Days.StartsOn, absence.Days.EndsOn, cancellationToken)
                : [];
            read.Add((new RepAbsence(absence.Id, absence.RepName, absence.Days), absence.RepId, affected));
        }

        return read;
    }

    /// <summary>
    ///     Records an absence, and takes the rep's visits off the days on which they are off. An absence that overlaps is
    ///     only extended once the caller has seen what it becomes. Doing it again is safe.
    /// </summary>
    /// <param name="extended">What the caller agreed to extend the overlapping absences to, or null.</param>
    /// <param name="userId">The manager who records it.</param>
    public async Task<RecordAbsenceResult> RecordAsync(
        StaffMember rep,
        AbsentDays days,
        AbsentDays? extended,
        string userId,
        CancellationToken cancellationToken = default)
    {
        WorkingDay workingDay = await workingDays.ReadAsync(rep.Id, cancellationToken);
        if (AbsenceRules.FindProblem(days.StartsOn, days.EndsOn, days.MinutesOff, Today, workingDay.Minutes) is { } problem)
            return new RecordAbsenceResult(RecordAbsenceStatus.NotAllowed, problem);

        await reps.SaveAsync(rep, cancellationToken);
        return await db.InSerializableTransactionAsync(async cancellation =>
        {
            List<PlannedAbsence> overlapping = await db.PlannedAbsences
                .Where(a => a.RepId == rep.Id && a.StartsOn <= days.EndsOn && a.EndsOn >= days.StartsOn)
                .OrderBy(a => a.StartsOn)
                .ToListAsync(cancellation);
            AbsentDays[] existing =
                [.. overlapping.Select(a => new AbsentDays(a.StartsOn, a.EndsOn, a.MinutesOff))];
            AbsentDays wanted = Combine(existing, days);
            if (existing.Length > 0 && !existing.Contains(days) && extended != wanted)
                return new RecordAbsenceResult(
                    RecordAbsenceStatus.Overlaps,
                    Existing: existing,
                    Extended: existing.Contains(wanted) ? null : wanted);

            PlannedAbsence absence;
            if (overlapping.Count == 0)
            {
                db.PlannedAbsences.Add(absence = new PlannedAbsence
                {
                    RepId = rep.Id,
                    StartsOn = wanted.StartsOn,
                    EndsOn = wanted.EndsOn,
                    MinutesOff = wanted.MinutesOff,
                    ChangedById = userId,
                    ChangedAtUtc = timeProvider.GetUtcNow()
                });
            }
            else if (Array.IndexOf(existing, wanted) is var same and >= 0)
            {
                absence = overlapping[same];
            }
            else
            {
                absence = overlapping[0];
                (absence.StartsOn, absence.EndsOn, absence.MinutesOff) =
                    (wanted.StartsOn, wanted.EndsOn, wanted.MinutesOff);
                (absence.ChangedById, absence.ChangedAtUtc) = (userId, timeProvider.GetUtcNow());
                await TakeInAsync(absence, overlapping[1..], cancellation);
            }

            int unscheduled = wanted.MinutesOff is null ? await UnscheduleAsync(absence, cancellation) : 0;
            await db.SaveChangesAsync(cancellation);
            return new RecordAbsenceResult(RecordAbsenceStatus.Recorded, Days: wanted, VisitsOffTheirDay: unscheduled);
        }, cancellationToken);
    }

    /// <summary>
    ///     Ends an absence yesterday, so that the rep works again from today, or removes it when it has not begun before
    ///     today. Visits that lost their day because of it don't get it back. Removing an absence also takes back what
    ///     was decided because of it. The decisions about one that had begun stay, and so do its covers.
    /// </summary>
    /// <param name="seen">The days that the caller saw, so that nobody's change is undone unseen.</param>
    public Task<EndAbsenceStatus> EndAsync(
        int id, AbsentDays seen, string userId, CancellationToken cancellationToken = default) =>
        db.InSerializableTransactionAsync(async cancellation =>
        {
            DateOnly today = Today;
            PlannedAbsence? absence = await db.PlannedAbsences.SingleOrDefaultAsync(a => a.Id == id, cancellation);
            if (absence is null || absence.EndsOn < today ||
                new AbsentDays(absence.StartsOn, absence.EndsOn, absence.MinutesOff) != seen)
                return EndAbsenceStatus.AbsenceChanged;

            List<AbsenceVisit> decisions =
                await db.AbsenceVisits.Where(visit => visit.AbsenceId == id).ToListAsync(cancellation);
            if (absence.StartsOn >= today)
            {
                await visits.ClearDaysAsync(
                    await db.CoversNow(today).Where(cover => cover.AbsenceId == id && cover.IsOpen)
                        .Select(cover => cover.VisitDueId)
                        .ToListAsync(cancellation),
                    cancellation);
                db.AbsenceVisits.RemoveRange(decisions);
                db.PlannedAbsences.Remove(absence);
            }
            else
            {
                // The rep works on these days after all, so they can schedule the visits again.
                db.AbsenceVisits.RemoveRange(
                    decisions.Where(visit => visit.Decision is null && visit.WasScheduledOn >= today));
                absence.EndsOn = today.AddDays(-1);
                (absence.ChangedById, absence.ChangedAtUtc) = (userId, timeProvider.GetUtcNow());
            }

            await db.SaveChangesAsync(cancellation);
            await visits.UpdateDeadlinesAsync([.. decisions.Select(visit => visit.VisitDueId)], cancellation);
            return absence.StartsOn >= today ? EndAbsenceStatus.Removed : EndAbsenceStatus.Ended;
        }, cancellationToken);

    /// <summary>
    ///     What absences and the days that overlap them become together. Part of a day adds nothing to a day off, and
    ///     replaces another part of the same day.
    /// </summary>
    private static AbsentDays Combine(AbsentDays[] existing, AbsentDays days)
    {
        if (days.MinutesOff is not null)
            return existing.FirstOrDefault(absence => absence.MinutesOff is null) ?? days;

        return new AbsentDays(
            existing.Select(absence => absence.StartsOn).Append(days.StartsOn).Min(),
            existing.Select(absence => absence.EndsOn).Append(days.EndsOn).Max(),
            MinutesOff: null);
    }

    /// <summary>
    ///     Moves the visits of absences to the one that takes them in, and removes the others. The latest decision about
    ///     a visit counts.
    /// </summary>
    private async Task TakeInAsync(
        PlannedAbsence kept, IReadOnlyCollection<PlannedAbsence> others, CancellationToken cancellationToken)
    {
        if (others.Count == 0)
            return;

        int[] ids = [kept.Id, .. others.Select(absence => absence.Id)];
        List<AbsenceVisit> affected =
            await db.AbsenceVisits.Where(visit => ids.Contains(visit.AbsenceId)).ToListAsync(cancellationToken);
        AbsenceVisit[] latest =
        [
            .. affected.GroupBy(visit => visit.VisitDueId)
                .Select(visit => visit.OrderByDescending(v => v.DecidedAtUtc).ThenByDescending(v => v.Id).First())
        ];

        // One at a time, as a visit has one row in each absence.
        db.AbsenceVisits.RemoveRange(affected.Except(latest));
        await db.SaveChangesAsync(cancellationToken);
        foreach (AbsenceVisit visit in latest)
            visit.AbsenceId = kept.Id;
        await db.SaveChangesAsync(cancellationToken);
        db.PlannedAbsences.RemoveRange(others);
        await db.SaveChangesAsync(cancellationToken);
        await visits.UpdateDeadlinesAsync([.. latest.Select(visit => visit.VisitDueId)], cancellationToken);
    }

    /// <summary>
    ///     Takes the visits that the rep makes off the days that they are off, and returns how many visits that is.
    ///     Remembers which of them are the rep's own. One that they cover stays with the absence that it is covered for.
    /// </summary>
    private async Task<int> UnscheduleAsync(PlannedAbsence absence, CancellationToken cancellationToken)
    {
        DateOnly from = absence.StartsOn > Today ? absence.StartsOn : Today, until = absence.EndsOn;
        IQueryable<VisitDue> held = db.VisitsHeldBy(absence.RepId);
        var lost = await db.VisitsOf(absence.RepId, Today)
            .Where(due => due.State == VisitDueState.Open && due.ScheduledOn >= from && due.ScheduledOn <= until)
            .Select(due => new
            {
                due.Id, due.LocationId, due.ScheduledOn, IsOwn = held.Any(own => own.Id == due.Id)
            })
            .ToListAsync(cancellationToken);
        if (lost.Count == 0)
            return 0;

        Dictionary<int, AbsenceVisit> known = await db.AbsenceVisits.Where(visit => visit.AbsenceId == absence.Id)
            .ToDictionaryAsync(visit => visit.VisitDueId, cancellationToken);
        foreach (var due in lost.Where(due => due.IsOwn))
        {
            if (!known.TryGetValue(due.Id, out AbsenceVisit? visit))
                db.AbsenceVisits.Add(visit = new AbsenceVisit { Absence = absence, VisitDueId = due.Id });
            visit.WasScheduledOn = due.ScheduledOn;
        }

        int[] ids = [.. lost.Select(due => due.Id)];
        await db.VisitDues.Where(due => ids.Contains(due.Id)).ExecuteUpdateAsync(
            due => due.SetProperty(d => d.ScheduledOn, (DateOnly?)null), cancellationToken);

        // The rep makes one visit to a location on a day, however many visits due it completes.
        return lost.DistinctBy(due => (due.LocationId, due.ScheduledOn)).Count();
    }
}
