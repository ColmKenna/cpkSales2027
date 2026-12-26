namespace Sales;

/// <summary>What decides where a visit comes in its day.</summary>
/// <param name="SequenceNumber">Where the rep put it, or null when it got the day after they last did that.</param>
/// <param name="ScheduledAtUtc">When it got the day, or null when that is not known.</param>
internal sealed record VisitPlace(int? SequenceNumber, int TownId, string Town, DateTimeOffset? ScheduledAtUtc);

/// <summary>The visit sequence that Sales.Api and Sales.Web share: how a rep drives through the visits of a day.</summary>
internal static class VisitSequence
{
    /// <summary>
    ///     Puts the visits of a day in sequence. Those that the rep placed come as they placed them. Each of the others
    ///     joins the end of its town, or of the day when the town is not in it yet. So a day that the rep left alone goes
    ///     by town name, and in a town by when each visit got the day.
    /// </summary>
    public static List<T> Arrange<T>(IEnumerable<T> visits, Func<T, VisitPlace> describe)
    {
        ILookup<bool, (T Visit, VisitPlace Place)> all = visits.Select(visit => (Visit: visit, Place: describe(visit)))
            .ToLookup(row => row.Place.SequenceNumber is not null);
        List<(T Visit, VisitPlace Place)> sequence = [.. all[true].OrderBy(row => row.Place.SequenceNumber)];
        foreach (var row in all[false]
                     .OrderBy(row => row.Place.Town, StringComparer.InvariantCultureIgnoreCase)
                     .ThenBy(row => row.Place.TownId)
                     .ThenBy(row => row.Place.ScheduledAtUtc ?? DateTimeOffset.MinValue))
        {
            int last = sequence.FindLastIndex(other => other.Place.TownId == row.Place.TownId);
            sequence.Insert(last < 0 ? sequence.Count : last + 1, row);
        }

        return sequence.ConvertAll(row => row.Visit);
    }
}
