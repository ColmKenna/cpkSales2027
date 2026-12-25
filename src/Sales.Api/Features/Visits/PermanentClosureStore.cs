using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Visits;

/// <summary>Whether a location is closed for good, and which of its orders that matters to.</summary>
/// <param name="ClosedAt">Since when it is closed, in the reps' local time. Null while it is open.</param>
/// <param name="DraftOrders">How many drafts it has, which can't be submitted while it is closed.</param>
/// <param name="PendingOrders">How many submitted orders wait for the cut-off, which carry on either way.</param>
internal sealed record PermanentClosureState(DateTimeOffset? ClosedAt, int DraftOrders, int PendingOrders);

/// <summary>Closes locations for good and reopens them, for Head Office.</summary>
internal sealed class PermanentClosureStore(OrderingDbContext db, TimeProvider timeProvider)
{
    /// <summary>Returns null when the customer has no such location.</summary>
    public async Task<PermanentClosureState?> FindAsync(
        int customerId, int locationId, CancellationToken cancellationToken = default)
    {
        var state = await db.Locations.AsNoTracking()
            .Where(l => l.Id == locationId && l.CustomerId == customerId)
            .Select(l => new
            {
                ClosedAtUtc = l.PermanentClosures.Where(c => c.ReopenedAtUtc == null)
                    .Select(c => (DateTimeOffset?)c.ClosedAtUtc)
                    .SingleOrDefault(),
                DraftOrders = db.LocationOrders.Count(
                    order => order.LocationId == l.Id && order.State == LocationOrderState.Draft),
                PendingOrders = db.LocationOrders.Count(
                    order => order.LocationId == l.Id && order.State == LocationOrderState.Pending)
            })
            .SingleOrDefaultAsync(cancellationToken);
        return state is null
            ? null
            : new PermanentClosureState(
                state.ClosedAtUtc is { } closedAt ? BusinessCalendar.ToLocal(closedAt) : null,
                state.DraftOrders,
                state.PendingOrders);
    }

    /// <summary>
    ///     Closes a location, or reopens it. Doing it again changes nothing. Its orders, its branches and any temporary
    ///     closure stay as they are. Returns null when the customer has no such location.
    /// </summary>
    public Task<PermanentClosureState?> SetAsync(
        int customerId, int locationId, bool isClosed, string userId, CancellationToken cancellationToken = default) =>
        db.InSerializableTransactionAsync(async cancellation =>
        {
            if (!await db.Locations.AnyAsync(l => l.Id == locationId && l.CustomerId == customerId, cancellation))
                return null;

            PermanentClosure? closure = await db.PermanentClosures
                .SingleOrDefaultAsync(c => c.LocationId == locationId && c.ReopenedAtUtc == null, cancellation);
            DateTimeOffset now = timeProvider.GetUtcNow();
            if (isClosed && closure is null)
            {
                db.PermanentClosures.Add(
                    new PermanentClosure { LocationId = locationId, ClosedById = userId, ClosedAtUtc = now });

                // A draft that a rep is submitting right now has passed its checks already. The new revision makes it
                // start again, and then it finds the location closed.
                await db.LocationOrders
                    .Where(order => order.LocationId == locationId && order.State == LocationOrderState.Draft)
                    .ExecuteUpdateAsync(
                        order => order.SetProperty(o => o.Revision, o => o.Revision + 1), cancellation);
            }
            else if (!isClosed && closure is not null)
            {
                (closure.ReopenedById, closure.ReopenedAtUtc) = (userId, now);
            }

            await db.SaveChangesAsync(cancellation);
            return await FindAsync(customerId, locationId, cancellation);
        }, cancellationToken);
}
