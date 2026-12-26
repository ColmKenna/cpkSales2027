using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;

namespace Sales.Api.Features.Visits;

internal enum OrderHoldDecisionStatus
{
    Done,
    NotFound,
    Changed
}

/// <summary>Holds, releases or rejects submitted orders for Head Office.</summary>
internal sealed class OrderHoldStore(
    OrderingDbContext db, OrderCutOff cutOff, OrderAcceptanceStore acceptance, TimeProvider timeProvider)
{
    /// <summary>Holds a pending order before the cut-off, keeping an internal note hidden from reps and customers.</summary>
    public async Task<OrderHoldDecisionStatus> HoldAsync(
        int orderId, string userId, int revision, string note, CancellationToken cancellationToken = default)
    {
        var current = await db.LocationOrders.AsNoTracking()
            .Where(o => o.Id == orderId)
            .Select(o => new { o.State, o.Revision, o.SubmittedAtUtc })
            .SingleOrDefaultAsync(cancellationToken);
        if (current is null || current.State == LocationOrderState.Draft || current.SubmittedAtUtc is null)
            return OrderHoldDecisionStatus.NotFound;

        DateTimeOffset due = cutOff.LatestUtc;
        if (current.State != LocationOrderState.Pending || current.Revision != revision || current.SubmittedAtUtc < due)
            return OrderHoldDecisionStatus.Changed;

        DateTimeOffset now = timeProvider.GetUtcNow();
        string cleaned = note.Trim();
        int updated = await db.LocationOrders
            .Where(o => o.Id == orderId &&
                o.State == LocationOrderState.Pending &&
                o.Revision == revision &&
                o.SubmittedAtUtc >= due)
            .ExecuteUpdateAsync(
                o => o
                    .SetProperty(x => x.State, LocationOrderState.Held)
                    .SetProperty(x => x.HeldAtUtc, now)
                    .SetProperty(x => x.HeldById, userId)
                    .SetProperty(x => x.HoldNote, cleaned)
                    .SetProperty(x => x.Revision, x => x.Revision + 1),
                cancellationToken);
        return updated > 0 ? OrderHoldDecisionStatus.Done : OrderHoldDecisionStatus.Changed;
    }

    /// <summary>Rejects a held order, or a pending order before the cut-off, leaving any prospect unchanged.</summary>
    public async Task<OrderHoldDecisionStatus> RejectAsync(
        int orderId, string userId, int revision, string reason, CancellationToken cancellationToken = default)
    {
        var current = await db.LocationOrders.AsNoTracking()
            .Where(o => o.Id == orderId)
            .Select(o => new { o.State, o.Revision, o.SubmittedAtUtc })
            .SingleOrDefaultAsync(cancellationToken);
        if (current is null || current.State == LocationOrderState.Draft || current.SubmittedAtUtc is null)
            return OrderHoldDecisionStatus.NotFound;

        DateTimeOffset due = cutOff.LatestUtc;
        bool allowed = current.State == LocationOrderState.Held ||
            (current.State == LocationOrderState.Pending && current.SubmittedAtUtc >= due);
        if (!allowed || current.Revision != revision)
            return OrderHoldDecisionStatus.Changed;

        DateTimeOffset now = timeProvider.GetUtcNow();
        string cleaned = reason.Trim();
        int updated = await db.LocationOrders
            .Where(o => o.Id == orderId &&
                o.Revision == revision &&
                (o.State == LocationOrderState.Held ||
                 (o.State == LocationOrderState.Pending && o.SubmittedAtUtc >= due)))
            .ExecuteUpdateAsync(
                o => o
                    .SetProperty(x => x.State, LocationOrderState.Rejected)
                    .SetProperty(x => x.RejectedAtUtc, now)
                    .SetProperty(x => x.RejectedById, userId)
                    .SetProperty(x => x.RejectionReason, cleaned)
                    .SetProperty(x => x.Revision, x => x.Revision + 1),
                cancellationToken);
        return updated > 0 ? OrderHoldDecisionStatus.Done : OrderHoldDecisionStatus.Changed;
    }

    /// <summary>Releases a held order for immediate acceptance (and prospect conversion if accepted).</summary>
    public Task<ReleaseOrderStatus> ReleaseAsync(
        int orderId, int revision, CancellationToken cancellationToken = default) =>
        acceptance.AcceptHeldAsync(orderId, revision, cancellationToken);
}
