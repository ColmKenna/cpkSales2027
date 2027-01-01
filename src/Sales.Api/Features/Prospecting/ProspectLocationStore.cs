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
                    RepId = rep.Id,
                    CapturedAtUtc = prospect.CreatedAtUtc
                });
            await db.SaveChangesAsync(cancellation);
            await db.GiveToAsync(coverage, location.Id, rep.Id, rep.Id, cancellation);
            return new OpenProspectLocationResult(OpenProspectLocationStatus.Opened, location.Id);
        }, cancellationToken);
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
