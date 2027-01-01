using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;

namespace Sales.Api.Features.Visits;

/// <summary>
///     Keeps the recurring visits in step with how often each location should be visited. Those that are done,
///     cancelled, missed or overdue stay as they are, and no visit is made for a period that has already ended.
/// </summary>
internal sealed class VisitDueStore(OrderingDbContext db, TimeProvider timeProvider)
{
    private const int LocationsPerRead = 500;
    private const int LocationsPerWrite = 16;

    private readonly BusinessCalendar _calendar = new(timeProvider);

    /// <summary>Lists a location's visits that are overdue, due now or still to come, first deadline first.</summary>
    public async Task<IReadOnlyList<VisitDueSummary>> ListAsync(
        int locationId, CancellationToken cancellationToken = default)
    {
        DateOnly today = _calendar.Today;
        return await db.VisitDues.AsNoTracking()
            .Where(due => due.LocationId == locationId && (due.State == VisitDueState.Open || due.EndsOn >= today))
            .OrderBy(due => due.StartsOn)
            .Summarize(db, today, readerId: null)
            .ToListAsync(cancellationToken);
    }

    /// <summary>
    ///     Brings every location up to date and returns how many of them needed it. Several servers can run it at once.
    /// </summary>
    public async Task<int> GenerateAsync(CancellationToken cancellationToken = default)
    {
        int updated = 0, last = 0;
        while (true)
        {
            int[] locations = await db.Locations
                .Where(l => l.Id > last &&
                    (db.LocationVisitPlans.Any(plan => plan.LocationId == l.Id) ||
                     db.LocationProfileLinks.Any(link => link.LocationId == l.Id && link.Profile.VisitEveryWeeks != null) ||
                     db.VisitDues.Any(due => due.LocationId == l.Id && !due.IsOneOff && due.State == VisitDueState.Open)))
                .OrderBy(l => l.Id).Select(l => l.Id)
                .Take(LocationsPerRead)
                .ToArrayAsync(cancellationToken);
            if (locations.Length == 0)
                return updated;

            // Nearly always nothing has changed, so only locations that need it get a transaction.
            List<Changes> outdated = await FindChangesAsync(locations, false, cancellationToken);
            foreach (int[] batch in outdated.Select(changes => changes.LocationId).Chunk(LocationsPerWrite))
                updated += await db.InSerializableTransactionAsync(
                    cancellation => UpdateBatchAsync(batch, cancellation), cancellationToken);
            db.ChangeTracker.Clear();
            last = locations[^1];
        }
    }

    /// <summary>
    ///     Brings one location up to date, in the caller's serializable transaction. Returns whether anything changed.
    /// </summary>
    public async Task<bool> UpdateAsync(int locationId, CancellationToken cancellationToken) =>
        await UpdateBatchAsync([locationId], cancellationToken) != 0;

    private readonly record struct DisplacedDay(
        DateOnly Day, DateTimeOffset? SetAtUtc, int? SequenceNumber, DateTimeOffset? SequencedAtUtc, int? Minutes);

    private async Task<int> UpdateBatchAsync(int[] locationIds, CancellationToken cancellationToken)
    {
        DateOnly today = _calendar.Today;

        // Recheck the whole batch under the caller's lock, including changes made since the polling read.
        List<Changes> current = await FindChangesAsync(locationIds, true, cancellationToken);
        if (current.Count == 0)
            return 0;

        HashSet<int> byOthers = await ReadOtherRepsVisitsAsync(current, cancellationToken);
        Dictionary<int, (int Id, DateTimeOffset CapturedAtUtc)[]> calls =
            await ReadMatchingCallsAsync(current, today, cancellationToken);
        List<(int LocationId, DisplacedDay Day)> displaced = [];
        foreach (Changes changes in current)
        {
            RemoveAndResize(changes, byOthers, today, displaced);
            AddMissing(changes, calls, today);
        }

        if (displaced.Count > 0)
            await RestoreDisplacedDaysAsync(displaced, byOthers, today, cancellationToken);

        await db.SaveChangesAsync(cancellationToken);
        return current.Count;
    }

