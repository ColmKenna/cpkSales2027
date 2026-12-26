using System.Security.Claims;

namespace Sales.Api.Features.Visits;

/// <summary>The endpoints behind a Sales Manager's overview of visits.</summary>
internal static class TeamVisitEndpoints
{
    public static void MapTeamVisitEndpoints(this RouteGroupBuilder manager)
    {
        manager.MapGet("/visits", SummarizeAsync);
        manager.MapGet("/visits/details", ReadAsync);
    }

    private static async Task<IResult> SummarizeAsync(
        bool? byRegion,
        bool? everywhere,
        ClaimsPrincipal user,
        TeamVisitStore store,
        CancellationToken cancellationToken) =>
        Results.Ok(await store.SummarizeAsync(
            user.FindFirstValue("sub")!, byRegion == true, everywhere == true, cancellationToken));

    /// <summary>Reads what is behind one row of the overview. Without a rep and a region, that is the row for no rep.</summary>
    private static async Task<IResult> ReadAsync(
        string? repId,
        int? regionId,
        bool? everywhere,
        ClaimsPrincipal user,
        TeamVisitStore store,
        CancellationToken cancellationToken)
    {
        if (repId is not null && regionId is not null)
            return Results.BadRequest();

        return await store.ReadAsync(
            user.FindFirstValue("sub")!, repId, regionId, everywhere == true, cancellationToken) is { } details
            ? Results.Ok(details)
            : Results.NotFound();
    }
}
