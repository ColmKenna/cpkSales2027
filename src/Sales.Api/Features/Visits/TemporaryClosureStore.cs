using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Visits;

/// <summary>The first and the last day on which a location is closed.</summary>
internal sealed record ClosedDays(DateOnly StartsOn, DateOnly EndsOn);

/// <param name="IsByRep">Whether a rep recorded or last changed it, and not Head Office.</param>
/// <param name="RepName">That rep, for the location's rep when it was someone else. Null otherwise.</param>
/// <param name="ChangedAt">In the reps' local time.</param>
internal sealed record ClosureDetails(ClosedDays Days, bool IsByRep, string? RepName, DateTimeOffset ChangedAt);

/// <summary>Whether a location is closed for a while, or will be.</summary>
/// <param name="Today">The day in Ireland that this was read on.</param>
/// <param name="Closure">The closure that has not ended yet, or null when there is none.</param>
internal sealed record ClosureState(DateOnly Today, ClosureDetails? Closure);

internal enum SetClosureStatus
{
    Saved,

    /// <summary>The caller has no such location.</summary>
    NotFound,

    /// <summary>The days can't be saved. See <see cref="ClosureRules" />.</summary>
    NotAllowed,

    /// <summary>The location no longer has the closure that this one was to replace.</summary>
    ClosureChanged,

    /// <summary>The location is closed for good, which leaves its temporary closure as it is.</summary>
    LocationClosed
}

/// <param name="Problem">Why the days can't be saved, when that is so.</param>
internal readonly record struct SetClosureResult(SetClosureStatus Status, string? Problem = null);

/// <summary>Records, extends, shortens and ends the temporary closures of locations, for their rep and Head Office.</summary>
internal sealed class TemporaryClosureStore(OrderingDbContext db, CoverageStore coverage, TimeProvider timeProvider)
{
    private readonly BusinessCalendar _calendar = new(timeProvider);

    /// <summary>Reads a location's closure for Head Office. Returns null when the customer has no such location.</summary>
    public async Task<ClosureState?> FindAsync(
        int customerId, int locationId, CancellationToken cancellationToken = default)
    {
        if (!await BelongsToAsync(customerId, locationId, cancellationToken))
            return null;

        ClosureState state = await ReadAsync(locationId, repId: null, cancellationToken);

        // Only Sales Managers may see the names of reps.
        return state with { Closure = state.Closure is { } closure ? closure with { RepName = null } : null };
    }

    /// <summary>Reads the closure of a location that the caller knows the reader may see.</summary>
    /// <param name="repId">The reader, who is not named.</param>
    public async Task<ClosureState> ReadAsync(
        int locationId, string? repId, CancellationToken cancellationToken = default)
    {
        DateOnly today = _calendar.Today;
        var closure = await NotEnded(locationId, today).AsNoTracking()
            .Select(c => new { c.StartsOn, c.EndsOn, c.RepId, RepName = c.Rep!.Name, c.ChangedAtUtc })
            .SingleOrDefaultAsync(cancellationToken);
        return new ClosureState(today, closure is null
            ? null
            : new ClosureDetails(
                new ClosedDays(closure.StartsOn, closure.EndsOn),
                closure.RepId is not null,
                closure.RepId == repId ? null : closure.RepName,
                BusinessCalendar.ToLocal(closure.ChangedAtUtc)));
    }

    /// <summary>Does what <see cref="SetAsync" /> describes, for a rep. The location must be theirs now.</summary>
    public Task<SetClosureResult> SetByRepAsync(
        int locationId,
        string repId,
        ClosedDays? days,
        ClosedDays? replaces,
        CancellationToken cancellationToken = default) =>
        db.InSerializableTransactionAsync(
            async cancellation =>
                await coverage.IsAssignedAsync(locationId, repId, cancellation)
                    ? await SetAsync(locationId, days, replaces, repId, repId, cancellation)
                    : new SetClosureResult(SetClosureStatus.NotFound),
            cancellationToken);

