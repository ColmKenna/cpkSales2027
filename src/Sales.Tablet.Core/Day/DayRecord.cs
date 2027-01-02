using Sales.Tablet.Core.Calls;
using Sales.Tablet.Core.Orders;
using Sales.Tablet.Core.Work;

namespace Sales.Tablet.Core.Day;

/// <summary>A Call or an Order in a list of what the rep recorded.</summary>
/// <param name="State">What became of it, or null when there is nothing to say.</param>
/// <param name="Page">Its page in the app, or null when it has none.</param>
internal sealed record RecordLine(string Text, string? State, string? Page)
{
    public static RecordLine Of(CapturedWork work) => new(work.Title, work.StateText, work.Page);
}

/// <summary>A Call that the rep recorded with the Orders taken on it, or an Order by itself.</summary>
/// <param name="Place">The customer and the town.</param>
/// <param name="Page">The page of the Location or the Prospect, or null when that is not on the tablet any more.</param>
internal sealed record DayRecord(
    DateTimeOffset At, string Location, string Place, string? Page, RecordLine? Call, RecordLine[] Orders)
{
    /// <summary>
    ///     Lists what the rep recorded on a day, earliest first: what the server had at the last Sync, and what it can't have
    ///     told this tablet about yet.
    /// </summary>
    public static DayRecord[] On(DateOnly day, TabletDay tablet)
    {
        RepSnapshot snapshot = tablet.Snapshot!;
        RepDayDto known = snapshot.Today;
        CapturedCall[] calls = [.. tablet.Calls.All.Where(IsNew)];
        ILookup<Guid?, CapturedOrder> orders = tablet.Orders.All.Where(IsNew).Reverse().ToLookup(order => order.CallId);
        HashSet<Guid?> listed = [.. calls.Select(call => (Guid?)call.Id)];
        List<DayRecord> records = [.. calls.Select(call => Record(call, RecordLine.Of(call), orders[call.Id]))];

        // A visit of today can have been made on a day before.
        foreach (RecordedActivityDto activity in known.Visits.Select(visit => visit.Activity).OfType<RecordedActivityDto>()
                     .Concat(known.Activities).Where(activity => IsOn(activity.At)))
        {
            CapturedCall? call = activity.CallId is { } id ? tablet.Calls.All.FirstOrDefault(own => own.ServerId == id) : null;
            if (call is not null)
                listed.Add(call.Id);
            records.Add(new DayRecord(
                activity.At,
                activity.Location,
                $"{activity.Customer}, {activity.Town}",
                snapshot.FindLocation(activity.LocationId)?.Page,
                activity.CallText is { } text ? new RecordLine(text, null, call?.Page) : null,
                [
                    .. activity.Orders.Select(order => new RecordLine(
                        $"Order {order.Id}{(order.OrderedBy is { } master ? $", ordered by {master}" : null)}",
                        order.StateName,
                        tablet.Orders.All.FirstOrDefault(own => own.ServerId == order.Id)?.Page)),
                    .. call is null ? [] : orders[call.Id].Select(RecordLine.Of)
                ]));
        }

        return
        [
            .. records.Concat(orders.Where(taken => !listed.Contains(taken.Key)).SelectMany(taken => taken)
                    .Select(order => Record(order, null, [order])))
                .OrderBy(record => record.At)
        ];

        bool IsOn(DateTimeOffset at) => DateOnly.FromDateTime(at.DateTime) == day;

        bool IsNew(CapturedWork work) => IsOn(AtOf(work)) && (work.IsUnsent || work.IsAheadOf(snapshot));

        DayRecord Record(LocationWork work, RecordLine? call, IEnumerable<CapturedOrder> taken) => new(
            AtOf(work),
            work.Location,
            work.Place,
            tablet.FindLocation(work)?.Page,
            call,
            [.. taken.Select(RecordLine.Of)]);
    }

    private static DateTimeOffset AtOf(CapturedWork work) => work.SavedAt ?? work.StartedAt;
}
