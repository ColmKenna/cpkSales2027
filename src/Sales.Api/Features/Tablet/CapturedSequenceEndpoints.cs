using System.Security.Claims;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Tablet;

/// <summary>The endpoint that a tablet sends the sequence of today's visits to. The caller is always the rep.</summary>
internal static class CapturedSequenceEndpoints
{
    /// <summary>Far more than anybody can visit in a day.</summary>
    private const int MaxStops = 500;

    private sealed record SendSequence(OfflineCapture? Captured, DateOnly? Day, VisitStop[]? Stops);

    public static void MapCapturedSequenceEndpoints(this RouteGroupBuilder rep) =>
        rep.MapPost("/home/sequence", SaveAsync);

    private static async Task<IResult> SaveAsync(
        SendSequence request,
        ClaimsPrincipal user,
        CapturedSequenceStore store,
        CancellationToken cancellationToken)
    {
        if (request.Captured is null)
            return ValidationProblems.SingleField(
                nameof(request.Captured), "Say when the sequence was chosen, and with which snapshot.");
        if (request.Day is not { } day)
            return ValidationProblems.SingleField(nameof(request.Day), "Say which day the sequence is for.");
        if (request.Stops is not { Length: > 0 and <= MaxStops } stops || stops.Distinct().Count() != stops.Length)
            return ValidationProblems.SingleField(
                nameof(request.Stops), $"Name each stop of the day once, and no more than {MaxStops}.");

        return await store.SaveAsync(
            user.FindFirstValue("sub")!, new CapturedSequence(request.Captured, day, stops), cancellationToken) is { } saved
            ? Results.Ok(saved)
            : ValidationProblems.SingleField(nameof(request.Captured), "Name a snapshot of yours.");
    }
}
