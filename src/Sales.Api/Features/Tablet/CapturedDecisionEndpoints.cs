using System.Security.Claims;
using Sales.Api.Data;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Tablet;

/// <summary>
///     The endpoint that a tablet sends what a rep decided about a visit in the Cycle End Digest to. The caller is always the
///     rep.
/// </summary>
internal static class CapturedDecisionEndpoints
{
    /// <param name="Reason">Why it was missed, or null.</param>
    private sealed record SendDecision(OfflineCapture? Captured, CycleEndDecision Decision, string? Reason);

    public static void MapCapturedDecisionEndpoints(this RouteGroupBuilder rep) =>
        rep.MapPost("/cycle-end/visits/{visitId:int}/captured-decisions", SaveAsync);

    private static async Task<IResult> SaveAsync(
        int visitId,
        SendDecision request,
        ClaimsPrincipal user,
        OrderingDbContext db,
        CycleEndStore store,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        if (request.Captured is not { } captured)
            return ValidationProblems.SingleField(
                nameof(request.Captured), "Say when the rep decided, and with which snapshot.");
        if (!Enum.IsDefined(request.Decision))
            return ValidationProblems.SingleField(nameof(request.Decision), "Choose what happens to the visit.");

        VisitSettlement settlement = new VisitSettlement(visitId, request.Decision, request.Reason).Cleaned;
        if (settlement.Reason?.Length > CycleEndRules.MaxReasonLength)
            return ValidationProblems.SingleField(
                nameof(request.Reason), $"A reason can have at most {CycleEndRules.MaxReasonLength} characters.");

        // A visit that was left with the rep can be at a location that the snapshot does not have.
        string repId = user.FindFirstValue("sub")!;
        if (await db.FindCapturedAtAsync(
                repId, captured, locationId: null, clock.GetUtcNow(), cancellationToken) is not { } capturedAt)
            return ValidationProblems.SingleField(nameof(request.Captured), "Name a snapshot of yours.");

        return Results.Ok(new SavedCapture(
            visitId, await store.SaveCapturedAsync(repId, settlement, capturedAt, cancellationToken)));
    }
}
