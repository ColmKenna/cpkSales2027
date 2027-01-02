using System.Security.Claims;
using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Visits;

/// <summary>The endpoints a rep uses to find their locations and open one. The caller is always the rep.</summary>
internal static class RepLocationEndpoints
{
    /// <param name="IsConfirmed">Whether the rep has seen that the reading is far from where the location should be.</param>
    /// <param name="SubmissionId">New for each reading that a tablet sends. Null on the website.</param>
    /// <param name="Captured">Set when the rep took it with a tablet and sends it now.</param>
    private sealed record CapturePosition(
        double? Latitude, double? Longitude, double? AccuracyMetres, bool IsConfirmed, Guid? SubmissionId,
        OfflineCapture? Captured);

    private sealed record RevertedPosition(int Id);

    private sealed record RevertOffline(OfflineCapture? Captured);

    public static void MapRepLocationEndpoints(this RouteGroupBuilder rep)
    {
        RouteGroupBuilder locations = rep.MapGroup("/locations");
        locations.MapGet("/", SearchAsync);
        locations.MapGet("/{locationId:int}", FindAsync);
        locations.MapPost("/{locationId:int}/positions", CapturePositionAsync);
        locations.MapDelete("/{locationId:int}/positions/{positionId:int}", RevertPositionAsync);
        locations.MapPost("/{locationId:int}/positions/{positionId:int}/captured-reverts", RevertOfflineAsync);
    }

    private static async Task<IResult> SearchAsync(
        string? search, int? after, ClaimsPrincipal user, RepLocationStore store, CancellationToken cancellationToken)
    {
        if (search?.Length > CustomerDirectory.MaxNameLength)
            return Results.BadRequest();

        return await store.SearchAsync(user.FindFirstValue("sub")!, search, after, cancellationToken) is { } page
            ? Results.Ok(page)
            : Results.NotFound();
    }

    private static async Task<IResult> FindAsync(
        int locationId, ClaimsPrincipal user, RepLocationStore store, CancellationToken cancellationToken) =>
        await store.FindAsync(locationId, user.FindFirstValue("sub")!, cancellationToken) is { } location
            ? Results.Ok(location)
            : Results.NotFound();

    private static async Task<IResult> CapturePositionAsync(
        int locationId,
        CapturePosition request,
        ClaimsPrincipal user,
        LocationPositionStore store,
        CancellationToken cancellationToken)
    {
        if (request is not { Latitude: { } latitude, Longitude: { } longitude, AccuracyMetres: { } accuracy } ||
            !PositionRules.IsPosition(latitude, longitude) || !PositionRules.IsAccurate(accuracy))
            return Results.BadRequest();

        string repId = user.FindFirstValue("sub")!;
        var reading = new PositionReading(new GeoPosition(latitude, longitude), accuracy);
        if (request.Captured is { } captured)
        {
            if (request.SubmissionId is not { } submissionId || submissionId == Guid.Empty)
                return ValidationProblems.SingleField(nameof(request.SubmissionId), "Give a submission id.");

            return await store.CaptureOfflineAsync(
                locationId, repId, submissionId, reading, captured, cancellationToken) switch
            {
                { Saved: { } saved } => Results.Ok(saved),
                { Status: CaptureOfflineStatus.NotInSnapshot } => ValidationProblems.SingleField(
                    nameof(request.Captured), "Name a snapshot of yours that has the location."),
                _ => Results.Conflict()
            };
        }

        CapturePositionResult? result = await store.CaptureAsync(
            locationId, repId, reading, request.IsConfirmed, cancellationToken);
        return result switch
        {
            null => Results.NotFound(),
            { IsClosed: true } => Results.Conflict(),
            _ => Results.Ok(result)
        };
    }

    private static async Task<IResult> RevertPositionAsync(
        int locationId,
        int positionId,
        ClaimsPrincipal user,
        LocationPositionStore store,
        CancellationToken cancellationToken) =>
        await store.RevertAsync(locationId, user.FindFirstValue("sub")!, positionId, cancellationToken) switch
        {
            RevertPositionStatus.Reverted => Results.Ok(new RevertedPosition(positionId)),
            RevertPositionStatus.PositionChanged or RevertPositionStatus.LocationClosed => Results.Conflict(),
            _ => Results.NotFound()
        };

    /// <summary>Takes a position back for a rep who did so with a tablet.</summary>
    private static async Task<IResult> RevertOfflineAsync(
        int locationId,
        int positionId,
        RevertOffline request,
        ClaimsPrincipal user,
        LocationPositionStore store,
        CancellationToken cancellationToken) =>
        request.Captured is { } captured && await store.RevertOfflineAsync(
            locationId, user.FindFirstValue("sub")!, positionId, captured, cancellationToken) is { } saved
            ? Results.Ok(saved)
            : ValidationProblems.SingleField(
                nameof(request.Captured), "Name a snapshot of yours that has the location, and a position of that location.");
}
