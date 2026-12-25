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
    BatchLink? Batch = null);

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

/// <summary>A moment at which another assignment began to decide who owns a location.</summary>
/// <param name="Before">The one that decided until then, or null when nobody owned the location.</param>
/// <param name="After">The one that decides from then on, or null when nobody owns the location.</param>
/// <param name="TownMove">The move of the location's town that caused it, if any.</param>
internal sealed record OwnerChange(
    DateTimeOffset At, AssignmentRow? Before, AssignmentRow? After, CountyChange? TownMove);

/// <summary>Every assignment that has reached a location and every move of its town, each with the latest first.</summary>
internal sealed record LocationHistory(
    IReadOnlyList<AssignmentPeriod> Assignments, IReadOnlyList<CountyChange> TownMoves)
{
    /// <summary>A time in which the town was in one area. The first has no start, and the last has no end.</summary>
    private sealed record Stay(TownArea Area, DateTimeOffset From, DateTimeOffset? Until);

    /// <summary>A time in which an assignment reached the location.</summary>
    private sealed record Period(AssignmentRow Row, DateTimeOffset From, DateTimeOffset? Until)
    {
        public bool Includes(DateTimeOffset moment) => From <= moment && !(Until <= moment);
    }

    /// <param name="area">Where the town is now.</param>
    /// <param name="moves">Where the town was until each move, with the earliest move first.</param>
    /// <param name="rows">The assignments of the location, its town, and every county and region the town was in.</param>
    public static LocationHistory Create(
        TownArea area, IReadOnlyList<(TownArea From, DateTimeOffset At)> moves, IReadOnlyList<AssignmentRow> rows)
    {
        List<Stay> stays = FindStays(area, moves);
        List<Period> periods = FindPeriods(rows, stays);
        HashSet<Period> owners = [.. FindOwners(periods).Select(change => change.Owner).OfType<Period>()];
        Period? current = periods.Find(period => period.Until is null);
        return new LocationHistory(
            [
                .. periods
                    .Select(period => new AssignmentPeriod(
                        period.Row.RepId,
                        period.Row.RepName,
                        period.Row.Level,
                        period.Row.Place,
                        period.From,
                        period.Until,
                        period == current ? AssignmentEffect.OwnerNow
                            : owners.Contains(period) ? AssignmentEffect.OwnerBefore
                            : AssignmentEffect.NeverOwner,
                        period.Row.Batch))
                    .OrderByDescending(period => period.From)
                    .ThenByDescending(period => period.Level)
            ],
            [.. FindTownMoves(stays).Reverse()]);
    }

    /// <summary>
    ///     Finds each moment at which another assignment began to decide the owner, earliest first. Both can be of the
    ///     same rep. The parameters are those of <see cref="Create" />.
    /// </summary>
    public static IReadOnlyList<OwnerChange> FindOwnerChanges(
        TownArea area, IReadOnlyList<(TownArea From, DateTimeOffset At)> moves, IReadOnlyList<AssignmentRow> rows)
    {
        List<Stay> stays = FindStays(area, moves);
        Dictionary<DateTimeOffset, CountyChange> townMoves = FindTownMoves(stays).ToDictionary(move => move.At);
        List<OwnerChange> changes = [];
        AssignmentRow? before = null;
        foreach ((DateTimeOffset at, Period? owner) in FindOwners(FindPeriods(rows, stays)))
        {
            if (owner?.Row != before)
                changes.Add(new OwnerChange(at, before, owner?.Row, townMoves.GetValueOrDefault(at)));
            before = owner?.Row;
        }

        return changes;
    }

    private static List<Stay> FindStays(TownArea area, IReadOnlyList<(TownArea From, DateTimeOffset At)> moves)
    {
        List<Stay> stays = [];
        DateTimeOffset start = DateTimeOffset.MinValue;
        foreach ((TownArea from, DateTimeOffset at) in moves)
        {
            stays.Add(new Stay(from, start, at));
            start = at;
        }

        stays.Add(new Stay(area, start, null));
        return stays;
    }

    private static IEnumerable<CountyChange> FindTownMoves(List<Stay> stays) =>
        stays.Zip(stays.Skip(1), (left, entered) =>
            new CountyChange(left.Area.County, entered.Area.County, entered.From));

    /// <summary>
    ///     Finds who owned the location from each moment on, earliest first. The owner can only change when one of the
    ///     periods starts or ends. No period includes its own end.
    /// </summary>
    private static IEnumerable<(DateTimeOffset At, Period? Owner)> FindOwners(List<Period> periods) =>
        periods
            .SelectMany(period => new[] { period.From, period.Until ?? period.From })
            .Distinct()
            .Order()
            .Select(moment => (moment, periods.Find(period => period.Includes(moment))));

    /// <summary>Lists the periods with the most specific assignment first, so the first at any moment decides the owner.</summary>
    private static List<Period> FindPeriods(IReadOnlyList<AssignmentRow> rows, List<Stay> stays) =>
        [.. rows.OrderByDescending(row => row.Level).SelectMany(row => FindPeriods(row, stays))];

    /// <summary>Cuts an assignment to the times in which the town was in the assigned place.</summary>
    private static IEnumerable<Period> FindPeriods(AssignmentRow row, List<Stay> stays)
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
                yield return new Period(row, start, end);
        }
    }
}

internal static class AssignmentRows
{
    public static IQueryable<AssignmentRow> ToRows(this IQueryable<TerritoryAssignment> assignments) =>
        assignments.Select(a => new AssignmentRow(
            a.LocationId != null ? CoverageLevel.Location
                : a.TownId != null ? CoverageLevel.Town
                : a.CountyId != null ? CoverageLevel.County
                : CoverageLevel.Region,
            (a.LocationId ?? a.TownId ?? a.CountyId ?? a.RegionId)!.Value,
            a.LocationId != null ? a.Location!.Name
                : a.TownId != null ? a.Town!.Name
                : a.CountyId != null ? a.County!.Name
                : a.Region!.Name,
            a.RepId,
            a.Rep.Name,
            a.AssignedAtUtc,
            a.EndedAtUtc,
            a.Batch == null ? null : new BatchLink(a.Batch.Id, a.Batch.Name)));
}
