using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Tablet;

/// <summary>The sequence in which a rep makes the visits of a day, as they chose it on a tablet.</summary>
/// <param name="Stops">All stops that the day had on the tablet, each once.</param>
internal sealed record CapturedSequence(OfflineCapture Captured, DateOnly Day, IReadOnlyList<VisitStop> Stops);

/// <summary>
///     Saves the visit sequences that reps chose on a tablet. One that arrives is never refused because something changed
///     since: a stop that is not in the day any more is left out, and one that the tablet did not have joins the end of its
///     town.
/// </summary>
internal sealed class CapturedSequenceStore(OrderingDbContext db, TimeProvider timeProvider)
{
    /// <summary>
    ///     Saves a sequence. Sending the same one again changes nothing, and never undoes one that the rep chose later.
    ///     Returns null when the snapshot is not the rep's.
    /// </summary>
    public async Task<SavedCapture?> SaveAsync(
        string repId, CapturedSequence sequence, CancellationToken cancellationToken = default)
    {
        DateTimeOffset now = timeProvider.GetUtcNow();
        if (await db.FindCapturedAtAsync(
                repId, sequence.Captured, locationId: null, now, cancellationToken) is not { } capturedAt)
            return null;

        DateOnly today = BusinessCalendar.DayOf(now);
        if (sequence.Day != today)
            return Answer(CaptureChange.DayPassed);

        Dictionary<VisitStop, int> places = sequence.Stops.Index().ToDictionary(stop => stop.Item, stop => stop.Index + 1);
        return await db.InSerializableTransactionAsync(async cancellation =>
        {
            List<TodaysStop> stops = await db.ReadTodaysStopsAsync(repId, today, cancellation);
            if (stops.Exists(stop => stop.Visits.Any(due => due.SequencedAtUtc > capturedAt)))
                return Answer(CaptureChange.SequencedLater);

            TodaysSequence.Fix(VisitSequence.Arrange(stops, PlaceOf), capturedAt);
            await db.SaveChangesAsync(cancellation);
            return Answer();
        }, cancellationToken);

        // A visit that left the day and came back after the rep chose the sequence lost its place.
        VisitPlace PlaceOf(TodaysStop stop) => stop.Place with
        {
            SequenceNumber = !(stop.Place.ScheduledAtUtc > capturedAt) && places.TryGetValue(stop.Stop, out int place)
                ? place
                : null
        };
    }

    // The visits themselves have the sequence, so there is nothing else that could have an id.
    private static SavedCapture Answer(params CaptureChange[] changes) => new(0, changes);
}
