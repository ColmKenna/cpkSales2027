using System.Security.Claims;

namespace Sales.Api.Features.Coverage;

/// <summary>
///     The endpoints a Sales Manager uses to choose the area they look after and to list the locations there that nobody
///     owns. The territory endpoints assign those.
/// </summary>
internal static class UnassignedLocationEndpoints
{
    private sealed record ChosenArea(PlaceKey[]? Places);

    public static void MapUnassignedLocationEndpoints(this RouteGroupBuilder manager)
    {
        manager.MapGet("/territories/unassigned", ListAsync);
        manager.MapGet("/area", ReadAreaAsync);
        manager.MapPut("/area", SetAreaAsync);
    }

    private static async Task<IResult> ListAsync(
        bool? everywhere,
        int? after,
        ClaimsPrincipal user,
        UnassignedLocationStore store,
        CancellationToken cancellationToken) =>
        await store.ListAsync(user.FindFirstValue("sub")!, everywhere == true, after, cancellationToken) is { } page
            ? Results.Ok(page)
            : Results.NotFound();

    private static async Task<IResult> ReadAreaAsync(
        ClaimsPrincipal user, ManagedAreaStore store, CancellationToken cancellationToken) =>
        Results.Ok(await store.ReadChoicesAsync(user.FindFirstValue("sub")!, cancellationToken));

    /// <summary>An empty list goes back to having no area, which shows every location.</summary>
    private static async Task<IResult> SetAreaAsync(
        ChosenArea request, ClaimsPrincipal user, ManagedAreaStore store, CancellationToken cancellationToken)
    {
        string managerId = user.FindFirstValue("sub")!;
        return request.Places is { } places && await store.SetAsync(managerId, places, cancellationToken)
            ? Results.Ok(await store.ReadChoicesAsync(managerId, cancellationToken))
            : Results.BadRequest();
    }
}
