using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Visits;

/// <summary>Whether a location is closed for good, and which of its orders and visits that matters to.</summary>
/// <param name="ClosedAt">Since when it is closed, in the reps' local time. Null while it is open.</param>
/// <param name="DraftOrders">How many drafts it has, which can't be submitted while it is closed.</param>
/// <param name="PendingOrders">How many submitted orders wait for the cut-off, which carry on either way.</param>
internal sealed record PermanentClosureState(DateTimeOffset? ClosedAt, int DraftOrders, int PendingOrders)
{
    /// <summary>How many visits it is waiting for now, overdue ones included. Closing it cancels them.</summary>
    public int OpenVisits { get; init; }
}

/// <summary>Closes locations for good and reopens them, for Head Office.</summary>
internal sealed class PermanentClosureStore(OrderingDbContext db, TimeProvider timeProvider)
{
    private readonly BusinessCalendar _calendar = new(timeProvider);

    /// <summary>Returns null when the customer has no such location.</summary>
    public async Task<PermanentClosureState?> FindAsync(
        int customerId, int locationId, CancellationToken cancellationToken = default)
    {
        DateOnly today = _calendar.Today;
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
                    order => order.LocationId == l.Id && order.State == LocationOrderState.Pending),
                OpenVisits = db.VisitDues.Count(
                    due => due.LocationId == l.Id && due.State == VisitDueState.Open &&
                        (due.StartsOn <= today || due.IsOneOff))
            })
            .SingleOrDefaultAsync(cancellationToken);
        return state is null
            ? null
            : new PermanentClosureState(
                state.ClosedAtUtc is { } closedAt ? BusinessCalendar.ToLocal(closedAt) : null,
                state.DraftOrders,
                state.PendingOrders) { OpenVisits = state.OpenVisits };
    }

    /// <summary>
    ///     Closes a location, or reopens it. Doing it again changes nothing. Its orders, its branches and any temporary
    ///     closure stay as they are. Closing it cancels the visits that it is waiting for. After reopening,
    ///     <see cref="VisitDueStore" /> generates visits again from the next Cycle Period. Returns null when the customer has no such location.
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
                await db.CloseForGoodAsync(locationId, userId, now, cancellation);
            }
            else if (!isClosed && closure is not null)
            {
                (closure.ReopenedById, closure.ReopenedAtUtc) = (userId, now);
            }

            await db.SaveChangesAsync(cancellation);
            return await FindAsync(customerId, locationId, cancellation);
        }, cancellationToken);
}

internal static class ClosingForGood
{
    /// <summary>
    ///     Closes an open location for good and cancels the visits that it is waiting for, as part of a serializable
    ///     transaction. Saving the closure is left to the caller.
    /// </summary>
    public static async Task CloseForGoodAsync(
        this OrderingDbContext db, int locationId, string userId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        db.PermanentClosures.Add(
            new PermanentClosure { LocationId = locationId, ClosedById = userId, ClosedAtUtc = now });

        // A draft that a rep is submitting right now has passed its checks already. The new revision makes it
        // start again, and then it finds the location closed.
        await db.LocationOrders
            .Where(order => order.LocationId == locationId && order.State == LocationOrderState.Draft)
            .ExecuteUpdateAsync(
                order => order.SetProperty(o => o.Revision, o => o.Revision + 1), cancellationToken);

        // A recurring visit whose period has not begun was never due, so nothing is left of it.
        DateOnly today = BusinessCalendar.DayOf(now);
        await db.VisitDues
            .Where(due => due.LocationId == locationId && due.State == VisitDueState.Open &&
                !due.IsOneOff && due.StartsOn > today)
            .ExecuteDeleteAsync(cancellationToken);
        await db.VisitDues.Where(due => due.LocationId == locationId && due.State == VisitDueState.Open)
            .ExecuteUpdateAsync(
                due => due.SetProperty(d => d.State, VisitDueState.Cancelled), cancellationToken);
    }
}
