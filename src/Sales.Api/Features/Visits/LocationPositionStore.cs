using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Tablet;

namespace Sales.Api.Features.Visits;

/// <summary>
///     A position as a rep sees it. RepName is who took it, or null when the reader did. AccuracyMetres is null when
///     Head Office entered it, and then RepName is null too. CapturedAt is in the reps' local time.
/// </summary>
internal sealed record RepPosition(
    int Id, double Latitude, double Longitude, double? AccuracyMetres, string? RepName, DateTimeOffset CapturedAt);

/// <summary>What a rep's device read.</summary>
internal sealed record PositionReading(GeoPosition Position, double AccuracyMetres);

/// <summary>How far a reading is from where the location should be.</summary>
/// <param name="Town">The town that it was measured from, or null for the position that the location has now.</param>
internal sealed record FarReading(double DistanceKm, string? Town);

/// <param name="Far">Why the rep must confirm the reading before it is saved, or null when it was saved.</param>
/// <param name="IsClosed">Whether nothing was saved because the location is closed for good.</param>
internal sealed record CapturePositionResult(FarReading? Far, bool IsClosed = false);

internal enum CaptureOfflineStatus
{
    Saved,

    /// <summary>The snapshot that the reading names is not the rep's, or the location was not in it.</summary>
    NotInSnapshot,

    /// <summary>The submission id was used already, for another reading.</summary>
    SavedDifferently
}

internal readonly record struct CaptureOfflineResult(CaptureOfflineStatus Status, SavedCapture? Saved = null);

internal enum RevertPositionStatus
{
    Reverted,

    /// <summary>The location is not the rep's now, or never had this position.</summary>
    NotFound,

    /// <summary>Someone has taken another position since.</summary>
    PositionChanged,

    /// <summary>The location is closed for good, so its position stays as it is.</summary>
    LocationClosed
}

internal enum EnterPositionStatus
{
    Saved,

    /// <summary>It is far from the town, so it must be confirmed before it is saved.</summary>
    Far,

    /// <summary>The customer has no such location.</summary>
    NotFound,

    /// <summary>The location has another position by now.</summary>
    HasPosition
}

internal readonly record struct EnterPositionResult(EnterPositionStatus Status, FarReading? Far = null);

/// <summary>Keeps the positions that reps take at their locations, and those that Head Office enters.</summary>
internal sealed class LocationPositionStore(OrderingDbContext db, CoverageStore coverage, TimeProvider timeProvider)
{
    /// <summary>
    ///     Reads the position of each of some locations and then the one before it, which a rep can go back to. There are
    ///     fewer than two when it has no more.
    /// </summary>
    public async Task<ILookup<int, RepPosition>> ReadLatestAsync(
        IReadOnlyCollection<int> locationIds, string repId, CancellationToken cancellationToken = default)
    {
        IQueryable<LocationPosition> standing = LatestFirst(db.LocationPositions.AsNoTracking()
            .Where(p => p.RevertedAtUtc == null));
        var positions = await LatestFirst(db.Locations.Where(l => locationIds.Contains(l.Id))
                .SelectMany(l => standing.Where(p => p.LocationId == l.Id).Take(2)))
            .Select(p => new
            {
                p.LocationId, p.Id, p.Latitude, p.Longitude, p.AccuracyMetres, p.RepId, RepName = p.Rep!.Name,
                p.CapturedAtUtc
            })
            .ToListAsync(cancellationToken);
        return positions.ToLookup(p => p.LocationId, p => new RepPosition(
            p.Id,
            p.Latitude,
            p.Longitude,
            p.AccuracyMetres,
            p.RepId == repId ? null : p.RepName,
            BusinessCalendar.ToLocal(p.CapturedAtUtc)));
    }

    /// <summary>The same for one location.</summary>
    public async Task<IReadOnlyList<RepPosition>> ReadAsync(
        int locationId, string repId, CancellationToken cancellationToken = default) =>
        [.. (await ReadLatestAsync([locationId], repId, cancellationToken))[locationId]];