    private async Task<HashSet<int>> ReadOtherRepsVisitsAsync(List<Changes> current, CancellationToken cancellationToken)
    {
        // Only a displaced day needs restoring. A day chosen by another rep must not pass to the owner.
        int[] ids = [.. current.Where(change => change.Unwanted.Any(due => due.ScheduledOn != null) ||
            change.Resized.Any(pair => pair.Due.ScheduledOn != null)).Select(change => change.LocationId)];
        if (ids.Length == 0)
            return [];

        return
        [
            .. await db.CoversNow(_calendar.Today).Where(cover => ids.Contains(cover.LocationId))
                .Select(cover => cover.VisitDueId).ToListAsync(cancellationToken),
            .. await db.VisitDues.Where(due => ids.Contains(due.LocationId) && due.LeftWithId != null)
                .Select(due => due.Id).ToListAsync(cancellationToken)
        ];
    }

    private async Task<Dictionary<int, (int Id, DateTimeOffset CapturedAtUtc)[]>> ReadMatchingCallsAsync(
        List<Changes> current, DateOnly today, CancellationToken cancellationToken)
    {
        List<int> locations = [];
        DateOnly? firstStart = null;
        foreach (Changes changes in current)
        {
            bool needsCalls = false;
            foreach (CyclePeriod period in changes.Missing)
            {
                if (period.StartsOn > today)
                    continue;

                needsCalls = true;
                if (firstStart is null || period.StartsOn < firstStart)
                    firstStart = period.StartsOn;
            }

            if (needsCalls)
                locations.Add(changes.LocationId);
        }

        if (firstStart is null)
            return [];

        DateTimeOffset earliest = BusinessCalendar.StartOf(firstStart.Value);
        return (await db.Calls.AsNoTracking()
                .Where(call => locations.Contains(call.LocationId) && call.Channel == CallChannel.InPerson &&
                    call.OneOffVisitId == null && call.CapturedAtUtc >= earliest)
                .OrderBy(call => call.CapturedAtUtc)
                .Select(call => new { call.LocationId, call.Id, call.CapturedAtUtc })
                .ToListAsync(cancellationToken))
            .GroupBy(call => call.LocationId)
            .ToDictionary(
                group => group.Key,
                group => group.Select(call => (call.Id, call.CapturedAtUtc)).ToArray());
    }

    private void RemoveAndResize(
        Changes changes,
        HashSet<int> byOthers,
        DateOnly today,
        List<(int LocationId, DisplacedDay Day)> displaced)
    {
        db.VisitDues.RemoveRange(changes.Unwanted);
        foreach (VisitDue due in changes.Unwanted)
            if (due.ScheduledOn is { } day && day >= today && !byOthers.Contains(due.Id))
                displaced.Add((changes.LocationId,
                    new DisplacedDay(day, due.ScheduledAtUtc, due.SequenceNumber, due.SequencedAtUtc, due.Minutes)));

        foreach ((VisitDue due, DateOnly endsOn) in changes.Resized)
        {
            // A deadline that a manager extended stays, unless the period lasts longer than that now.
            DateOnly oldDeadline = due.EndsOn;
            due.SetDeadline(endsOn, due.ExtendedFrom is null ? null : due.EndsOn);

            // The day that was on time is in a later period now.
            if (due.ScheduledOn is { } day && day <= oldDeadline && day > due.EndsOn)
            {
                if (day >= today && !byOthers.Contains(due.Id))
                    displaced.Add((changes.LocationId,
                        new DisplacedDay(day, due.ScheduledAtUtc, due.SequenceNumber, due.SequencedAtUtc, due.Minutes)));
                (due.ScheduledOn, due.Minutes) = (null, null);
            }
        }
    }

