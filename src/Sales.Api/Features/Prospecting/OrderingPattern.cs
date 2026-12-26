using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Prospecting;

/// <summary>When a location ordered, for Head Office to judge whether it lapsed. Nothing decides that by itself.</summary>
/// <param name="LastOrderedOn">The day in Ireland of its latest accepted order. Null when it has none.</param>
/// <param name="UsualGapDays">
///     How many days there usually were between its orders. Null when it ordered on fewer than three days, which is no
///     pattern.
/// </param>
internal sealed record OrderingPattern(DateOnly? LastOrderedOn, int? UsualGapDays)
{
    /// <summary>How many of the latest orders count, so that how it ordered years ago does not.</summary>
    public const int MaxOrders = 30;

    /// <summary>Works it out from the days that the location ordered on. A day with several orders counts once.</summary>
    public static OrderingPattern From(IEnumerable<DateOnly> orderedOn)
    {
        DateOnly[] days = [.. orderedOn.Distinct().OrderDescending()];
        if (days.Length == 0)
            return new OrderingPattern(null, null);

        // The middle one, so that a single long pause does not change what was usual.
        int[] gaps = [.. days.Zip(days.Skip(1), (later, earlier) => later.DayNumber - earlier.DayNumber).Order()];
        return new OrderingPattern(
            days[0],
            gaps.Length < 2 ? null
                : gaps.Length % 2 == 1 ? gaps[gaps.Length / 2]
                : (gaps[gaps.Length / 2 - 1] + gaps[gaps.Length / 2] + 1) / 2);
    }

    /// <summary>Reads the patterns of some locations, by location.</summary>
    public static async Task<Dictionary<int, OrderingPattern>> ReadAsync(
        OrderingDbContext db, IReadOnlyCollection<int> locationIds, CancellationToken cancellationToken)
    {
        var rows = await db.Locations.AsNoTracking()
            .Where(l => locationIds.Contains(l.Id))
            .Select(l => new
            {
                l.Id,
                Orders = db.LocationOrders
                    .Where(order => order.LocationId == l.Id && order.State == LocationOrderState.Accepted)
                    .OrderByDescending(order => order.CapturedAtUtc)
                    .Take(MaxOrders)
                    .Select(order => order.CapturedAtUtc)
                    .ToList()
            })
            .ToListAsync(cancellationToken);
        return rows.ToDictionary(row => row.Id, row => From(row.Orders.Select(BusinessCalendar.DayOf)));
    }
}
