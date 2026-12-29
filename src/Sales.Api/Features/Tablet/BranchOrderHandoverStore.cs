using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Tablet;

/// <summary>A product on a multi-branch order from a tablet.</summary>
/// <param name="Quantity">What every branch gets that is not in Adjustments. It can be zero.</param>
/// <param name="Adjustments">The branches that the rep gave a quantity of their own.</param>
internal sealed record CapturedBranchLine(
    Guid ProductId, decimal Quantity, UnitOfMeasure Unit, IReadOnlyList<BranchQuantity> Adjustments)
{
    public decimal QuantityFor(int branchId) =>
        Adjustments.FirstOrDefault(own => own.BranchId == branchId)?.Quantity ?? Quantity;
}

/// <summary>
///     A multi-branch order that a rep built on a tablet, already checked by <see cref="BranchOrderHandoverEndpoints" />.
/// </summary>
internal sealed record CapturedBranchOrder(
    Guid SubmissionId, OfflineCapture Captured, IReadOnlyList<int> BranchIds, IReadOnlyList<CapturedBranchLine> Lines);

internal enum HandoverStatus
{
    Saved,

    /// <summary>The snapshot is not the rep's, or did not have the location.</summary>
    NotInSnapshot,

    /// <summary>It has a branch or a product that there is not.</summary>
    Unknown,

    /// <summary>The submission id was used already, for another order.</summary>
    SavedDifferently
}

internal readonly record struct HandoverResult(HandoverStatus Status, SavedCapture? Saved = null);

/// <summary>
///     Makes the multi-branch orders that reps built on a tablet their orders on the website, where they check the split and
///     save the drafts. One that arrives is never refused because something changed since. The website says which branches
///     and products need attention.
/// </summary>
internal sealed class BranchOrderHandoverStore(OrderingDbContext db, CoverageStore coverage, TimeProvider timeProvider)
{
    /// <summary>
    ///     Takes over an order. When the rep has one there on the website already, it is added to that one. Sending the same
    ///     one again answers the same, and changes nothing.
    /// </summary>
    public async Task<HandoverResult> SaveAsync(
        int masterLocationId, string repId, CapturedBranchOrder sent, CancellationToken cancellationToken = default)
    {
        if (await db.FindCapturedAtAsync(
                repId, sent.Captured, masterLocationId, timeProvider.GetUtcNow(), cancellationToken) is not { } capturedAt)
            return new HandoverResult(HandoverStatus.NotInSnapshot);

        int[] branchIds = [.. sent.BranchIds];
        Guid[] productIds = [.. sent.Lines.Select(line => line.ProductId)];
        if (await db.Locations.CountAsync(l => branchIds.Contains(l.Id), cancellationToken) != branchIds.Length ||
            await db.CatalogItems.CountAsync(item => productIds.Contains(item.Id), cancellationToken) != productIds.Length)
            return new HandoverResult(HandoverStatus.Unknown);

        // Of two that arrive at once, the second waits and then finds the first.
        return await db.InSerializableTransactionAsync(async cancellation =>
        {
            BranchOrderHandover? saved = await db.BranchOrderHandovers.AsNoTracking()
                .SingleOrDefaultAsync(row => row.RepId == repId && row.SubmissionId == sent.SubmissionId, cancellation);
            if (saved is null)
                saved = await TakeOverAsync(masterLocationId, repId, sent, capturedAt, cancellation);
            else if ((saved.MasterLocationId, saved.SnapshotId) != (masterLocationId, sent.Captured.SnapshotId))
                return new HandoverResult(HandoverStatus.SavedDifferently);
            return new HandoverResult(HandoverStatus.Saved, new SavedCapture(saved.Id, saved.Changes));
        }, cancellationToken);
    }

