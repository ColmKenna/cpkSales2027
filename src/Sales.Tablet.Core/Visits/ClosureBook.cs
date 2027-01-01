using Sales.Tablet.Core.Day;
using Sales.Tablet.Core.Work;

namespace Sales.Tablet.Core.Visits;

/// <summary>The temporary closures that the signed-in rep entered with this tablet.</summary>
public sealed class ClosureBook(WorkFiles<CapturedClosure> files, TimeProvider timeProvider)
    : WorkBook<CapturedClosure>("Temporary closure", files, timeProvider)
{
    /// <summary>
    ///     Saves when a Location is closed. It takes the place of what the rep entered before and that can't have been sent
    ///     yet. Going back to what the server knows leaves nothing to send. Returns whether it is on the tablet.
    /// </summary>
    /// <param name="days">Null when the Location is open again, or won't close after all.</param>
    /// <param name="movedAt">
    ///     When the rep last moved a visit there that was not sent, or null. That can need the days that they had entered by
    ///     then, so those are kept and sent before it.
    /// </param>
    public async Task<bool> SaveAsync(
        RepSnapshot snapshot, DateOnly today, SnapshotLocation location, ClosedDaysDto? days, DateTimeOffset? movedAt)
    {
        CapturedClosure[] replaced =
        [
            .. All.Where(earlier => earlier.CanDelete && earlier.LocationId == location.Match.Id &&
                !(earlier.SavedAt <= movedAt))
        ];
        ClosedDaysDto? seen = Find(snapshot, today, location.Match.Id, location.Closure, replaced);
        if (days != seen)
        {
            CapturedClosure closure = Begin(new CapturedClosure
            {
                Id = Guid.NewGuid(),
                RepId = snapshot.RepId,
                SnapshotId = snapshot.Id,
                LocationId = location.Match.Id,
                Location = location.Match.Name,
                Place = LocationWork.PlaceOf(location),
                StartedAt = Now,
                Days = days,
                Seen = seen
            });
            if (!await FinishAsync(closure))
            {
                // The Location goes back to how it was, so this one must not look as if it were kept.
                await DiscardAsync(closure);
                return false;
            }
        }

        foreach (CapturedClosure earlier in replaced)
            await DiscardAsync(earlier);
        return true;
    }

    /// <summary>Finds when a Location is closed for a while, now or later. Null when it isn't, or once that has ended.</summary>
    /// <param name="known">What the snapshot says.</param>
    /// <param name="except">What to leave out, or null.</param>
    internal ClosedDaysDto? Find(
        RepSnapshot snapshot, DateOnly today, int locationId, ClosedDaysDto? known, CapturedClosure[]? except = null)
    {
        ClosedDaysDto? days = FindLatest(snapshot, locationId, except) is { } latest ? latest.Days : known;
        return days?.EndsOn >= today ? days : null;
    }

    /// <summary>Finds what the rep entered last about a Location and that counts over what the snapshot says.</summary>
    internal CapturedClosure? FindLatest(RepSnapshot snapshot, int locationId, CapturedClosure[]? except = null) =>
        All.FirstOrDefault(closure => closure.LocationId == locationId && closure.CountsOver(snapshot) &&
            except?.Contains(closure) != true);

    /// <summary>Whether the rep closed a Location on a day after a moment, which takes a visit off that day.</summary>
    internal bool HasClosed(RepSnapshot snapshot, int locationId, DateOnly day, DateTimeOffset? after) =>
        All.Any(closure => closure.LocationId == locationId && closure.CountsOver(snapshot) &&
            closure.Days?.Has(day) == true && !(closure.SavedAt < after));

    protected override DateTimeOffset SavedAtOf(CapturedClosure item, DateTimeOffset now) => now;
}