    private void AddMissing(
        Changes changes,
        Dictionary<int, (int Id, DateTimeOffset CapturedAtUtc)[]> callsByLocation,
        DateOnly today)
    {
        (int Id, DateTimeOffset CapturedAtUtc)[] calls =
            callsByLocation.GetValueOrDefault(changes.LocationId) ?? [];
        foreach (CyclePeriod period in changes.Missing)
        {
            // A visit in the period may have come before the visit due, such as when the frequency has just changed.
            int? callId = FindPriorCall(calls, period.StartsOn, today);
            db.VisitDues.Add(new VisitDue
            {
                LocationId = changes.LocationId,
                StartsOn = period.StartsOn,
                EndsOn = period.EndsOn,
                State = callId is null ? VisitDueState.Open : VisitDueState.Done,
                CallId = callId
            });
        }
    }

    private static int? FindPriorCall(
        (int Id, DateTimeOffset CapturedAtUtc)[] calls, DateOnly startsOn, DateOnly today)
    {
        if (startsOn > today || calls.Length == 0)
            return null;

        DateTimeOffset startsAt = BusinessCalendar.StartOf(startsOn);
        foreach ((int id, DateTimeOffset capturedAtUtc) in calls)
            if (capturedAtUtc >= startsAt)
                return id;

        return null;
    }

    private async Task RestoreDisplacedDaysAsync(
        List<(int LocationId, DisplacedDay Day)> displaced,
        HashSet<int> byOthers,
        DateOnly today,
        CancellationToken cancellationToken)
    {
        // The rep still plans to visit on the days that they chose, so the visits of those periods take them over.
        int[] locationIds = [.. displaced.Select(item => item.LocationId).Distinct()];
        await db.VisitDues.Where(due => locationIds.Contains(due.LocationId) && !due.IsOneOff)
            .LoadAsync(cancellationToken);
        foreach ((int locationId, DisplacedDay planned) in displaced)
            if (db.VisitDues.Local.SingleOrDefault(due =>
                    due.LocationId == locationId && due.StartsOn <= planned.Day && due.PeriodEndsOn >= planned.Day &&
                    due.NeedsDay(today) && !byOthers.Contains(due.Id)) is { } due)
                (due.ScheduledOn, due.ScheduledAtUtc, due.SequenceNumber, due.SequencedAtUtc, due.Minutes) =
                    (planned.Day, planned.SetAtUtc, planned.SequenceNumber, planned.SequencedAtUtc, planned.Minutes);
    }

    /// <param name="Unwanted">Visits that are not overdue and don't belong to the location's periods any more.</param>
    /// <param name="Resized">Visits whose period now ends on another day.</param>
    /// <param name="Missing">Periods that have no visit due yet.</param>
    private sealed record Changes(
        int LocationId,
        IReadOnlyList<VisitDue> Unwanted,
        IReadOnlyList<(VisitDue Due, DateOnly EndsOn)> Resized,
        IReadOnlyList<CyclePeriod> Missing);

    /// <summary>Compares locations with what they should have, and leaves out those that are up to date.</summary>
    private async Task<List<Changes>> FindChangesAsync(
        int[] locationIds, bool track, CancellationToken cancellationToken)
    {
        DateOnly today = _calendar.Today;
        var locations = await db.Locations
            .Where(l => locationIds.Contains(l.Id))
            .Select(l => new
            {
                l.Id,
                Own = db.LocationVisitPlans.Where(plan => plan.LocationId == l.Id)
                    .Select(plan => new { plan.EveryWeeks, plan.CycleStart })
                    .SingleOrDefault(),

                // The most demanding, as MostDemanding.VisitEveryWeeks settles it.
                ProfileEveryWeeks = db.LocationProfileLinks.Where(link => link.LocationId == l.Id)
                    .Min(link => link.Profile.VisitEveryWeeks),
                IsClosed = l.PermanentClosures.Any(c => c.ReopenedAtUtc == null),
                ReopenedAtUtc = l.PermanentClosures.OrderByDescending(c => c.ReopenedAtUtc)
                    .Select(c => c.ReopenedAtUtc)
                    .FirstOrDefault()
            })
            .ToListAsync(cancellationToken);
        ILookup<int, TemporaryClosure> closures = (await db.TemporaryClosures.AsNoTracking()
                .Where(c => locationIds.Contains(c.LocationId) && c.EndsOn >= today)
                .ToListAsync(cancellationToken))
            .ToLookup(c => c.LocationId);

        // No period is longer than the longest frequency, so this has every one that is not over.
        DateOnly earliest = today.AddDays(-LocationProfileRules.MaxVisitEveryWeeks * 7);
        IQueryable<VisitDue> visits = track ? db.VisitDues : db.VisitDues.AsNoTracking();
        ILookup<int, VisitDue> dues = (await visits
                .Where(due => locationIds.Contains(due.LocationId) && !due.IsOneOff && due.StartsOn >= earliest)
                .ToListAsync(cancellationToken))
            .ToLookup(due => due.LocationId);

        List<Changes> all = [];
        foreach (var location in locations)
        {
            int? everyWeeks = location.IsClosed ? null : location.Own?.EveryWeeks ?? location.ProfileEveryWeeks;
            CyclePeriod[] wanted = WantedPeriods(
                everyWeeks, location.Own?.CycleStart, location.ReopenedAtUtc, closures[location.Id], today);
            Changes changes = Compare(location.Id, wanted, dues[location.Id], today);
            if (changes is not { Unwanted: [], Resized: [], Missing: [] })
                all.Add(changes);
        }

        return all;
    }