    private async Task<BranchOrderHandover> TakeOverAsync(
        int masterLocationId,
        string repId,
        CapturedBranchOrder sent,
        DateTimeOffset capturedAt,
        CancellationToken cancellationToken)
    {
        MultiBranchOrder? order = await db.MultiBranchOrders
            .Include(o => o.Branches).Include(o => o.Lines).ThenInclude(line => line.Adjustments)
            .AsSplitQuery()
            .SingleOrDefaultAsync(o => o.MasterLocationId == masterLocationId && o.RepId == repId, cancellationToken);
        List<CaptureChange> changes = [];
        if (!await coverage.IsAssignedAsync(masterLocationId, repId, cancellationToken))
            changes.Add(CaptureChange.LocationReassigned);
        if (await db.IsClosedForGoodAsync(masterLocationId, cancellationToken))
            changes.Add(CaptureChange.LocationClosed);
        if (await db.Locations.Where(l => l.MasterLocationId == masterLocationId).NotClosedForGood()
                .CountAsync(l => sent.BranchIds.Contains(l.Id), cancellationToken) < sent.BranchIds.Count)
            changes.Add(CaptureChange.BranchesLeft);
        if (order is not null)
            changes.Add(CaptureChange.OrderMerged);
        else
            db.Add(order = new MultiBranchOrder
            {
                MasterLocationId = masterLocationId, RepId = repId, StartedAtUtc = capturedAt
            });

        Merge(order, sent);
        order.Revision++;
        var handover = new BranchOrderHandover
        {
            RepId = repId,
            SubmissionId = sent.SubmissionId,
            SnapshotId = sent.Captured.SnapshotId,
            MasterLocationId = masterLocationId,
            CapturedAtUtc = capturedAt,
            Changes = [.. changes]
        };
        db.Add(handover);
        await db.SaveChangesAsync(cancellationToken);
        return handover;
    }

    /// <summary>
    ///     Adds what a tablet sent to an order, which can be a new one. Its quantities count for the branches and products
    ///     that it has. No other quantity of any branch changes, and a branch that only one of the two is for gets none of
    ///     what only the other one has. Quantities in another unit than the tablet's can't stay.
    /// </summary>
    private static void Merge(MultiBranchOrder order, CapturedBranchOrder sent)
    {
        int[] before = [.. order.Branches.Select(branch => branch.LocationId)];
        int[] added = [.. sent.BranchIds.Except(before)];
        int[] others = [.. before.Except(sent.BranchIds)];
        foreach (int id in added)
            order.Branches.Add(new MultiBranchOrderBranch { LocationId = id });

        ZeroAddedBranchesOnUntouchedLines(order, sent, added);
        foreach (CapturedBranchLine own in sent.Lines)
            MergeBranchLine(order, own, sent.BranchIds, others);
    }

    private static void ZeroAddedBranchesOnUntouchedLines(
        MultiBranchOrder order, CapturedBranchOrder sent, int[] added)
    {
        foreach (MultiBranchOrderLine line in order.Lines.Where(line =>
                     sent.Lines.All(own => own.ProductId != line.ProductId)))
            foreach (int id in added)
                SetAdjustment(line, id, 0m);
    }

    private static void MergeBranchLine(
        MultiBranchOrder order, CapturedBranchLine own, IReadOnlyList<int> sentBranchIds, int[] others)
    {
        MultiBranchOrderLine? line = order.Lines.SingleOrDefault(l => l.ProductId == own.ProductId);
        (int Id, decimal Quantity)[] kept =
        [
            .. others.Select(id => (id, line?.Unit == own.Unit ? MultiBranchOrderStore.QuantityFor(line, id) : 0m))
        ];
        if (line is null)
            order.Lines.Add(line = new MultiBranchOrderLine
            {
                ProductId = own.ProductId, Quantity = own.Quantity, Unit = own.Unit
            });
        (line.Quantity, line.Unit) = (own.Quantity, own.Unit);
        foreach (int id in sentBranchIds)
            if (own.Adjustments.Any(adjusted => adjusted.BranchId == id))
                SetAdjustment(line, id, own.QuantityFor(id));
            else if (line.Adjustments.SingleOrDefault(a => a.LocationId == id) is { } old)
                line.Adjustments.Remove(old);

        foreach ((int id, decimal quantity) in kept)
            if (quantity != MultiBranchOrderStore.QuantityFor(line, id))
                SetAdjustment(line, id, quantity);
    }

    private static void SetAdjustment(MultiBranchOrderLine line, int branchId, decimal quantity)
    {
        if (line.Adjustments.SingleOrDefault(a => a.LocationId == branchId) is { } known)
            known.Quantity = quantity;
        else
            line.Adjustments.Add(new MultiBranchOrderAdjustment { LocationId = branchId, Quantity = quantity });
    }
}
