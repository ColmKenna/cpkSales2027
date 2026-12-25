using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Visits;

/// <summary>
///     A position as a rep sees it. RepName is who took it, or null when the reader did. CapturedAt is in the reps'
///     local time.
/// </summary>
internal sealed record RepPosition(
    int Id, double Latitude, double Longitude, double AccuracyMetres, string? RepName, DateTimeOffset CapturedAt);

/// <summary>What a rep's device read.</summary>
internal sealed record PositionReading(GeoPosition Position, double AccuracyMetres);

/// <summary>How far a reading is from where the location should be.</summary>
/// <param name="Town">The town that it was measured from, or null for the position that the location has now.</param>
internal sealed record FarReading(double DistanceKm, string? Town);

/// <param name="Far">Why the rep must confirm the reading before it is saved, or null when it was saved.</param>
internal sealed record CapturePositionResult(FarReading? Far);

internal enum RevertPositionStatus
{
    Reverted,

    /// <summary>The location is not the rep's now, or never had this position.</summary>
    NotFound,

    /// <summary>Someone has taken another position since.</summary>
    PositionChanged
}

/// <summary>Keeps the positions that reps take at their locations.</summary>
internal sealed class LocationPositionStore(OrderingDbContext db, CoverageStore coverage, TimeProvider timeProvider)
{
    /// <summary>
    ///     Reads the location's position and then the one before it, which a rep can go back to. There are fewer than
    ///     two when it has no more.
    /// </summary>
    public async Task<IReadOnlyList<RepPosition>> ReadAsync(
        int locationId, string repId, CancellationToken cancellationToken = default)
    {
        var positions = await Standing(locationId)
            .Take(2)
            .Select(p => new
            {
                p.Id, p.Latitude, p.Longitude, p.AccuracyMetres, p.RepId, RepName = p.Rep.Name, p.CapturedAtUtc
            })
            .ToListAsync(cancellationToken);
        return positions.ConvertAll(p => new RepPosition(
            p.Id,
            p.Latitude,
            p.Longitude,
            p.AccuracyMetres,
            p.RepId == repId ? null : p.RepName,
            BusinessCalendar.ToLocal(p.CapturedAtUtc)));
    }

    /// <summary>
    ///     Saves a reading as the location's position, unless it is far from where the location should be and the rep has
    ///     not confirmed it. Sending the same reading again saves it once. Returns null when the location is not the
    ///     rep's now.
    /// </summary>
    public Task<CapturePositionResult?> CaptureAsync(
        int locationId,
        string repId,
        PositionReading reading,
        bool isConfirmed,
        CancellationToken cancellationToken = default) =>
        db.InSerializableTransactionAsync<CapturePositionResult?>(async cancellation =>
        {
            if (await coverage.ReadOwnershipAsync(locationId, repId, cancellation) != RepOwnership.Current)
                return null;

            LocationPosition? current = await Standing(locationId).FirstOrDefaultAsync(cancellation);
            GeoPosition? saved = current is null ? null : new GeoPosition(current.Latitude, current.Longitude);
            if (saved == reading.Position && current!.RepId == repId)
                return new CapturePositionResult(Far: null);

            if (!isConfirmed && await FindFarAsync(locationId, reading.Position, saved, cancellation) is { } far)
                return new CapturePositionResult(far);

            db.LocationPositions.Add(new LocationPosition
            {
                LocationId = locationId,
                Latitude = reading.Position.Latitude,
                Longitude = reading.Position.Longitude,
                AccuracyMetres = reading.AccuracyMetres,
                RepId = repId,
                CapturedAtUtc = timeProvider.GetUtcNow()
            });
            await db.SaveChangesAsync(cancellation);
            return new CapturePositionResult(Far: null);
        }, cancellationToken);

    /// <summary>
    ///     Goes back to the position before this one, or to none when there is no earlier one. Doing it again is safe.
    /// </summary>
    /// <param name="positionId">The position that the rep saw. Nothing changes when it is no longer the latest.</param>
    public Task<RevertPositionStatus> RevertAsync(
        int locationId, string repId, int positionId, CancellationToken cancellationToken = default) =>
        db.InSerializableTransactionAsync(async cancellation =>
        {
            if (await coverage.ReadOwnershipAsync(locationId, repId, cancellation) != RepOwnership.Current)
                return RevertPositionStatus.NotFound;

            LocationPosition? position = await db.LocationPositions
                .SingleOrDefaultAsync(p => p.Id == positionId && p.LocationId == locationId, cancellation);
            if (position is null)
                return RevertPositionStatus.NotFound;
            if (position.RevertedAtUtc is not null)
                return RevertPositionStatus.Reverted;
            if (await Standing(locationId).Select(p => p.Id).FirstAsync(cancellation) != positionId)
                return RevertPositionStatus.PositionChanged;

            position.RevertedAtUtc = timeProvider.GetUtcNow();
            await db.SaveChangesAsync(cancellation);
            return RevertPositionStatus.Reverted;
        }, cancellationToken);

    // The town is where Head Office expects the location. Without its position, the last one taken is the best guess.
    private async Task<FarReading?> FindFarAsync(
        int locationId, GeoPosition reading, GeoPosition? saved, CancellationToken cancellationToken)
    {
        Town town = await db.Locations.AsNoTracking()
            .Where(l => l.Id == locationId).Select(l => l.Town).SingleAsync(cancellationToken);
        if ((town.Position ?? saved) is not { } expected)
            return null;

        double distance = reading.DistanceKmTo(expected);
        return distance > PositionRules.MaxExpectedKm
            ? new FarReading(distance, town.Position is null ? null : town.Name)
            : null;
    }

    private IQueryable<LocationPosition> Standing(int locationId) =>
        db.LocationPositions.AsNoTracking()
            .Where(p => p.LocationId == locationId && p.RevertedAtUtc == null)
            .OrderByDescending(p => p.Id);
}
