using System.Diagnostics;
using System.Security.Claims;
using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Visits;

/// <summary>
///     The endpoints Head Office uses to list the locations that miss something and to enter a missing position. The
///     other gaps are fixed through the contact, location setup and territory endpoints.
/// </summary>
internal static class LocationGapEndpoints
{
    /// <param name="IsConfirmed">Whether the caller has seen that the position is far from the location's town.</param>
    private sealed record EnterPosition(double? Latitude, double? Longitude, bool IsConfirmed);

    public static void MapLocationGapEndpoints(this RouteGroupBuilder headOffice)
    {
        headOffice.MapGet("/location-gaps/{gap}", ListAsync);
        headOffice.MapPut("/customers/{customerId:int}/locations/{locationId:int}/position", EnterPositionAsync);
    }

    private static async Task<IResult> ListAsync(
        string gap, int? after, LocationGapStore store, CancellationToken cancellationToken) =>
        Enum.TryParse(gap, ignoreCase: true, out LocationGap parsed) && Enum.IsDefined(parsed) &&
        await store.ListAsync(parsed, after, cancellationToken) is { } page
            ? Results.Ok(page)
            : Results.NotFound();

    /// <summary>Answers 409 when the location has another position by now.</summary>
    private static async Task<IResult> EnterPositionAsync(
        int customerId,
        int locationId,
        EnterPosition request,
        ClaimsPrincipal user,
        LocationPositionStore store,
        CancellationToken cancellationToken)
    {
        if (request is not { Latitude: { } latitude, Longitude: { } longitude } ||
            !PositionRules.IsPosition(latitude, longitude))
            return Results.BadRequest();

        EnterPositionResult result = await store.EnterMissingAsync(
            customerId,
            locationId,
            new GeoPosition(latitude, longitude),
            request.IsConfirmed,
            user.FindFirstValue("sub")!,
            cancellationToken);
        return result.Status switch
        {
            EnterPositionStatus.NotFound => Results.NotFound(),
            EnterPositionStatus.HasPosition => Results.Conflict(),
            EnterPositionStatus.Saved or EnterPositionStatus.Far => Results.Ok(new CapturePositionResult(result.Far)),
            _ => throw new UnreachableException($"Unexpected {nameof(EnterPositionStatus)}: {result.Status}.")
        };
    }
}
