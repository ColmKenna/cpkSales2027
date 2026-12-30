using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Tablet;

internal static class OfflineCaptures
{
    /// <summary>
    ///     Says when a rep recorded something on a tablet. Returns null when the snapshot that it names is not the rep's, or
    ///     did not have the location.
    /// </summary>
    /// <param name="locationId">Where they recorded it, or null when that is no location.</param>
    public static async Task<DateTimeOffset?> FindCapturedAtAsync(
        this OrderingDbContext db,
        string repId,
        OfflineCapture captured,
        int? locationId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var snapshot = await db.RepSnapshots
            .Where(s => s.Id == captured.SnapshotId && s.RepId == repId)
            .Select(s => new { s.TakenAtUtc, s.LocationIds })
            .SingleOrDefaultAsync(cancellationToken);
        if (snapshot is null || (locationId is { } id && !snapshot.LocationIds.Contains(id)))
            return null;

        return captured.Clamp(snapshot.TakenAtUtc, now);
    }

    // The tablet's clock can be wrong, but the rep recorded it after the snapshot and before now.
    public static DateTimeOffset Clamp(this OfflineCapture captured, DateTimeOffset takenAtUtc, DateTimeOffset now) =>
        captured.At < takenAtUtc ? takenAtUtc
            : captured.At > now ? now
            : captured.At.ToUniversalTime();
}

/// <summary>What the server says about something that a tablet sent, once it is saved.</summary>
/// <param name="Changes">What had changed by the time that it was sent. It was saved all the same.</param>
internal sealed record SavedCapture(int Id, IReadOnlyList<CaptureChange> Changes);
