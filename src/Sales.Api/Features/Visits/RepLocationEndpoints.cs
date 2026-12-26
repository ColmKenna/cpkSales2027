using System.Security.Claims;
using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Visits;

/// <summary>The endpoints a rep uses to find their locations and open one. The caller is always the rep.</summary>
internal static class RepLocationEndpoints
{
    /// <param name="IsConfirmed">Whether the rep has seen that the reading is far from where the location should be.</param>
    private sealed record CapturePosition(
        double? Latitude, double? Longitude, double? AccuracyMetres, bool IsConfirmed);

    private sealed record RevertedPosition(int Id);

    public static void MapRepLocationEndpoints(this RouteGroupBuilder rep)
    {
        RouteGroupBuilder locations = rep.MapGroup("/locations");
        locations.MapGet("/", SearchAsync);
        locations.MapGet("/{locationId:int}", FindAsync);
        locations.MapPost("/{locationId:int}/positions", CapturePositionAsync);
        locations.MapDelete("/{locationId:int}/positions/{positionId:int}", RevertPositionAsync);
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

        CapturePositionResult? result = await store.CaptureAsync(
            locationId,
            user.FindFirstValue("sub")!,
            new PositionReading(new GeoPosition(latitude, longitude), accuracy),
            request.IsConfirmed,
            cancellationToken);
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
}
