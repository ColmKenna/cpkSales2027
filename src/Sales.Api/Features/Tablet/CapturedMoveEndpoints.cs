using System.Security.Claims;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Tablet;

/// <summary>The endpoint that a tablet sends moved visits to. The caller is always the rep.</summary>
internal static class CapturedMoveEndpoints
{
    /// <summary>One stop is a location's recurring visit and its campaigns' visits, so it never has this many.</summary>
    private const int MaxVisits = 200;

    private sealed record SendMove(
        Guid SubmissionId, OfflineCapture? Captured, int? OneOffId, DateOnly? From, DateOnly? Day, SeenVisit[]? Visits);

    public static void MapCapturedMoveEndpoints(this RouteGroupBuilder rep) =>
        rep.MapPost("/locations/{locationId:int}/visit-moves", SaveAsync);

    private static async Task<IResult> SaveAsync(
        int locationId,
        SendMove request,
        ClaimsPrincipal user,
        CapturedMoveStore store,
        CancellationToken cancellationToken)
    {
        if (request.SubmissionId == Guid.Empty)
            return ValidationProblems.SingleField(nameof(request.SubmissionId), "Give the move an id.");
        if (request.Captured is null)
            return ValidationProblems.SingleField(
                nameof(request.Captured), "Say when the visit was moved, and with which snapshot.");
        if (request.Visits is not { Length: > 0 and <= MaxVisits } visits || visits.Any(visit => visit is null) ||
            visits.DistinctBy(visit => visit.Id).Count() != visits.Length ||
            (request.OneOffId is { } oneOffId && (visits.Length > 1 || visits[0].Id != oneOffId)))
            return ValidationProblems.SingleField(
                nameof(request.Visits), "Name each visit that was moved once. A one-off is moved by itself.");

        return await store.SaveAsync(
            locationId,
            user.FindFirstValue("sub")!,
            new CapturedMove(
                request.SubmissionId, request.Captured, request.OneOffId, request.From, request.Day, visits),
            cancellationToken) switch
        {
            { Saved: { } saved } => Results.Ok(saved),
            { Status: CapturedMoveStatus.NotInSnapshot } => ValidationProblems.SingleField(
                nameof(request.Captured), "Name a snapshot of yours that has the location."),
            { Status: CapturedMoveStatus.NotAllowed } => ValidationProblems.SingleField(
                nameof(request.Day), "Choose a day within a year from when the visit was moved."),
            _ => Results.Conflict()
        };
    }
}
