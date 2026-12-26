using System.Diagnostics;

namespace Sales.Api.Features.Directory;

/// <summary>
///     Geography service registration and the endpoints Head Office uses to maintain it.
/// </summary>
internal static class GeographyEndpoints
{
    private sealed record CreatePlace(string? Name, int? RegionId, int? CountyId);

    /// <param name="Position">Null for a town whose position is not known.</param>
    private sealed record SetTownPosition(PositionInDegrees? Position);

    private sealed record SetTownArchived(bool IsArchived);

    private sealed record PositionInDegrees(double? Latitude, double? Longitude);

    public static IServiceCollection AddGeographyFeature(this IServiceCollection services)
    {
        services.AddScoped<GeographyStore>();
        return services;
    }

    public static void MapGeographyEndpoints(this RouteGroupBuilder headOffice)
    {
        RouteGroupBuilder geography = headOffice.MapGroup("/geography");
        geography.MapGet("/", ListAsync);
        geography.MapGet("/towns", FindTownsAsync);
        geography.MapGet("/towns/{townId:int}", FindTownAsync);
        geography.MapPut("/towns/{townId:int}/position", SetTownPositionAsync);
        geography.MapPut("/towns/{townId:int}/archived", SetTownArchivedAsync);
        geography.MapDelete("/towns/{townId:int}", DeleteTownAsync);
        geography.MapPost("/{level}", CreateAsync);
    }

    private static async Task<IResult> ListAsync(
        int? regionId, int? countyId, string? after, GeographyStore store, CancellationToken cancellationToken)
    {
        if (after?.Length > GeographyLevel.MaxNameLength || GeographyLevel.Under(regionId, countyId) is null)
            return Results.BadRequest();

        GeographyPage? page = await store.ListAsync(regionId, countyId, after, cancellationToken);
        return page is null ? Results.NotFound() : Results.Ok(page);
    }

    private static async Task<IResult> FindTownsAsync(
        string? startsWith, GeographyStore store, CancellationToken cancellationToken) =>
        NameRules.Validate(startsWith, GeographyLevel.MaxNameLength, out string prefix) ??
        Results.Ok(await store.FindTownsAsync(prefix, cancellationToken));

    private static async Task<IResult> FindTownAsync(
        int townId, GeographyStore store, CancellationToken cancellationToken) =>
        await store.FindTownAsync(townId, cancellationToken) is { } town ? Results.Ok(town) : Results.NotFound();

    private static async Task<IResult> SetTownPositionAsync(
        int townId, SetTownPosition request, GeographyStore store, CancellationToken cancellationToken)
    {
        GeoPosition? position = null;
        if (request.Position is { } sent)
        {
            if (sent is not { Latitude: { } latitude, Longitude: { } longitude } ||
                !PositionRules.IsPosition(latitude, longitude))
                return Results.BadRequest();
            position = new GeoPosition(latitude, longitude);
        }

        return await store.SetTownPositionAsync(townId, position, cancellationToken) is { } town
            ? Results.Ok(town)
            : Results.NotFound();
    }

    private static async Task<IResult> SetTownArchivedAsync(
        int townId, SetTownArchived request, GeographyStore store, CancellationToken cancellationToken) =>
        await store.SetTownArchivedAsync(townId, request.IsArchived, cancellationToken) is { } town
            ? Results.Ok(town)
            : Results.NotFound();

    private static async Task<IResult> DeleteTownAsync(
        int townId, GeographyStore store, CancellationToken cancellationToken)
    {
        DeleteTownResult result = await store.DeleteTownAsync(townId, cancellationToken);
        return ToResult(result);
    }

    private static async Task<IResult> CreateAsync(
        string level, CreatePlace request, GeographyStore store, CancellationToken cancellationToken)
    {
        if (NameRules.Validate(request.Name, GeographyLevel.MaxNameLength, out string name) is { } problem)
            return problem;

        if (GeographyLevel.Under(request.RegionId, request.CountyId)?.RouteSegment != level)
            return Results.BadRequest();

        AddPlaceResult result = await store.AddAsync(name, request.RegionId, request.CountyId, cancellationToken);
        return ToResult(result);
    }

    internal static IResult ToResult(DeleteTownResult result) =>
        result.Status switch
        {
            DeleteTownStatus.Deleted => Results.Ok(result.Town),
            DeleteTownStatus.NotFound => Results.NotFound(),
            DeleteTownStatus.InUse => Results.Conflict(),
            _ => throw new UnreachableException($"Unexpected {nameof(DeleteTownStatus)}: {result.Status}.")
        };

    internal static IResult ToResult(AddPlaceResult result) =>
        result.Status switch
        {
            AddPlaceStatus.Added => Results.Created((string?)null, result.Place),
            AddPlaceStatus.ParentNotFound => Results.NotFound(),
            AddPlaceStatus.DuplicateName => Results.Conflict(),
            _ => throw new UnreachableException($"Unexpected {nameof(AddPlaceStatus)}: {result.Status}.")
        };
}
