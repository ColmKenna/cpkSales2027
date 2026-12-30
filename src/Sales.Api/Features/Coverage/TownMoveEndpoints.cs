using System.Diagnostics;
using System.Security.Claims;
using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Coverage;

/// <summary>The endpoints Head Office uses to move a town to another county.</summary>
internal static class TownMoveEndpoints
{
    private sealed record MoveTown(int CountyId, AgreedTownMove? Agreed);

    public static void MapTownMoveEndpoints(this RouteGroupBuilder headOffice)
    {
        RouteGroupBuilder town = headOffice.MapGroup("/geography/towns/{townId:int}");
        town.MapGet("/move", PreviewAsync);
        town.MapPut("/county", MoveAsync);
    }

    private static async Task<IResult> PreviewAsync(
        int townId, int? countyId, TownMoveStore store, CancellationToken cancellationToken) =>
        await store.PreviewAsync(townId, countyId, cancellationToken) is { } form
            ? Results.Ok(form)
            : Results.NotFound();

    private static async Task<IResult> MoveAsync(
        int townId,
        MoveTown request,
        ClaimsPrincipal user,
        TownMoveStore store,
        GeographyStore geography,
        CancellationToken cancellationToken)
    {
        if (request.Agreed is not { } agreed)
            return Results.BadRequest();

        MoveTownStatus status = await store.MoveAsync(
            townId, request.CountyId, agreed, user.FindFirstValue("sub")!, cancellationToken);
        return status switch
        {
            MoveTownStatus.NotFound => Results.NotFound(),
            MoveTownStatus.NameTaken or MoveTownStatus.ImpactChanged => Results.Conflict(),
            MoveTownStatus.Moved => Results.Ok(await geography.FindTownAsync(townId, cancellationToken)),
            _ => throw new UnreachableException($"Unexpected {nameof(MoveTownStatus)}: {status}.")
        };
    }
}
