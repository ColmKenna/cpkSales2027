using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Visits;

/// <param name="IsClosed">Whether it is closed for good.</param>
internal sealed record RepLocationMatch(int Id, string Name, string Customer, string Town, bool IsClosed);

/// <summary>One page of locations. Next is the id of the last one shown, or null on the last page.</summary>
internal sealed record RepLocationMatches(IReadOnlyList<RepLocationMatch> Items, int? Next);

/// <summary>
///     A call with the orders taken on it, or one order taken without a call, which has no CallId or Channel. RepName is
///     who recorded it, or null when the reader did. IsFollowUp says whether the call adds to an earlier one. At is in the reps' local time.
/// </summary>
internal sealed record LocationActivity(
    DateTimeOffset At,
    string? RepName,
    int? CallId,
    CallChannel? Channel,
    bool IsFollowUp,
    IReadOnlyList<RecordedOrder> Orders);

/// <summary>A location's main contact. One who is inactive needs a replacement.</summary>
internal sealed record RepMainContact(string Name, bool IsActive);

/// <summary>
///     What a rep sees when they open a location. Recent is latest first. IsAssigned is false when the location
///     was theirs before but is not now. Positions has the location's position and then the one before it, as far as
///     there are any, and nothing for a former owner. Closure is null for a former owner too. ClosedAt is since when the
///     location is closed for good, in the reps' local time, or null while it is open.
/// </summary>
internal sealed record RepLocation(
    LocationSummary Location,
    string Customer,
    RepMainContact? MainContact,
    bool IsAssigned,
    IReadOnlyList<RepPosition> Positions,
    ClosureState? Closure,
    DateTimeOffset? ClosedAt,
    IReadOnlyList<LocationActivity> Recent);

