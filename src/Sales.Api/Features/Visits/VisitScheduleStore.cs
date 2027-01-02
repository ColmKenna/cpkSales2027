using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Visits;

internal enum ScheduleVisitStatus
{
    /// <summary>The visit is on the day now, or has no day any more.</summary>
    Saved,

    /// <summary>The location is not the rep's, and they have no visit to make there for anybody else.</summary>
    NotFound,

    /// <summary>The visit can't be made on that day. See <see cref="VisitDayRules" />.</summary>
    NotAllowed,

    /// <summary>The day is after the deadline, which the rep has not confirmed. Nothing is saved.</summary>
    Late,

    /// <summary>
    ///     The visit is not on the day that the rep saw, or was made, cancelled or given to another rep since.
    /// </summary>
    VisitChanged
}

/// <param name="Location">The location's name, when the rep has visits to make there.</param>
/// <param name="DueBy">The deadline that the day is after, when the rep has to confirm that.</param>
/// <param name="Problem">Why the visit can't be made on that day, when that is so.</param>
/// <param name="TownId">The location's town, when the day was saved.</param>
/// <param name="Campaigns">Those whose deadline the day is after, when the rep has to confirm that.</param>
/// <param name="OneOff">What the manager asked for, when the rep has to confirm a day after the deadline of that visit.</param>
internal sealed record ScheduleVisitResult(
    ScheduleVisitStatus Status, string? Location = null, DateOnly? DueBy = null, string? Problem = null,
    int? TownId = null, IReadOnlyList<CampaignSummary>? Campaigns = null, OneOffSummary? OneOff = null);

/// <summary>A visit that the rep has just given another place in today's sequence.</summary>
/// <param name="Number">Its place, from 1.</param>
/// <param name="Count">How many visits there are today.</param>
internal sealed record SequencedVisit(string Location, int Number, int Count);

/// <summary>What a tablet showed about a visit when the rep set its minutes.</summary>
/// <param name="Minutes">Null for the location's Visit Duration.</param>
internal sealed record SeenDuration(int Id, int? Minutes);

