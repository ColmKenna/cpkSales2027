using Sales.Tablet.Core.Calls;
using Sales.Tablet.Core.Day;
using Sales.Tablet.Core.Work;

namespace Sales.Tablet.Core.Orders;

/// <summary>The Orders that the signed-in rep took on this tablet.</summary>
public sealed class OrderBook(WorkFiles<CapturedOrder> files, TimeProvider timeProvider)
    : WorkBook<CapturedOrder>("Order", files, timeProvider)
{
    /// <summary>Begins an Order for a Location of the snapshot.</summary>
    /// <param name="call">The Call at the Location that it is taken on, or null.</param>
    public CapturedOrder Start(RepSnapshot snapshot, SnapshotLocation location, CapturedCall? call = null) =>
        Begin(new CapturedOrder
        {
            Id = Guid.NewGuid(),
            RepId = snapshot.RepId,
            SnapshotId = snapshot.Id,
            LocationId = location.Match.Id,
            ProspectId = LocationWork.ProspectOf(location),
            Location = location.Match.Name,
            Place = LocationWork.PlaceOf(location),
            StartedAt = Now,
            CallId = call?.Id
        });

    /// <summary>Finds the Order that the rep is still writing on a Call, or returns null. A Call builds one at a time.</summary>
    internal CapturedOrder? FindDraft(Guid callId) =>
        All.FirstOrDefault(order => order.CallId == callId && order.State == WorkState.InProgress);

    /// <summary>
    ///     Adds up what the rep gave free of charge in the month of a day that a snapshot does not know about, on Orders in
    ///     progress too.
    /// </summary>
    /// <param name="besides">An Order that does not count, or null.</param>
    internal decimal GivenSince(RepSnapshot snapshot, DateOnly day, CapturedOrder? besides) => All
        .Where(order => order != besides &&
            (order.IsUnsent || order.SentDuring == snapshot.Id) &&
            (order.State == WorkState.InProgress ||
             (order.PricedAt?.Year, order.PricedAt?.Month) == (day.Year, day.Month)))
        .Sum(order => order.Free);

    /// <summary>
    ///     Adds up what the rep's saved Orders take of products in run-out that a snapshot does not know about, by product.
    /// </summary>
    /// <param name="besides">An Order that does not count, or null.</param>
    internal (Guid ProductId, decimal Quantity)[] TakenSince(RepSnapshot snapshot, CapturedOrder? besides) =>
    [
        .. All.Where(order => order != besides && order.State != WorkState.InProgress &&
                (order.IsUnsent || order.SentDuring == snapshot.Id))
            .SelectMany(order => order.Agreed?.Lines ?? [])
            .Where(line => snapshot.FindProduct(line.ProductId) is { RunOutRemaining: not null } product &&
                product.Unit == line.Unit)
            .GroupBy(line => line.ProductId, line => line.Quantity)
            .Select(taken => (taken.Key, taken.Sum()))
            .OrderBy(taken => taken.Key)
    ];

    /// <summary>An Order that is changed is agreed anew.</summary>
    protected override DateTimeOffset SavedAtOf(CapturedOrder item, DateTimeOffset now) => now;
}
