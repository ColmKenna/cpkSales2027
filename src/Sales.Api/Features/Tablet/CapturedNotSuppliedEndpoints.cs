using System.Security.Claims;
using Sales.Api.Data;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Tablet;

/// <summary>
///     The endpoint that a tablet sends what a rep said about an order that lost products at its cut-off to: that they told
///     the customer, or that they take that back. The caller is always the rep.
/// </summary>
internal static class CapturedNotSuppliedEndpoints
{
    private sealed record SendAnswer(OfflineCapture? Captured, bool? IsTold);

    public static void MapCapturedNotSuppliedEndpoints(this RouteGroupBuilder rep) =>
        rep.MapPost("/locations/{locationId:int}/orders/{orderId:int}/captured-told", SaveAsync);

    private static async Task<IResult> SaveAsync(
        int locationId,
        int orderId,
        SendAnswer request,
        ClaimsPrincipal user,
        OrderingDbContext db,
        NotSuppliedStore store,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        if (request.Captured is not { } captured)
            return ValidationProblems.SingleField(
                nameof(request.Captured), "Say when the customer was told, and with which snapshot.");
        if (request.IsTold is not { } isTold)
            return ValidationProblems.SingleField(nameof(request.IsTold), "Say whether the customer was told.");

        // The rep who took an order tells the customer, also when the location was somebody else's by then.
        string repId = user.FindFirstValue("sub")!;
        DateTimeOffset now = clock.GetUtcNow();
        if (await db.FindCapturedAtAsync(repId, captured, locationId: null, now, cancellationToken) is not { } capturedAt)
            return ValidationProblems.SingleField(nameof(request.Captured), "Name a snapshot of yours.");

        bool wasTheirs = await db.FindCapturedAtAsync(repId, captured, locationId, now, cancellationToken) is not null;
        return await store.SaveCapturedAsync(
            locationId, repId, orderId, isTold, capturedAt, wasTheirs, cancellationToken) is { } changes
            ? Results.Ok(new SavedCapture(orderId, changes))
            : Results.NotFound();
    }
}
