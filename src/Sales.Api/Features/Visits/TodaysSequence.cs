using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Visits;

/// <summary>One of a rep's stops today.</summary>
/// <param name="Place">What decides where it comes in the day.</param>
/// <param name="Visits">What is scheduled there for today, first deadline first. They share a place.</param>
internal sealed record TodaysStop(VisitStop Stop, string Location, VisitPlace Place, IReadOnlyList<VisitDue> Visits);

/// <summary>Changes the sequence in which a rep makes the visits of today, in the caller's serializable transaction.</summary>
internal static class TodaysSequence
{
    /// <summary>Reads the rep's stops of today in their sequence, those that are done included.</summary>
    public static async Task<List<TodaysStop>> ReadTodaysStopsAsync(
        this OrderingDbContext db, string repId, DateOnly today, CancellationToken cancellationToken)
    {
        // Two queries, because the first tracks nothing.
        int[] ids = await db.VisitsToday(repId, today).Select(due => due.Id).ToArrayAsync(cancellationToken);
        ILookup<VisitStop, VisitDue> visits =
            (await db.VisitDues.Where(due => ids.Contains(due.Id)).OrderBy(due => due.EndsOn).ToListAsync(cancellationToken))
            .ToLookup(VisitScheduleStore.StopOf);
        int[] locationIds = [.. visits.Select(visit => visit.Key.LocationId).Distinct()];
        var locations = await db.Locations.Where(l => locationIds.Contains(l.Id))
            .InListOrder()
            .Select(l => new { l.Id, l.Name, l.TownId, Town = l.Town.Name })
            .ToListAsync(cancellationToken);
        return VisitSequence.Arrange(
            from location in locations
            from visit in visits.Where(visit => visit.Key.LocationId == location.Id)
            select new TodaysStop(
                visit.Key,
                location.Name,
                new VisitPlace(
                    visit.Min(due => due.SequenceNumber),
                    location.TownId,
                    location.Town,
                    visit.Min(due => due.ScheduledAtUtc ?? DateTimeOffset.MinValue)),
                [.. visit]),
            stop => stop.Place);
    }

    /// <summary>Fixes the place of each stop, so that visits that get the day later join the end of their town.</summary>
    /// <param name="chosenAt">When the rep chose the sequence.</param>
    public static void Fix(IReadOnlyList<TodaysStop> sequence, DateTimeOffset chosenAt)
    {
        foreach ((int i, TodaysStop stop) in sequence.Index())
            foreach (VisitDue due in stop.Visits)
                (due.SequenceNumber, due.SequencedAtUtc) = (i + 1, chosenAt);
    }
}
