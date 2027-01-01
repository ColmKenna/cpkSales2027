using Sales.Tablet.Core.Day;
using Sales.Tablet.Core.Work;

namespace Sales.Tablet.Core.Visits;

/// <summary>The sequences that the signed-in rep put today's visits in with this tablet.</summary>
public sealed class SequenceBook(WorkFiles<CapturedSequence> files, TimeProvider timeProvider)
    : WorkBook<CapturedSequence>("Visit sequence", files, timeProvider)
{
    /// <summary>
    ///     Saves the sequence of a day. It takes the place of an earlier one for the day that can't have been sent yet.
    ///     Returns whether it is on the tablet.
    /// </summary>
    /// <param name="stops">All stops of the day.</param>
    public async Task<bool> SaveAsync(RepSnapshot snapshot, DateOnly day, IEnumerable<PlannedLocationDto> stops)
    {
        CapturedSequence[] replaced = [.. All.Where(sequence => sequence.CanDelete && sequence.Day == day)];
        CapturedSequence chosen = Begin(new CapturedSequence
        {
            Id = Guid.NewGuid(),
            RepId = snapshot.RepId,
            SnapshotId = snapshot.Id,
            StartedAt = Now,
            Day = day,
            Stops =
            [
                .. stops.Select(stop => new SequencedStop(
                    stop.Location.Id, stop.OneOff?.Id, stop.Name, stop.Location.Town.Name))
            ]
        });
        if (!await FinishAsync(chosen))
        {
            // The page goes back to the earlier one, so this one must not look as if it were kept.
            await DiscardAsync(chosen);
            return false;
        }

        foreach (CapturedSequence earlier in replaced)
            await DiscardAsync(earlier);
        return true;
    }

    /// <summary>The sequence that counts for a day, or null when that is the snapshot's.</summary>
    internal CapturedSequence? FindLatest(RepSnapshot snapshot, DateOnly day) =>
        All.FirstOrDefault(sequence => sequence.Day == day && sequence.CountsOver(snapshot));

    protected override DateTimeOffset SavedAtOf(CapturedSequence item, DateTimeOffset now) => now;
}