    private static CyclePeriod[] WantedPeriods(
        int? everyWeeks,
        DateOnly? cycleStart,
        DateTimeOffset? reopenedAtUtc,
        IEnumerable<TemporaryClosure> closures,
        DateOnly today)
    {
        if (everyWeeks is not { } weeks)
            return [];

        // A location that was reopened waits for its next period.
        DateOnly? reopenedOn = reopenedAtUtc is { } reopenedAt
            ? DateOnly.FromDateTime(BusinessCalendar.ToLocal(reopenedAt).DateTime)
            : null;
        return
        [
            .. VisitCycle.PeriodsFrom(today, cycleStart ?? VisitPlanRules.UsualCycleStart, weeks)
                .Where(period => reopenedOn is null || period.StartsOn > reopenedOn)
                .Where(period => !closures.Any(
                    closure => closure.StartsOn <= period.StartsOn && closure.EndsOn >= period.EndsOn))
        ];
    }

    private static Changes Compare(int locationId, CyclePeriod[] wanted, IEnumerable<VisitDue> dues, DateOnly today)
    {
        Dictionary<DateOnly, VisitDue> saved = dues.ToDictionary(due => due.StartsOn);
        HashSet<DateOnly> starts = [.. wanted.Select(period => period.StartsOn)];
        return new Changes(
            locationId,
            [
                .. saved.Values.Where(due =>
                    due.State == VisitDueState.Open && due.PeriodEndsOn >= today && !starts.Contains(due.StartsOn))
            ],
            [
                .. wanted.Where(period => saved.TryGetValue(period.StartsOn, out VisitDue? due) &&
                        due.State == VisitDueState.Open && due.PeriodEndsOn != period.EndsOn)
                    .Select(period => (saved[period.StartsOn], period.EndsOn))
            ],
            [.. wanted.Where(period => !saved.ContainsKey(period.StartsOn))]);
    }
}

/// <summary>
///     Generates visits due as the days pass. It also looks every minute, which picks up locations whose profiles or
///     closures have changed, and catches up after the application was stopped or the database could not be reached.
/// </summary>
internal sealed class VisitDueService(
    IServiceScopeFactory scopeFactory,
    TimeProvider timeProvider,
    ILogger<VisitDueService> logger) : PollingService(scopeFactory, timeProvider)
{
    protected override async Task<int> PollAsync(IServiceProvider services, CancellationToken token)
    {
        int updated = await services.GetRequiredService<VisitDueStore>().GenerateAsync(token);
        await services.GetRequiredService<ScheduleConflictStore>().SettleAsync(token);
        return updated;
    }

    protected override void LogSuccess(int count) =>
        logger.LogInformation("Updated the visits due at {Count} locations.", count);

    protected override void LogFailure(Exception exception) =>
        logger.LogError(exception, "Visits due could not be generated. Trying again shortly.");
}