/// <summary>
///     Puts a rep's visits on the days that they choose, takes them off again, sets how long they take and puts today's
///     in sequence. Where a method takes the id of a single one-off, it is about that visit. Without one it is about the
///     location's other visits. See <see cref="VisitStop" />.
/// </summary>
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
        int? oneOffId = null,
        CancellationToken cancellationToken = default) =>
        db.InSerializableTransactionAsync(async cancellation =>
        {
            if (await FindLocationAsync(locationId, repId, cancellation) is not var (name, townId))
                return new ScheduleVisitResult(ScheduleVisitStatus.NotFound);

            DateOnly today = _calendar.Today;
            VisitDue[] open = await ReadOpenAsync(new VisitStop(locationId, oneOffId), repId, cancellation);
            VisitDue[] chosen =
                [.. open.Where(due => from is null ? due.NeedsDay(today) : due.ScheduledOn == from)];
            if (chosen.Length == 0 || from == day)
                return open.Any(due => due.ScheduledOn == day)
                    ? new ScheduleVisitResult(ScheduleVisitStatus.Saved, name, TownId: townId)
                    : new ScheduleVisitResult(ScheduleVisitStatus.VisitChanged, name);

            if (day is { } newDay)
            {
                var closure = await db.TemporaryClosures
                    .Where(c => c.LocationId == locationId && c.StartsOn <= newDay && c.EndsOn >= newDay)
                    .Select(c => new { c.StartsOn, c.EndsOn })
                    .FirstOrDefaultAsync(cancellation);
                Dictionary<int, DateOnly> coverEnds = await db.CoversNow(today)
                    .Where(cover => cover.LocationId == locationId && cover.RepId == repId)
                    .ToDictionaryAsync(cover => cover.VisitDueId, cover => cover.EndsOn, cancellation);
                bool isOff = await db.PlannedAbsences.AnyAsync(
                    a => a.RepId == repId && a.MinutesOff == null && a.StartsOn <= newDay && a.EndsOn >= newDay,
                    cancellation);
                if (VisitDayRules.FindProblem(
                        newDay,
                        today,
                        chosen.Min(due => due.StartsOn),
                        isOff,
                        closure?.StartsOn,
                        closure?.EndsOn,
                        chosen.Max(due => EndOfCover(due))) is { } problem)
                    return new ScheduleVisitResult(ScheduleVisitStatus.NotAllowed, name, Problem: problem);

                VisitDue[] covered =
                [
                    .. open.Where(due =>
                        due.StartsOn <= newDay && !(EndOfCover(due) < newDay) &&
                        (due.NeedsDay(today) || due.ScheduledOn == from))
                ];
                if (!isLateConfirmed && covered[0].EndsOn < newDay)
                {
                    int[] late = [.. covered.Where(due => due.EndsOn < newDay).Select(due => due.CampaignId).OfType<int>()];
                    return new ScheduleVisitResult(
                        ScheduleVisitStatus.Late,
                        name,
                        covered[0].EndsOn,
                        Campaigns: await db.CampaignSummaries().Where(campaign => late.Contains(campaign.Id))
                            .OrderBy(campaign => campaign.Id)
                            .ToListAsync(cancellation),
                        OneOff: await db.OneOffSummaries()
                            .SingleOrDefaultAsync(oneOff => oneOff.Id == oneOffId, cancellation));
                }

                // Those that have not begun by an earlier day need another visit.
                foreach (VisitDue due in chosen.Except(covered))
                    due.ScheduledOn = null;
                foreach (VisitDue due in covered)
                    (due.ScheduledOn, due.ScheduledAtUtc, due.SequenceNumber, due.SequencedAtUtc) =
                        (newDay, timeProvider.GetUtcNow(), null, null);

                DateOnly? EndOfCover(VisitDue due) =>
                    coverEnds.TryGetValue(due.Id, out DateOnly endsOn) ? endsOn : null;
            }
            else
            {
                // A move that the rep made on a tablet before this must not bring the day back.
                foreach (VisitDue due in chosen)
                    (due.ScheduledOn, due.ScheduledAtUtc) = (null, timeProvider.GetUtcNow());
            }

            await db.SaveChangesAsync(cancellation);
            return new ScheduleVisitResult(ScheduleVisitStatus.Saved, name, TownId: townId);
        }, cancellationToken);

    /// <summary>
    ///     Sets how long the rep expects a scheduled visit to take. It is one visit however many visits due it completes,
    ///     so they all get it. The location's own Visit Duration stays as it is.
    /// </summary>
    /// <param name="day">The day that the visit is on, today or later.</param>
    /// <param name="minutes">Null for the location's Visit Duration.</param>
    public Task<ScheduleVisitResult> SetDurationAsync(
        int locationId,
        string repId,
        DateOnly day,
        int? minutes,
        int? oneOffId = null,
        CancellationToken cancellationToken = default) =>
        db.InSerializableTransactionAsync(async cancellation =>
        {
            if (await FindLocationAsync(locationId, repId, cancellation) is not var (name, _))
                return new ScheduleVisitResult(ScheduleVisitStatus.NotFound);

            VisitDue[] visits =
                [.. (await ReadOpenAsync(new VisitStop(locationId, oneOffId), repId, cancellation)).Where(due => due.ScheduledOn == day)];
            if (visits.Length == 0 || day < _calendar.Today)
                return new ScheduleVisitResult(ScheduleVisitStatus.VisitChanged, name);

            foreach (VisitDue due in visits)
                due.Minutes = minutes;
            await db.SaveChangesAsync(cancellation);
            return new ScheduleVisitResult(ScheduleVisitStatus.Saved, name);
        }, cancellationToken);

    /// <summary>
    ///     Saves how long a rep said on a tablet that a visit takes. The visits keep what they have when that is not what
    ///     the tablet showed any more.
    /// </summary>
    /// <param name="minutes">Null for the location's Visit Duration.</param>
    /// <param name="seen">What the tablet showed for each of the visits due that the visit completes.</param>
    /// <returns>What was not so any more. Usually nothing.</returns>
    public Task<CaptureChange[]> SaveCapturedDurationAsync(
        int locationId,
        string repId,
        int? minutes,
        IReadOnlyList<SeenDuration> seen,
        CancellationToken cancellationToken = default) =>
        db.InSerializableTransactionAsync<CaptureChange[]>(async cancellation =>
        {
            // Two queries, because the first tracks nothing.
            int[] seenIds = [.. seen.Select(visit => visit.Id)];
            int[] ids = await db.VisitsOf(repId, _calendar.Today)
                .Where(due => due.LocationId == locationId && due.State == VisitDueState.Open && seenIds.Contains(due.Id))
                .Select(due => due.Id)
                .ToArrayAsync(cancellation);
            VisitDue[] visits = await db.VisitDues.Where(due => ids.Contains(due.Id)).ToArrayAsync(cancellation);
            if (visits.Length == 0)
                return [CaptureChange.VisitSettled];

            // It is one visit however many visits due it completes, so they all get the minutes or none does.
            if (Array.Exists(visits, due => due.Minutes != minutes &&
                    due.Minutes != seen.First(visit => visit.Id == due.Id).Minutes))
                return [CaptureChange.MinutesChanged];

            foreach (VisitDue due in visits)
                due.Minutes = minutes;
            await db.SaveChangesAsync(cancellation);
            return [];
        }, cancellationToken);

    /// <summary>
    ///     Moves one of today's visits in the rep's sequence. That fixes the place of all of them, and visits that get the
    ///     day later join the end of their town. Doing it again is safe.
    /// </summary>
    /// <param name="day">The day that the rep saw, which has to be today still.</param>
    /// <param name="before">The stop to visit right after this one, or null to visit this one last.</param>
    /// <returns>Null when either is not one of the rep's visits for today any more. Nothing is saved then.</returns>
    public Task<SequencedVisit?> MoveInSequenceAsync(
        VisitStop stop, string repId, DateOnly day, VisitStop? before, CancellationToken cancellationToken = default) =>
        db.InSerializableTransactionAsync(async cancellation =>
        {
            DateOnly today = _calendar.Today;
            if (day != today)
                return null;

            List<TodaysStop> sequence = await db.ReadTodaysStopsAsync(repId, today, cancellation);
            int from = sequence.FindIndex(item => item.Stop == stop);
            if (from < 0)
                return null;
            TodaysStop moved = sequence[from];
            sequence.RemoveAt(from);
            int index = before is null ? sequence.Count : sequence.FindIndex(item => item.Stop == before);
            if (index < 0)
                return null;
            sequence.Insert(index, moved);

            TodaysSequence.Fix(sequence, timeProvider.GetUtcNow());
            await db.SaveChangesAsync(cancellation);
            return new SequencedVisit(moved.Location, index + 1, sequence.Count);
        }, cancellationToken);

    /// <summary>Returns the location, or null when the rep has no visits to make there.</summary>
    private Task<VisitedLocation?> FindLocationAsync(int locationId, string repId, CancellationToken cancellationToken)
    {
        IQueryable<Location> owned = coverage.OwnedBy(repId);
        IQueryable<VisitCover> covers = db.CoversNow(_calendar.Today).Where(cover => cover.RepId == repId);
        IQueryable<VisitDue> elsewhere = db.VisitsElsewhere(repId, _calendar.Today);
        return db.Locations
            .Where(l => l.Id == locationId &&
                (owned.Any(own => own.Id == l.Id) || covers.Any(cover => cover.LocationId == l.Id) ||
                    elsewhere.Any(due => due.LocationId == l.Id)))
            .Select(l => new VisitedLocation(l.Name, l.TownId))
            .SingleOrDefaultAsync(cancellationToken);
    }

    public static VisitStop StopOf(VisitDue due) =>
        new(due.LocationId, due is { IsOneOff: true, CampaignId: null } ? due.Id : null);

    /// <summary>Reads the open visits of a stop that are the rep's to make, first deadline first.</summary>
    private async Task<VisitDue[]> ReadOpenAsync(VisitStop stop, string repId, CancellationToken cancellationToken)
    {
        // Two queries, because the first tracks nothing.
        int[] ids = await db.VisitsOf(repId, _calendar.Today)
            .Where(due => due.LocationId == stop.LocationId && due.State == VisitDueState.Open &&
                (stop.OneOffId == null || due.Id == stop.OneOffId))
            .WhereSingleOneOff(stop.OneOffId is not null)
            .Select(due => due.Id)
            .ToArrayAsync(cancellationToken);
        return await db.VisitDues.Where(due => ids.Contains(due.Id)).OrderBy(due => due.EndsOn)
            .ToArrayAsync(cancellationToken);
    }

    private sealed record VisitedLocation(string Name, int TownId);
}
