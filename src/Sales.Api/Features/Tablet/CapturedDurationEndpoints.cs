using System.Security.Claims;
using Sales.Api.Data;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Tablet;

/// <summary>The endpoint that a tablet sends the minutes of visits to. The caller is always the rep.</summary>
internal static class CapturedDurationEndpoints
{
    /// <summary>One visit completes a location's visits due and its campaigns' ones, so it never has this many.</summary>
    private const int MaxVisits = 200;

    /// <param name="Minutes">Null for the location's Visit Duration.</param>
    private sealed record SendDuration(OfflineCapture? Captured, int? Minutes, SeenDuration[]? Visits);

    public static void MapCapturedDurationEndpoints(this RouteGroupBuilder rep) =>
        rep.MapPost("/locations/{locationId:int}/captured-durations", SaveAsync);

    private static async Task<IResult> SaveAsync(
        int locationId,
        SendDuration request,
        ClaimsPrincipal user,
        OrderingDbContext db,
        VisitScheduleStore store,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        if (request.Captured is not { } captured)
            return ValidationProblems.SingleField(
                nameof(request.Captured), "Say when the minutes were set, and with which snapshot.");
        if (request.Visits is not { Length: > 0 and <= MaxVisits } visits || visits.Any(visit => visit is null) ||
            visits.DistinctBy(visit => visit.Id).Count() != visits.Length)
            return ValidationProblems.SingleField(nameof(request.Visits), "Name each visit once.");
        if (LocationProfileEndpoints.CheckVisits(everyWeeks: null, request.Minutes) is { } problem)
            return problem;

        string repId = user.FindFirstValue("sub")!;
        if (await db.FindCapturedAtAsync(
                repId, captured, locationId, clock.GetUtcNow(), cancellationToken) is null)
            return ValidationProblems.SingleField(
                nameof(request.Captured), "Name a snapshot of yours that has the location.");

        return Results.Ok(new SavedCapture(
            locationId,
            await store.SaveCapturedDurationAsync(locationId, repId, request.Minutes, visits, cancellationToken)));
    }
}
