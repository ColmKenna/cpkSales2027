using System.Security.Claims;

namespace Sales.Api.Features.Visits;

/// <summary>The endpoints that Head Office uses to close a location for good or to reopen it.</summary>
internal static class PermanentClosureEndpoints
{
    private sealed record SetClosed(bool? IsClosed);

    public static void MapPermanentClosureEndpoints(this RouteGroupBuilder headOffice)
    {
        RouteGroupBuilder closure =
            headOffice.MapGroup("/customers/{customerId:int}/locations/{locationId:int}/permanent-closure");
        closure.MapGet("/", FindAsync);
        closure.MapPut("/", SetAsync);
    }

    private static async Task<IResult> FindAsync(
        int customerId, int locationId, PermanentClosureStore store, CancellationToken cancellationToken) =>
        await store.FindAsync(customerId, locationId, cancellationToken) is { } state
            ? Results.Ok(state)
            : Results.NotFound();

    private static async Task<IResult> SetAsync(
        int customerId,
        int locationId,
        SetClosed request,
        ClaimsPrincipal user,
        PermanentClosureStore store,
        CancellationToken cancellationToken)
    {
        // Leaving it out must not reopen the location.
        if (request.IsClosed is not { } isClosed)
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                [nameof(request.IsClosed)] = ["Say whether the location is closed."]
            });

        return await store.SetAsync(
            customerId, locationId, isClosed, user.FindFirstValue("sub")!, cancellationToken) is { } state
            ? Results.Ok(state)
            : Results.NotFound();
    }
}
