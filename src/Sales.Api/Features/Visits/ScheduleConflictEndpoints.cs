using System.Security.Claims;

namespace Sales.Api.Features.Visits;

/// <summary>The endpoint that shows a Sales Manager which offline moves of the reps were overtaken.</summary>
internal static class ScheduleConflictEndpoints
{
    private const int MaxPage = 10_000;

    public static void MapScheduleConflictEndpoints(this RouteGroupBuilder manager) =>
        manager.MapGet("/visits/conflicts", ListAsync);

    private static async Task<IResult> ListAsync(
        bool? everywhere,
        int? page,
        ClaimsPrincipal user,
        ScheduleConflictStore store,
        CancellationToken cancellationToken) =>
        page is < 1 or > MaxPage
            ? Results.BadRequest()
            : Results.Ok(await store.ListAsync(
                user.FindFirstValue("sub")!, everywhere == true, page ?? 1, cancellationToken));
}
