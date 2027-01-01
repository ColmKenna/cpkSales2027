using Sales.Tablet.Core.Day;
using Sales.Tablet.Core.Work;

namespace Sales.Tablet.Core.Branches;

/// <summary>The multi-branch orders that the signed-in rep built on this tablet.</summary>
public sealed class BranchOrderBook(WorkFiles<CapturedBranchOrder> files, TimeProvider timeProvider)
    : WorkBook<CapturedBranchOrder>("Multi-branch order", files, timeProvider)
{
    /// <summary>Begins an order for the branches of a Master Location of the snapshot. It is for all of them at first.</summary>
    public CapturedBranchOrder Start(RepSnapshot snapshot, SnapshotLocation location) =>
        Begin(new CapturedBranchOrder
        {
            Id = Guid.NewGuid(),
            RepId = snapshot.RepId,
            SnapshotId = snapshot.Id,
            LocationId = location.Match.Id,
            Location = location.Match.Name,
            Place = LocationWork.PlaceOf(location),
            StartedAt = Now,
            Branches = [.. location.Chain!.Branches.Select(ChosenBranch.Of)]
        });

    /// <summary>The order that the rep has begun here for the branches of a Master Location, or null.</summary>
    internal CapturedBranchOrder? FindStarted(SnapshotLocation location) =>
        All.FirstOrDefault(order => order.State == WorkState.InProgress && order.IsAt(location));

    /// <summary>
    ///     Whether the rep has a multi-branch order there on the website, as far as the tablet knows, that this one is added
    ///     to.
    /// </summary>
    internal bool IsStartedOnWebsite(RepSnapshot snapshot, CapturedBranchOrder order) =>
        snapshot.FindLocation(order.LocationId)?.Chain?.IsOrderStarted == true ||
        All.Any(other => other != order && other.LocationId == order.LocationId &&
            (other.State == WorkState.Ready || (other.State == WorkState.Sent && other.SentDuring == snapshot.Id)));

    protected override DateTimeOffset SavedAtOf(CapturedBranchOrder item, DateTimeOffset now) => now;
}
