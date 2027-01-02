using Microsoft.EntityFrameworkCore;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Prospecting;

internal enum OpenProspectLocationStatus
{
    Opened,

    /// <summary>The rep has no such prospect.</summary>
    NotFound,

    /// <summary>Head Office closed it as a duplicate.</summary>
    Closed,

    /// <summary>A manager gave its location to somebody else.</summary>
    NotAssigned
}

/// <param name="LocationId">Has a value when it was opened.</param>
internal readonly record struct OpenProspectLocationResult(OpenProspectLocationStatus Status, int? LocationId = null);

/// <summary>Where what a rep recorded at a prospect with a tablet belongs by the time that it is sent.</summary>
/// <param name="IsClosed">
///     Whether Head Office closed the prospect as a duplicate. The location is then that of what it turned out to be, which
///     can be somebody else's.
/// </param>
internal sealed record ProspectPlace(int LocationId, bool IsClosed)
{
    /// <summary>The prospect's own location, or null when it was closed.</summary>
    public int? OwnLocationId => IsClosed ? null : LocationId;

    /// <summary>Adds what happened to the prospect, which also says why the location need not be the rep's.</summary>
    public IReadOnlyList<CaptureChange> AddTo(IReadOnlyList<CaptureChange> changes) => IsClosed
        ? [CaptureChange.ProspectClosed, .. changes.Where(change => change != CaptureChange.LocationReassigned)]
        : changes;
}

/// <summary>Gives prospects a location, so that a rep can record calls and take orders there as at any other.</summary>
internal sealed class ProspectLocationStore(
    OrderingDbContext db, CoverageStore coverage, RepStore reps)
{
    /// <summary>
    ///     Finds the prospect's location, or makes it the first time. It belongs to a customer that is marked as a prospect,
    ///     and to the rep, also when somebody else has the rest of the town. A town that was archived since the visit does not
    ///     stop it.
    /// </summary>
    public async Task<OpenProspectLocationResult> OpenAsync(
        StaffMember rep, int prospectId, CancellationToken cancellationToken = default)
    {
        await reps.SaveAsync(rep, cancellationToken);
        return await db.InSerializableTransactionAsync(async cancellation =>
        {
            if (await db.Prospects.SingleOrDefaultAsync(
                    p => p.Id == prospectId && p.RepId == rep.Id, cancellation) is not { } prospect)
                return new OpenProspectLocationResult(OpenProspectLocationStatus.NotFound);
            if (prospect.Outcome is not null)
                return new OpenProspectLocationResult(OpenProspectLocationStatus.Closed);
            if (prospect.LocationId is { } existing)
                return await coverage.IsAssignedAsync(existing, rep.Id, cancellation)
                    ? new OpenProspectLocationResult(OpenProspectLocationStatus.Opened, existing)
                    : new OpenProspectLocationResult(OpenProspectLocationStatus.NotAssigned);

            return new OpenProspectLocationResult(
                OpenProspectLocationStatus.Opened, await MakeLocationAsync(prospect, rep.Id, rep.Id, cancellation));
        }, cancellationToken);
    }

    /// <summary>
    ///     Finds where the calls and orders belong that a rep recorded at their prospect with a tablet, whatever happened to
    ///     the prospect since. Its location is made when it has none. Those of a prospect that Head Office closed belong at
    ///     the location that it is, or with the prospect that it was merged into, where the earlier ones are too. Returns
    ///     null when the rep has no such prospect.
    /// </summary>
    /// <param name="submissionId">See <see cref="Prospect.SubmissionId" />.</param>
    public async Task<ProspectPlace?> FindPlaceAsync(
        StaffMember rep, Guid submissionId, CancellationToken cancellationToken = default)
    {
        await reps.SaveAsync(rep, cancellationToken);
        return await db.InSerializableTransactionAsync(async cancellation =>
        {
            if (await db.Prospects.Include(p => p.MergedInto).SingleOrDefaultAsync(
                    p => p.SubmissionId == submissionId && p.RepId == rep.Id, cancellation) is not { } sent)
                return null;

            Prospect prospect = sent.MergedInto ?? sent;
            if ((prospect.DuplicateOfId ?? prospect.LocationId) is { } known)
                return new ProspectPlace(known, sent.Outcome is not null);

            // The name of the other prospect's rep need not be known yet.
            string repId = await db.Reps.AnyAsync(other => other.Id == prospect.RepId, cancellation)
                ? prospect.RepId
                : rep.Id;
            return new ProspectPlace(
                await MakeLocationAsync(prospect, repId, rep.Id, cancellation), sent.Outcome is not null);
        }, cancellationToken);
    }

    /// <param name="repId">Who gets it.</param>
    private async Task<int> MakeLocationAsync(
        Prospect prospect, string repId, string assignedById, CancellationToken cancellationToken)
    {
        string normalized = NameRules.Normalize(prospect.Name);
        var location = new Location
        {
            CustomerId = 0,
            Customer = new Customer { Name = prospect.Name, NormalizedName = normalized, IsProspect = true },
            TownId = prospect.TownId,
            Name = prospect.Name,
            NormalizedName = normalized
        };
        prospect.Location = location;
        if (prospect.Position is { } reading)
            db.LocationPositions.Add(new LocationPosition
            {
                LocationId = 0,
                Location = location,
                Latitude = reading.Position.Latitude,
                Longitude = reading.Position.Longitude,
                AccuracyMetres = reading.AccuracyMetres,
                RepId = repId,
                CapturedAtUtc = prospect.CreatedAtUtc
            });
        await db.SaveChangesAsync(cancellationToken);
        await db.GiveToAsync(coverage, location.Id, repId, assignedById, cancellationToken);
        return location.Id;
    }
}

/// <summary>What happens to the location of a prospect, as part of a larger change in a serializable transaction.</summary>
internal static class ProspectLocations
{
    /// <summary>Assigns the location to a rep, whoever has it. Nothing changes when they have it already.</summary>
    public static async Task GiveToAsync(
        this OrderingDbContext db,
        CoverageStore coverage,
        int locationId,
        string repId,
        string assignedById,
        CancellationToken cancellationToken)
    {
        string? owner = await db.OwnersNow().Where(o => o.Location.Id == locationId).Select(o => o.RepId)
            .SingleAsync(cancellationToken);
        if (owner == repId)
            return;

        AssignStatus status = await coverage.AssignInTransactionAsync(
            new PlaceKey(CoverageLevel.Location, locationId), repId, assignedById, [new ExpectedMove(owner, 1)],
            visits: null, cancellationToken);
        if (status != AssignStatus.Assigned)
            throw new InvalidOperationException($"Location {locationId} could not be assigned: {status}.");
    }

    /// <summary>
    ///     Moves the calls and orders of a prospect that turned out to be another location there, and closes the location that
    ///     the prospect had. The orders keep their prices, and a pending one still waits for its cut-off.
    /// </summary>
    public static async Task MoveRecordsAsync(
        this OrderingDbContext db,
        int fromLocationId,
        int toLocationId,
        string userId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await db.Calls.Where(call => call.LocationId == fromLocationId)
            .ExecuteUpdateAsync(call => call.SetProperty(c => c.LocationId, toLocationId), cancellationToken);
        await db.LocationOrders.Where(order => order.LocationId == fromLocationId)
            .ExecuteUpdateAsync(
                order => order
                    .SetProperty(o => o.LocationId, toLocationId)
                    .SetProperty(o => o.Revision, o => o.Revision + 1),
                cancellationToken);
        await db.CloseForGoodAsync(fromLocationId, userId, now, cancellationToken);
    }
}
