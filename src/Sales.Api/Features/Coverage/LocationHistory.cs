using System.Text.Json.Serialization;

namespace Sales.Api.Features.Coverage;

/// <summary>Whether an assignment made its rep the owner of one location, or a more specific one always won.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<AssignmentEffect>))]
internal enum AssignmentEffect
{
    NeverOwner,
    OwnerBefore,
    OwnerNow
}

/// <summary>The id and name of an <see cref="AssignmentBatch" />.</summary>
internal sealed record BatchLink(int Id, string Name);

/// <summary>
///     The time in which an assignment of a location, or of a place around it, reached that location. That is
///     shorter than the assignment itself when the town moved into or out of the place meanwhile.
/// </summary>
/// <param name="Until">When it stopped reaching the location, or null while it still does.</param>
/// <param name="Batch">The batch that made the assignment, if any.</param>
internal sealed record AssignmentPeriod(
    string RepId,
    string RepName,
    CoverageLevel Level,
    string Place,
    DateTimeOffset From,
    DateTimeOffset? Until,
    AssignmentEffect Effect,
    BatchLink? Batch = null)
{
    public bool Includes(DateTimeOffset moment) => From <= moment && !(Until <= moment);
}

/// <summary>A move of the location's town, which changes whose county and region it is in.</summary>
internal sealed record CountyChange(string FromCounty, string ToCounty, DateTimeOffset At);

/// <summary>The county and region that a town is or was in.</summary>
internal sealed record TownArea(int CountyId, string County, int RegionId);

/// <summary>One stored assignment of a location or of a place that it is or was in.</summary>
internal sealed record AssignmentRow(
    CoverageLevel Level,
    int PlaceId,
    string Place,
    string RepId,
    string RepName,
    DateTimeOffset AssignedAt,
    DateTimeOffset? EndedAt,
    BatchLink? Batch = null);

/// <summary>Who covers a location now, by the path from its region down to itself, and who was assigned before.</summary>
internal sealed record LocationCoverage(IReadOnlyList<CoveredPlace> Path, LocationHistory History);

/// <summary>Every assignment that has reached a location and every move of its town, each with the latest first.</summary>
internal sealed record LocationHistory(
    IReadOnlyList<AssignmentPeriod> Assignments, IReadOnlyList<CountyChange> TownMoves)
{
    /// <summary>A time in which the town was in one area. The first has no start, and the last has no end.</summary>
    private sealed record Stay(TownArea Area, DateTimeOffset From, DateTimeOffset? Until);

    /// <param name="area">Where the town is now.</param>
    /// <param name="moves">Where the town was until each move, with the earliest move first.</param>
    /// <param name="rows">The assignments of the location, its town, and every county and region the town was in.</param>
    public static LocationHistory Create(
        TownArea area, IReadOnlyList<(TownArea From, DateTimeOffset At)> moves, IReadOnlyList<AssignmentRow> rows)
    {
        List<Stay> stays = [];
        DateTimeOffset start = DateTimeOffset.MinValue;
        foreach ((TownArea from, DateTimeOffset at) in moves)
        {
            stays.Add(new Stay(from, start, at));
            start = at;
        }

        stays.Add(new Stay(area, start, null));

        // The most specific assignment comes first, so it decides the owner at any moment.
        List<AssignmentPeriod> periods =
            [.. rows.OrderByDescending(row => row.Level).SelectMany(row => FindPeriods(row, stays))];

        // The owner can only change when one of the periods starts or ends. No period includes its own end.
        HashSet<AssignmentPeriod> owners = [];
        foreach (DateTimeOffset moment in periods
                     .SelectMany(period => new[] { period.From, period.Until ?? period.From }).Distinct())
        {
            if (periods.Find(period => period.Includes(moment)) is { } owner)
                owners.Add(owner);
        }

        AssignmentPeriod? current = periods.Find(period => period.Until is null);
        return new LocationHistory(
            [
                .. periods
                    .Select(period => period with
                    {
                        Effect = period == current ? AssignmentEffect.OwnerNow
                            : owners.Contains(period) ? AssignmentEffect.OwnerBefore
                            : AssignmentEffect.NeverOwner
                    })
                    .OrderByDescending(period => period.From)
                    .ThenByDescending(period => period.Level)
            ],
            [
                .. stays.Zip(stays.Skip(1), (left, entered) =>
                    new CountyChange(left.Area.County, entered.Area.County, entered.From)).Reverse()
            ]);
    }

    /// <summary>Cuts an assignment to the times in which the town was in the assigned place.</summary>
    private static IEnumerable<AssignmentPeriod> FindPeriods(AssignmentRow row, List<Stay> stays)
    {
        List<(DateTimeOffset From, DateTimeOffset? Until)> times = [];
        foreach (Stay stay in stays.Where(stay => row.Level switch
                 {
                     CoverageLevel.Region => stay.Area.RegionId == row.PlaceId,
                     CoverageLevel.County => stay.Area.CountyId == row.PlaceId,
                     _ => true
                 }))
        {
            // A move within the place, such as between two counties of its region, does not interrupt it.
            if (times.Count > 0 && times[^1].Until == stay.From)
                times[^1] = (times[^1].From, stay.Until);
            else
                times.Add((stay.From, stay.Until));
        }

        foreach ((DateTimeOffset from, DateTimeOffset? until) in times)
        {
            DateTimeOffset start = from > row.AssignedAt ? from : row.AssignedAt;
            DateTimeOffset? end = until is null || row.EndedAt < until ? row.EndedAt : until;
            if (end is null || start < end)
                yield return new AssignmentPeriod(
                    row.RepId, row.RepName, row.Level, row.Place, start, end, AssignmentEffect.NeverOwner, row.Batch);
        }
    }
}
