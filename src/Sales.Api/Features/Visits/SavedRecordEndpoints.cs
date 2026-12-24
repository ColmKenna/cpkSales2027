using System.Security.Claims;

namespace Sales.Api.Features.Visits;

/// <summary>The endpoints a rep uses to look at a saved call or a submitted order. The caller is always the rep.</summary>
internal static class SavedRecordEndpoints
{
    public static void MapSavedRecordEndpoints(this RouteGroupBuilder rep)
    {
        RouteGroupBuilder location = rep.MapGroup("/locations/{locationId:int}");
        location.MapGet("/calls/{callId:int}", ReadCallAsync);
        location.MapGet("/orders/{orderId:int}/details", ReadOrderAsync);
    }

    private static async Task<IResult> ReadCallAsync(
        int locationId,
        int callId,
        ClaimsPrincipal user,
        SavedRecordStore store,
        CancellationToken cancellationToken) =>
        await store.ReadCallAsync(locationId, user.FindFirstValue("sub")!, callId, cancellationToken) is { } call
            ? Results.Ok(call)
            : Results.NotFound();

    private static async Task<IResult> ReadOrderAsync(
        int locationId,
        int orderId,
        ClaimsPrincipal user,
        SavedRecordStore store,
        CancellationToken cancellationToken) =>
        await store.ReadOrderAsync(locationId, user.FindFirstValue("sub")!, orderId, cancellationToken) is { } order
            ? Results.Ok(order)
            : Results.NotFound();
}
