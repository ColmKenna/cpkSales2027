using Sales.Tablet.Core.Day;
using Sales.Tablet.Core.Work;

namespace Sales.Tablet.Core.Visits;

/// <summary>How long visits take, as the signed-in rep entered it with this tablet.</summary>
public sealed class DurationBook(WorkFiles<CapturedDuration> files, TimeProvider timeProvider)
    : WorkBook<CapturedDuration>("Visit duration", files, timeProvider)
{
    /// <summary>
    ///     Saves how long the visit on a day takes. It takes the place of what the rep entered for it before and that can't
    ///     have been sent yet. Going back to what the server knows leaves nothing to send. Returns whether it is on the
    ///     tablet.
    /// </summary>
    /// <param name="planned">The stop as the planner shows it.</param>
    /// <param name="minutes">Null for the usual time.</param>
    public async Task<bool> SaveAsync(
        RepSnapshot snapshot, SnapshotLocation location, PlannedLocationDto planned, DateOnly day, int? minutes)
    {
        int[] ids =
        [
            .. planned.Visits.Where(visit => visit.State == "Open" && visit.ScheduledOn == day && !visit.NeedsDay)
                .Select(visit => visit.Id)
        ];
        CapturedDuration[] replaced =
        [
            .. All.Where(earlier => earlier.CanDelete && earlier.LocationId == location.Match.Id &&
                earlier.Visits.All(visit => ids.Contains(visit.Id)))
        ];
        TimedVisit[] before =
        [
            .. snapshot.Planner.Locations.Where(stop => stop.Stop == planned.Stop).SelectMany(stop => stop.Visits)
                .Where(visit => ids.Contains(visit.Id))
                .Select(visit => new TimedVisit(visit.Id, Find(snapshot, visit, replaced)))
        ];
        if (Array.Exists(before, visit => visit.Minutes != minutes))
        {
            CapturedDuration duration = Begin(new CapturedDuration
            {
                Id = Guid.NewGuid(),
                RepId = snapshot.RepId,
                SnapshotId = snapshot.Id,
                LocationId = location.Match.Id,
                Location = location.Match.Name,
                Place = LocationWork.PlaceOf(location),
                StartedAt = Now,
                OneOffId = planned.Stop.OneOffId,
                Day = day,
                Minutes = minutes,
                Visits = before
            });
            if (!await FinishAsync(duration))
            {
                // The visit goes back to how it was, so this one must not look as if it were kept.
                await DiscardAsync(duration);
                return false;
            }
        }

        foreach (CapturedDuration earlier in replaced)
            await DiscardAsync(earlier);
        return true;
    }

    /// <summary>Finds how long the rep expects a visit to take, or null for the usual time.</summary>
    /// <param name="visit">The visit as the snapshot has it.</param>
    /// <param name="except">What to leave out, or null.</param>
    internal int? Find(RepSnapshot snapshot, PlannedVisitDto visit, CapturedDuration[]? except = null) =>
        All.FirstOrDefault(duration => duration.CountsOver(snapshot) && except?.Contains(duration) != true &&
            duration.Visits.Any(timed => timed.Id == visit.Id)) is { } latest
            ? latest.Minutes
            : visit.Minutes;

    protected override DateTimeOffset SavedAtOf(CapturedDuration item, DateTimeOffset now) => now;
}