    /// <summary>Does what <see cref="SetAsync" /> describes, for someone at Head Office.</summary>
    public Task<SetClosureResult> SetByHeadOfficeAsync(
        int customerId,
        int locationId,
        string userId,
        ClosedDays? days,
        ClosedDays? replaces,
        CancellationToken cancellationToken = default) =>
        db.InSerializableTransactionAsync(
            async cancellation => await BelongsToAsync(customerId, locationId, cancellation)
                ? await SetAsync(locationId, days, replaces, userId, repId: null, cancellation)
                : new SetClosureResult(SetClosureStatus.NotFound),
            cancellationToken);

    /// <summary>
    ///     Replaces the location's closure that has not ended yet. Nothing is saved unless it is still the one that the
    ///     caller saw, so nobody's change is undone unseen. Saving what is there already always works.
    /// </summary>
    /// <param name="days">Null when the location is open again from today, or won't close after all.</param>
    /// <param name="replaces">The closure that the caller saw, or null for none.</param>
    private async Task<SetClosureResult> SetAsync(
        int locationId,
        ClosedDays? days,
        ClosedDays? replaces,
        string userId,
        string? repId,
        CancellationToken cancellationToken)
    {
        if (await db.IsClosedForGoodAsync(locationId, cancellationToken))
            return new SetClosureResult(SetClosureStatus.LocationClosed);

        DateOnly today = _calendar.Today;
        TemporaryClosure? closure = await NotEnded(locationId, today).SingleOrDefaultAsync(cancellationToken);
        ClosedDays? saved = closure is null ? null : new ClosedDays(closure.StartsOn, closure.EndsOn);
        if (days == saved)
            return new SetClosureResult(SetClosureStatus.Saved);
        if (saved != replaces)
            return new SetClosureResult(SetClosureStatus.ClosureChanged);
        if (days is not null &&
            ClosureRules.FindProblem(days.StartsOn, days.EndsOn, today, saved?.StartsOn) is { } problem)
            return new SetClosureResult(SetClosureStatus.NotAllowed, problem);

        // One that began before today did happen, so it ends yesterday. Any other never closed the location.
        if (days is null && closure!.StartsOn >= today)
        {
            db.TemporaryClosures.Remove(closure);
        }
        else if (closure is null)
        {
            db.TemporaryClosures.Add(new TemporaryClosure
            {
                LocationId = locationId,
                StartsOn = days!.StartsOn,
                EndsOn = days.EndsOn,
                ChangedById = userId,
                RepId = repId,
                ChangedAtUtc = timeProvider.GetUtcNow()
            });
        }
        else
        {
            (closure.StartsOn, closure.EndsOn) = days is null
                ? (closure.StartsOn, today.AddDays(-1))
                : (days.StartsOn, days.EndsOn);
            (closure.ChangedById, closure.RepId) = (userId, repId);
            closure.ChangedAtUtc = timeProvider.GetUtcNow();
        }

        // Nobody can visit on a day that is closed now, so the rep has to choose another.
        if (days is not null)
            await db.VisitDues
                .Where(due => due.LocationId == locationId && due.State == VisitDueState.Open &&
                    due.ScheduledOn >= today && due.ScheduledOn >= days.StartsOn && due.ScheduledOn <= days.EndsOn)
                .ExecuteUpdateAsync(
                    due => due.SetProperty(d => d.ScheduledOn, (DateOnly?)null), cancellationToken);

        await db.SaveChangesAsync(cancellationToken);
        return new SetClosureResult(SetClosureStatus.Saved);
    }

    private Task<bool> BelongsToAsync(int customerId, int locationId, CancellationToken cancellationToken) =>
        db.Locations.AnyAsync(l => l.Id == locationId && l.CustomerId == customerId, cancellationToken);

    private IQueryable<TemporaryClosure> NotEnded(int locationId, DateOnly today) =>
        db.TemporaryClosures.Where(c => c.LocationId == locationId && c.EndsOn >= today);
}
