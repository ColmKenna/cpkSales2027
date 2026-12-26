using System.Security.Claims;

namespace Sales.Api.Features.Visits;

/// <summary>The endpoint that tells a Sales Manager which of their reps cover for another team.</summary>
internal static class TeamCoverEndpoints
{
    public static void MapTeamCoverEndpoints(this RouteGroupBuilder manager) =>
        manager.MapGet("/team-covers", ReadAsync);

    private static async Task<IResult> ReadAsync(
        ClaimsPrincipal user, TeamCoverStore store, CancellationToken cancellationToken) =>
        Results.Ok(await store.ReadAsync(user.FindFirstValue("sub")!, cancellationToken));
}