    /// <summary>
    ///     Saves a reading as the location's position, unless it is far from where the location should be and the rep has
    ///     not confirmed it, or the location is closed for good. Sending the same reading again saves it once. Returns
    ///     null when the location is not the rep's now.
    /// </summary>
    public Task<CapturePositionResult?> CaptureAsync(
        int locationId,
        string repId,
        PositionReading reading,
        bool isConfirmed,
        CancellationToken cancellationToken = default) =>
        db.InSerializableTransactionAsync<CapturePositionResult?>(async cancellation =>
        {
            if (!await coverage.IsAssignedAsync(locationId, repId, cancellation))
                return null;

            LocationPosition? current = await Standing(locationId).FirstOrDefaultAsync(cancellation);
            GeoPosition? saved = current is null ? null : new GeoPosition(current.Latitude, current.Longitude);
            if (saved == reading.Position && current!.RepId == repId)
                return new CapturePositionResult(Far: null);
            if (await db.IsClosedForGoodAsync(locationId, cancellation))
                return new CapturePositionResult(Far: null, IsClosed: true);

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
    ///     Saves a reading that the rep took with a tablet and sends now, whatever happened to the location since the
    ///     snapshot. The tablet has asked the rep about one that was far from where the location should be. Sending the same
    ///     reading again saves it once.
    /// </summary>
    public async Task<CaptureOfflineResult> CaptureOfflineAsync(
        int locationId,
        string repId,
        Guid submissionId,
        PositionReading reading,
        OfflineCapture captured,
        CancellationToken cancellationToken = default)
    {
        LocationPosition? position = await FindAsync();
        if (position is null)
        {
            if (await db.FindCapturedAtAsync(
                    repId, captured, locationId, timeProvider.GetUtcNow(), cancellationToken) is not { } capturedAt)
                return new CaptureOfflineResult(CaptureOfflineStatus.NotInSnapshot);

            var taken = new LocationPosition
            {
                SubmissionId = submissionId,
                LocationId = locationId,
                Latitude = reading.Position.Latitude,
                Longitude = reading.Position.Longitude,
                AccuracyMetres = reading.AccuracyMetres,
                RepId = repId,
                CapturedAtUtc = capturedAt
            };
            if (await db.TryInsertAsync(taken, async () => (position = await FindAsync()) is not null, cancellationToken))
                position = taken;
        }

        if ((position!.LocationId, position.Latitude, position.Longitude, position.AccuracyMetres) !=
            (locationId, reading.Position.Latitude, reading.Position.Longitude, reading.AccuracyMetres))
            return new CaptureOfflineResult(CaptureOfflineStatus.SavedDifferently);

        List<CaptureChange> changes = await FindChangesAsync(locationId, repId, cancellationToken);
        if (await Standing(locationId).Select(p => p.Id).FirstOrDefaultAsync(cancellationToken) != position.Id)
            changes.Add(CaptureChange.PositionReplaced);
        return new CaptureOfflineResult(CaptureOfflineStatus.Saved, new SavedCapture(position.Id, changes));

        Task<LocationPosition?> FindAsync() => db.LocationPositions.AsNoTracking()
            .SingleOrDefaultAsync(p => p.RepId == repId && p.SubmissionId == submissionId, cancellationToken);
    }

    /// <summary>
    ///     Goes back to the position before this one, or to none when there is no earlier one. Doing it again is safe.
    /// </summary>
    /// <param name="positionId">The position that the rep saw. Nothing changes when it is no longer the latest.</param>
    public Task<RevertPositionStatus> RevertAsync(
        int locationId, string repId, int positionId, CancellationToken cancellationToken = default) =>
        db.InSerializableTransactionAsync(async cancellation =>
        {
            if (!await coverage.IsAssignedAsync(locationId, repId, cancellation))
                return RevertPositionStatus.NotFound;

            LocationPosition? position = await db.LocationPositions
                .SingleOrDefaultAsync(p => p.Id == positionId && p.LocationId == locationId, cancellation);
            if (position is null)
                return RevertPositionStatus.NotFound;
            if (position.RevertedAtUtc is not null)
                return RevertPositionStatus.Reverted;
            if (await db.IsClosedForGoodAsync(locationId, cancellation))
                return RevertPositionStatus.LocationClosed;
            if (await Standing(locationId).Select(p => p.Id).FirstAsync(cancellation) != positionId)
                return RevertPositionStatus.PositionChanged;

            position.RevertedAtUtc = timeProvider.GetUtcNow();
            await db.SaveChangesAsync(cancellation);
            return RevertPositionStatus.Reverted;
        }, cancellationToken);

    /// <summary>
    ///     Takes a position back that a rep found wrong with a tablet and sends now, whatever happened to the location since
    ///     the snapshot. It was wrong even if someone has taken another one in the meantime. Sending it again is safe.
    ///     Returns null when the snapshot is not the rep's or did not have the location, or the location never had the
    ///     position.
    /// </summary>
    public async Task<SavedCapture?> RevertOfflineAsync(
        int locationId, string repId, int positionId, OfflineCapture captured, CancellationToken cancellationToken = default)
    {
        if (await db.FindCapturedAtAsync(
                repId, captured, locationId, timeProvider.GetUtcNow(), cancellationToken) is not { } capturedAt ||
            await db.LocationPositions.AsNoTracking().SingleOrDefaultAsync(
                p => p.Id == positionId && p.LocationId == locationId, cancellationToken) is not { } position)
            return null;

        await db.LocationPositions.Where(p => p.Id == positionId && p.RevertedAtUtc == null)
            .ExecuteUpdateAsync(
                update => update.SetProperty(p => p.RevertedAtUtc, (DateTimeOffset?)capturedAt), cancellationToken);

        List<CaptureChange> changes = await FindChangesAsync(locationId, repId, cancellationToken);
        if (await Standing(locationId).FirstOrDefaultAsync(cancellationToken) is { } current &&
            current.CapturedAtUtc > position.CapturedAtUtc && current.RepId != repId)
            changes.Add(CaptureChange.PositionReplaced);
        return new SavedCapture(positionId, changes);
    }

    /// <summary>
    ///     Saves a position that Head Office read from a map, for a location that has none. It never replaces one, so
    ///     what a rep's device read on site stays. Sending the same position again saves it once.
    /// </summary>
    public Task<EnterPositionResult> EnterMissingAsync(
        int customerId,
        int locationId,
        GeoPosition position,
        bool isConfirmed,
        string enteredById,
        CancellationToken cancellationToken = default) =>
        db.InSerializableTransactionAsync(async cancellation =>
        {
            if (!await db.Locations.AnyAsync(l => l.Id == locationId && l.CustomerId == customerId, cancellation))
                return new EnterPositionResult(EnterPositionStatus.NotFound);

            if (await Standing(locationId).FirstOrDefaultAsync(cancellation) is { } current)
                return new EnterPositionResult(
                    current.EnteredById == enteredById &&
                    new GeoPosition(current.Latitude, current.Longitude) == position
                        ? EnterPositionStatus.Saved
                        : EnterPositionStatus.HasPosition);

            if (!isConfirmed && await FindFarAsync(locationId, position, saved: null, cancellation) is { } far)
                return new EnterPositionResult(EnterPositionStatus.Far, far);

            db.LocationPositions.Add(new LocationPosition
            {
                LocationId = locationId,
                Latitude = position.Latitude,
                Longitude = position.Longitude,
                EnteredById = enteredById,
                CapturedAtUtc = timeProvider.GetUtcNow()
            });
            await db.SaveChangesAsync(cancellation);
            return new EnterPositionResult(EnterPositionStatus.Saved);
        }, cancellationToken);

    /// <summary>Finds what happened to the location by the time that something from a tablet arrives.</summary>
    private async Task<List<CaptureChange>> FindChangesAsync(
        int locationId, string repId, CancellationToken cancellationToken)
    {
        List<CaptureChange> changes = [];
        if (!await coverage.IsAssignedAsync(locationId, repId, cancellationToken))
            changes.Add(CaptureChange.LocationReassigned);
        if (await db.IsClosedForGoodAsync(locationId, cancellationToken))
            changes.Add(CaptureChange.LocationClosed);
        return changes;
    }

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
        LatestFirst(db.LocationPositions.AsNoTracking()
            .Where(p => p.LocationId == locationId && p.RevertedAtUtc == null));

    // A tablet can send a reading long after it was taken. What was read on site counts before what a map said. The
    // planner sorts them in the same way.
    private static IQueryable<LocationPosition> LatestFirst(IQueryable<LocationPosition> positions) =>
        positions.OrderByDescending(p => p.RepId != null)
            .ThenByDescending(p => p.CapturedAtUtc)
            .ThenByDescending(p => p.Id);
}
