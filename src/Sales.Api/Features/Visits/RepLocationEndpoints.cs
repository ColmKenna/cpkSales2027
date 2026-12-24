using System.Security.Claims;

namespace Sales.Api.Features.Visits;

/// <summary>The endpoints a rep uses to find their locations and open one. The caller is always the rep.</summary>
internal static class RepLocationEndpoints
{
    public static void MapRepLocationEndpoints(this RouteGroupBuilder rep)
    {
        RouteGroupBuilder locations = rep.MapGroup("/locations");
        locations.MapGet("/", SearchAsync);
        locations.MapGet("/{locationId:int}", FindAsync);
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
}
