using Microsoft.EntityFrameworkCore;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Visits;

/// <summary>The first and the last day on which a rep is off.</summary>
/// <param name="MinutesOff">How much of that one day the rep is off, or null for whole days.</param>
internal sealed record AbsentDays(DateOnly StartsOn, DateOnly EndsOn, int? MinutesOff);

internal sealed record RepAbsence(int Id, string RepName, AbsentDays Days);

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
    Ended,

    /// <summary>It was removed, has ended or has other days than the caller saw.</summary>
    AbsenceChanged
}

/// <summary>Records, extends and ends the Planned Absences of reps.</summary>
internal sealed class PlannedAbsenceStore(
    OrderingDbContext db,
    CoverageStore coverage,
    RepStore reps,
    RepWorkingDayStore workingDays,
    TimeProvider timeProvider)
{
    private readonly BusinessCalendar _calendar = new(timeProvider);

    public DateOnly Today => _calendar.Today;

    /// <summary>Lists the absences of all reps that have not ended, first day first.</summary>
    public async Task<IReadOnlyList<RepAbsence>> ListAsync(CancellationToken cancellationToken = default)
    {
        DateOnly today = Today;
        return await db.PlannedAbsences.AsNoTracking()
            .Where(absence => absence.EndsOn >= today)
            .OrderBy(absence => absence.StartsOn).ThenBy(absence => absence.Rep.Name).ThenBy(absence => absence.Id)
            .Select(absence => new RepAbsence(
                absence.Id,
                absence.Rep.Name,
                new AbsentDays(absence.StartsOn, absence.EndsOn, absence.MinutesOff)))
            .ToListAsync(cancellationToken);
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

            if (overlapping.Count == 0)
            {
                db.PlannedAbsences.Add(new PlannedAbsence
                {
                    RepId = rep.Id,
                    StartsOn = wanted.StartsOn,
                    EndsOn = wanted.EndsOn,
                    MinutesOff = wanted.MinutesOff,
                    ChangedById = userId,
                    ChangedAtUtc = timeProvider.GetUtcNow()
                });
            }
            else if (!existing.Contains(wanted))
            {
                PlannedAbsence kept = overlapping[0];
                (kept.StartsOn, kept.EndsOn, kept.MinutesOff) = (wanted.StartsOn, wanted.EndsOn, wanted.MinutesOff);
                (kept.ChangedById, kept.ChangedAtUtc) = (userId, timeProvider.GetUtcNow());
                db.PlannedAbsences.RemoveRange(overlapping.Skip(1));
            }

            int visits = wanted.MinutesOff is null ? await UnscheduleAsync(rep.Id, wanted, cancellation) : 0;
            await db.SaveChangesAsync(cancellation);
            return new RecordAbsenceResult(RecordAbsenceStatus.Recorded, Days: wanted, VisitsOffTheirDay: visits);
        }, cancellationToken);
    }

    /// <summary>
    ///     Ends an absence yesterday, so that the rep works again from today, or removes it when it has not begun before
    ///     today. Visits that lost their day because of it don't get it back.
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

            if (absence.StartsOn >= today)
            {
                db.PlannedAbsences.Remove(absence);
            }
            else
            {
                absence.EndsOn = today.AddDays(-1);
                (absence.ChangedById, absence.ChangedAtUtc) = (userId, timeProvider.GetUtcNow());
            }

            await db.SaveChangesAsync(cancellation);
            return EndAbsenceStatus.Ended;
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

    /// <summary>Takes the rep's visits off the days that they are off, and returns how many visits that were.</summary>
    private async Task<int> UnscheduleAsync(string repId, AbsentDays days, CancellationToken cancellationToken)
    {
        DateOnly from = days.StartsOn > Today ? days.StartsOn : Today;
        IQueryable<Location> owned = coverage.OwnedBy(repId);
        IQueryable<VisitDue> visits = db.VisitDues.Where(due =>
            due.State == VisitDueState.Open && due.ScheduledOn >= from && due.ScheduledOn <= days.EndsOn &&
            owned.Any(own => own.Id == due.LocationId));

        // The rep makes one visit to a location on a day, however many visits due it completes.
        int count = await visits.Select(due => new { due.LocationId, due.ScheduledOn }).Distinct()
            .CountAsync(cancellationToken);
        if (count > 0)
            await visits.ExecuteUpdateAsync(
                due => due.SetProperty(d => d.ScheduledOn, (DateOnly?)null), cancellationToken);
        return count;
    }
}