/// <summary>Finds and opens locations for the rep who owns them.</summary>
internal sealed class RepLocationStore(
    OrderingDbContext db, CoverageStore coverage, LocationPositionStore positions, TemporaryClosureStore closures)
{
    public const int RecentLimit = 10;
    private const int PageLimit = CursorPagination.DefaultPageLimit;

    /// <summary>
    ///     Lists the locations that the rep owns and whose name, town and customer together contain every word
    ///     of the search. Returns null when the location to continue after does not exist or is not owned by
    ///     the rep.
    /// </summary>
    public async Task<RepLocationMatches?> SearchAsync(
        string repId, string? search, int? afterLocationId, CancellationToken cancellationToken = default)
    {
        IQueryable<Location> owned = coverage.OwnedBy(repId);
        IQueryable<Location> locations = owned;
        foreach (string word in NameRules.SplitWords(search))
            locations = locations.Where(l =>
                l.NormalizedName.Contains(word) ||
                l.Town.NormalizedName.Contains(word) ||
                l.Customer.NormalizedName.Contains(word));

        if (await locations.AfterAsync(owned, afterLocationId, cancellationToken) is not { } following)
            return null;

        List<RepLocationMatch> rows = await following
            .InListOrder()
            .Take(PageLimit + 1)
            .Select(l => new RepLocationMatch(
                l.Id, l.Name, l.Customer.Name, l.Town.Name, l.PermanentClosures.Any(c => c.ReopenedAtUtc == null)))
            .ToListAsync(cancellationToken);
        int? next = CursorPagination.TrimLookahead(rows, PageLimit) ? rows[^1].Id : null;

        return new RepLocationMatches(rows, next);
    }

    /// <summary>
    ///     Opens a location that the rep owns, owned before, or recorded something at. Returns null for any
    ///     other. Someone who does not own it now sees only what they recorded there themselves.
    /// </summary>
    public async Task<RepLocation?> FindAsync(
        int locationId, string repId, CancellationToken cancellationToken = default)
    {
        RepOwnership ownership = await coverage.ReadOwnershipAsync(locationId, repId, cancellationToken);
        bool isAssigned = ownership == RepOwnership.Current;
        IReadOnlyList<LocationActivity> recent =
            await ReadRecentAsync(locationId, repId, isAssigned, cancellationToken);
        if (ownership == RepOwnership.Never && recent.Count == 0)
            return null;

        IReadOnlyList<RepPosition> taken =
            isAssigned ? await positions.ReadAsync(locationId, repId, cancellationToken) : [];
        ClosureState? closure =
            isAssigned ? await closures.ReadAsync(locationId, repId, cancellationToken) : null;
        DateTimeOffset? closedAt = await db.PermanentClosures.AsNoTracking()
            .Where(c => c.LocationId == locationId && c.ReopenedAtUtc == null)
            .Select(c => (DateTimeOffset?)c.ClosedAtUtc)
            .SingleOrDefaultAsync(cancellationToken);
        closedAt = closedAt is { } utc ? BusinessCalendar.ToLocal(utc) : null;
        return await db.Locations.AsNoTracking()
            .Where(l => l.Id == locationId)
            .Select(l => new RepLocation(
                new LocationSummary(
                    l.Id,
                    l.Name,
                    new TownSummary(l.TownId, l.Town.Name, l.Town.County.Name, l.Town.County.Region.Name),
                    closedAt != null),
                l.Customer.Name,
                l.MainContact == null ? null : new RepMainContact(l.MainContact.Name, l.MainContact.IsActive),
                isAssigned,
                taken,
                closure,
                closedAt,
                recent))
            .SingleOrDefaultAsync(cancellationToken);
    }

    private async Task<IReadOnlyList<LocationActivity>> ReadRecentAsync(
        int locationId, string repId, bool includeOtherReps, CancellationToken cancellationToken)
    {
        var calls = await db.Calls.AsNoTracking()
            .Where(call => call.LocationId == locationId && (includeOtherReps || call.RepId == repId))
            .OrderByDescending(call => call.CapturedAtUtc)
            .ThenByDescending(call => call.Id)
            .Take(RecentLimit)
            .Select(call => new
            {
                call.Id,
                call.CapturedAtUtc,
                call.Channel,
                IsFollowUp = call.FollowUpOfId != null,
                call.RepId,
                RepName = call.Rep.Name
            })
            .ToListAsync(cancellationToken);

        // A draft is still being written, so only the rep who is writing it sees it.
        IQueryable<LocationOrder> orders = db.LocationOrders.AsNoTracking()
            .Where(order => order.LocationId == locationId &&
                (order.RepId == repId || (includeOtherReps && order.State != LocationOrderState.Draft)));
        int?[] callIds = [.. calls.Select(call => (int?)call.Id)];
        var onCalls = await orders
            .Where(order => callIds.Contains(order.CallId))
            .OrderBy(order => order.CapturedAtUtc)
            .ThenBy(order => order.Id)
            .Select(order => new { order.CallId, Order = new RecordedOrder(order.Id, order.State, order.Despatched) })
            .ToListAsync(cancellationToken);
        var onTheirOwn = await orders
            .Where(order => order.CallId == null)
            .OrderByDescending(order => order.CapturedAtUtc)
            .ThenByDescending(order => order.Id)
            .Take(RecentLimit)
            .Select(order => new
            {
                order.Id,
                order.CapturedAtUtc,
                order.State,
                order.Despatched,
                order.RepId,
                RepName = order.Rep.Name
            })
            .ToListAsync(cancellationToken);

        ILookup<int?, RecordedOrder> ordersByCall = onCalls.ToLookup(row => row.CallId, row => row.Order);
        return
        [
            .. calls
                .Select(call => new LocationActivity(
                    BusinessCalendar.ToLocal(call.CapturedAtUtc),
                    call.RepId == repId ? null : call.RepName,
                    call.Id,
                    call.Channel,
                    call.IsFollowUp,
                    [.. ordersByCall[call.Id]]))
                .Concat(onTheirOwn.Select(order => new LocationActivity(
                    BusinessCalendar.ToLocal(order.CapturedAtUtc),
                    order.RepId == repId ? null : order.RepName,
                    null,
                    null,
                    false,
                    [new RecordedOrder(order.Id, order.State, order.Despatched)])))
                .OrderByDescending(activity => activity.At)
                .Take(RecentLimit)
        ];
    }
}
