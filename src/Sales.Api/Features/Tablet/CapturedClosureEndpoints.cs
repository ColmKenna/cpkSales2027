using System.Security.Claims;
using Sales.Api.Data;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Tablet;

/// <summary>
///     The endpoint that a tablet sends the days on which a location is closed for a while to. The caller is always the
///     rep.
/// </summary>
internal static class CapturedClosureEndpoints
{
    /// <param name="Closure">Null when the location was open again, or a closure that had not begun was cancelled.</param>
    /// <param name="Seen">The closure that the tablet showed, or null for none.</param>
    private sealed record SendClosure(OfflineCapture? Captured, ClosedDays? Closure, ClosedDays? Seen);

    public static void MapCapturedClosureEndpoints(this RouteGroupBuilder rep) =>
        rep.MapPost("/locations/{locationId:int}/captured-closures", SaveAsync);

    private static async Task<IResult> SaveAsync(
        int locationId,
        SendClosure request,
        ClaimsPrincipal user,
        OrderingDbContext db,
        TemporaryClosureStore store,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        if (request.Captured is not { } captured)
            return ValidationProblems.SingleField(
                nameof(request.Captured), "Say when the days were entered, and with which snapshot.");

        string repId = user.FindFirstValue("sub")!;
        if (await db.FindCapturedAtAsync(
                repId, captured, locationId, clock.GetUtcNow(), cancellationToken) is not { } capturedAt)
            return ValidationProblems.SingleField(
                nameof(request.Captured), "Name a snapshot of yours that has the location.");

        CapturedClosureResult result = await store.SaveCapturedAsync(
            locationId, repId, request.Closure, request.Seen, capturedAt, cancellationToken);
        return result.Problem is { } problem
            ? ValidationProblems.SingleField(nameof(request.Closure), problem)
            : Results.Ok(new SavedCapture(locationId, result.Changes));
    }
}
