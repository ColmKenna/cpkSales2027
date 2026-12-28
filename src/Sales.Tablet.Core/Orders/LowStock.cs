using Sales.Tablet.Core.Calls;
using Sales.Tablet.Core.Day;

namespace Sales.Tablet.Core.Orders;

/// <summary>What was marked Low at a Location, for the rep to order more of.</summary>
/// <param name="CalledAt">When the Call was that this comes from.</param>
/// <param name="HasFollowUps">Whether it also comes from Calls that added to that one.</param>
public sealed record LowStock(DateTimeOffset CalledAt, bool HasFollowUps, StockEntryDto[] Items)
{
    /// <summary>
    ///     Reads it from the Call that an Order was taken on, or else from the Location's latest Call with its follow-ups.
    ///     Returns null when the tablet knows of no Call there.
    /// </summary>
    /// <param name="recorded">The Calls that the rep recorded on this tablet.</param>
    public static LowStock? Find(SnapshotLocation location, IEnumerable<CapturedCall> recorded, Guid? callId)
    {
        CapturedCall[] here = [.. recorded.Where(call => call.LocationId == location.Match.Id)];
        if (Array.Find(here, call => call.Id == callId) is { } taken)
            return new LowStock(taken.SavedAt ?? taken.StartedAt, false, Combine(StockOf(taken)));

        // One that was sent can be in the snapshot too.
        Reading[] calls =
        [
            .. here.Where(call => call.SavedAt is not null).Select(call =>
                    new Reading(call.SavedAt!.Value, call.FollowUpOf is not null, StockOf(call)))
                .Concat(location.RecentCalls.Where(call => !Array.Exists(here, own => own.ServerId == call.Id))
                    .Select(call => new Reading(call.At, call.IsFollowUp, call.Stock)))
                .OrderBy(call => call.At)
        ];
        if (calls.Length == 0)
            return null;

        // A follow-up only says what was added, so on its own it would hide what was Low on the first Call.
        int first = Math.Max(0, Array.FindLastIndex(calls, call => !call.IsFollowUp));
        return new LowStock(
            calls[first].At, first < calls.Length - 1, Combine(calls[first..].SelectMany(call => call.Stock)));
    }

    private static IEnumerable<StockEntryDto> StockOf(CapturedCall call) =>
        call.Recorded.Select(line => new StockEntryDto(line.ProductId, line.Amount, line.IsLow, line.Unit));

    /// <summary>The latest answer about a product stands, as on the website. "Not checked" takes nothing away.</summary>
    private static StockEntryDto[] Combine(IEnumerable<StockEntryDto> lines)
    {
        Dictionary<Guid, StockEntryDto> latest = [];
        foreach (StockEntryDto line in lines)
        {
            if (!latest.TryGetValue(line.ProductId, out StockEntryDto? earlier))
                latest[line.ProductId] = line;
            else if (line.Count is not null)
                latest[line.ProductId] = line;
            else if (line.IsLow)
                latest[line.ProductId] = line with { Count = earlier.Count, Unit = earlier.Unit };
        }

        return [.. latest.Values.Where(line => line.IsLow)];
    }

    private sealed record Reading(DateTimeOffset At, bool IsFollowUp, IEnumerable<StockEntryDto> Stock);
}
