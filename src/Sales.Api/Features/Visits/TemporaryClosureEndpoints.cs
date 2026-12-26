using System.Security.Claims;

namespace Sales.Api.Features.Visits;

/// <summary>The endpoints that a location's rep and Head Office use to record when it is closed for a while.</summary>
internal static class TemporaryClosureEndpoints
{
    /// <param name="Closure">Null to open the location again, or to cancel a closure that has not begun.</param>
    /// <param name="Replaces">The closure that the caller saw, or null for none.</param>
    private sealed record SetClosure(ClosedDays? Closure, ClosedDays? Replaces);

    public static void MapRepClosureEndpoints(this RouteGroupBuilder rep) =>
        rep.MapPut("/locations/{locationId:int}/closure", SetByRepAsync);

    public static void MapHeadOfficeClosureEndpoints(this RouteGroupBuilder headOffice)
    {
        RouteGroupBuilder closure =
            headOffice.MapGroup("/customers/{customerId:int}/locations/{locationId:int}/closure");
        closure.MapGet("/", FindAsync);
        closure.MapPut("/", SetByHeadOfficeAsync);
    }

    private static async Task<IResult> FindAsync(
        int customerId, int locationId, TemporaryClosureStore store, CancellationToken cancellationToken) =>
        await store.FindAsync(customerId, locationId, cancellationToken) is { } state
            ? Results.Ok(state)
            : Results.NotFound();

    private static async Task<IResult> SetByRepAsync(
        int locationId,
        SetClosure request,
        ClaimsPrincipal user,
        TemporaryClosureStore store,
        CancellationToken cancellationToken) =>
        Describe(request, await store.SetByRepAsync(
            locationId, user.FindFirstValue("sub")!, request.Closure, request.Replaces, cancellationToken));

    private static async Task<IResult> SetByHeadOfficeAsync(
        int customerId,
        int locationId,
        SetClosure request,
        ClaimsPrincipal user,
        TemporaryClosureStore store,
        CancellationToken cancellationToken) =>
        Describe(request, await store.SetByHeadOfficeAsync(
            customerId,
            locationId,
            user.FindFirstValue("sub")!,
            request.Closure,
            request.Replaces,
            cancellationToken));

    /// <summary>Answers 409 when the location has another closure than the caller saw, or is closed for good.</summary>
    private static IResult Describe(SetClosure request, SetClosureResult result) => result.Status switch
    {
        SetClosureStatus.Saved => Results.Ok(request),
        SetClosureStatus.NotFound => Results.NotFound(),
        SetClosureStatus.NotAllowed => Results.ValidationProblem(
            new Dictionary<string, string[]> { [nameof(request.Closure)] = [result.Problem!] }),
        _ => Results.Conflict()
    };
}
