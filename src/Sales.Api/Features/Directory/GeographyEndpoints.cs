using System.Diagnostics;

namespace Sales.Api.Features.Directory;

/// <summary>
///     Geography service registration and the endpoints Head Office uses to maintain it.
/// </summary>
internal static class GeographyEndpoints
{
    private sealed record CreatePlace(string? Name, int? RegionId, int? CountyId);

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

    internal static IResult ToResult(AddPlaceResult result) =>
        result.Status switch
        {
            AddPlaceStatus.Added => Results.Created((string?)null, result.Place),
            AddPlaceStatus.ParentNotFound => Results.NotFound(),
            AddPlaceStatus.DuplicateName => Results.Conflict(),
            _ => throw new UnreachableException($"Unexpected {nameof(AddPlaceStatus)}: {result.Status}.")
        };
}
