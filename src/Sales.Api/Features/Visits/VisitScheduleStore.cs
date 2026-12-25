using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;

namespace Sales.Api.Features.Visits;

internal enum ScheduleVisitStatus
{
    /// <summary>The visit is on the day now, or has no day any more.</summary>
    Saved,

    /// <summary>The location is not the rep's.</summary>
    NotFound,

    /// <summary>The visit can't be made on that day. See <see cref="VisitDayRules" />.</summary>
    NotAllowed,

    /// <summary>The day is after the deadline, which the rep has not confirmed. Nothing is saved.</summary>
    Late,

    /// <summary>The visit is not on the day that the rep saw, or was made or cancelled since.</summary>
    VisitChanged
}

/// <param name="Location">The location's name, when it is the rep's.</param>
/// <param name="DueBy">The deadline that the day is after, when the rep has to confirm that.</param>
/// <param name="Problem">Why the visit can't be made on that day, when that is so.</param>
internal sealed record ScheduleVisitResult(
    ScheduleVisitStatus Status, string? Location = null, DateOnly? DueBy = null, string? Problem = null);

/// <summary>Puts a rep's visits on the days that they choose, and takes them off again.</summary>
internal sealed class VisitScheduleStore(OrderingDbContext db, CoverageStore coverage, TimeProvider timeProvider)
{
    private readonly BusinessCalendar _calendar = new(timeProvider);

    /// <summary>
    ///     Schedules the next visit to a location. One Call completes everything that is due by then, so every visit due
    ///     that has begun by the day and still needs a day gets this one. Doing it again is safe.
    /// </summary>
    /// <param name="from">The day that the rep moves the visit from, or null when it still needs a day.</param>
    /// <param name="day">The day to visit on, or null to only take the visit off its day.</param>
    /// <param name="isLateConfirmed">Whether the rep knows that the day is after the deadline.</param>
    public Task<ScheduleVisitResult> SetDayAsync(
        int locationId,
        string repId,
        DateOnly? from,
        DateOnly? day,
        bool isLateConfirmed,
        CancellationToken cancellationToken = default) =>
        db.InSerializableTransactionAsync(async cancellation =>
        {
            string? name = await coverage.OwnedBy(repId).Where(l => l.Id == locationId).Select(l => l.Name)
                .SingleOrDefaultAsync(cancellation);
            if (name is null)
                return new ScheduleVisitResult(ScheduleVisitStatus.NotFound);

            DateOnly today = _calendar.Today;
            VisitDue[] open = await db.VisitDues
                .Where(due => due.LocationId == locationId && due.State == VisitDueState.Open)
                .OrderBy(due => due.EndsOn)
                .ToArrayAsync(cancellation);
            VisitDue[] chosen =
                [.. open.Where(due => from is null ? due.NeedsDay(today) : due.ScheduledOn == from)];
            if (chosen.Length == 0 || from == day)
                return new ScheduleVisitResult(
                    open.Any(due => due.ScheduledOn == day) ? ScheduleVisitStatus.Saved : ScheduleVisitStatus.VisitChanged,
                    name);

            if (day is { } newDay)
            {
                var closure = await db.TemporaryClosures
                    .Where(c => c.LocationId == locationId && c.StartsOn <= newDay && c.EndsOn >= newDay)
                    .Select(c => new { c.StartsOn, c.EndsOn })
                    .FirstOrDefaultAsync(cancellation);
                if (VisitDayRules.FindProblem(
                        newDay, today, chosen.Min(due => due.StartsOn), closure?.StartsOn, closure?.EndsOn) is { } problem)
                    return new ScheduleVisitResult(ScheduleVisitStatus.NotAllowed, name, Problem: problem);

                VisitDue[] covered =
                [
                    .. open.Where(due =>
                        due.StartsOn <= newDay && (due.NeedsDay(today) || due.ScheduledOn == from))
                ];
                if (!isLateConfirmed && covered[0].EndsOn < newDay)
                    return new ScheduleVisitResult(ScheduleVisitStatus.Late, name, covered[0].EndsOn);

                foreach (VisitDue due in covered)
                    due.ScheduledOn = newDay;
            }

            // Those that have not begun by an earlier day need another visit.
            foreach (VisitDue due in chosen.Where(due => day is null || due.StartsOn > day))
                due.ScheduledOn = null;
            await db.SaveChangesAsync(cancellation);
            return new ScheduleVisitResult(ScheduleVisitStatus.Saved, name);
        }, cancellationToken);
}
