using System.Diagnostics;
namespace Sales.Api.Features.Catalog;

/// <summary>
///     Restriction group service registration and the endpoints Head Office uses to maintain the list.
/// </summary>
internal static class RestrictionGroupEndpoints
{
    private sealed record CreateRestrictionGroup(string? Name);

    private sealed record SetArchived(bool IsArchived);

    public static IServiceCollection AddRestrictionGroupFeature(this IServiceCollection services)
    {
        services.AddScoped<RestrictionGroupStore>();
        return services;
    }

    public static void MapRestrictionGroupEndpoints(this RouteGroupBuilder headOffice)
    {
        RouteGroupBuilder groups = headOffice.MapGroup("/restriction-groups");
        groups.MapGet("/", ListAsync);
        groups.MapPost("/", CreateAsync);
        groups.MapPut("/{groupId:int}/archived", SetArchivedAsync);
        groups.MapDelete("/{groupId:int}", DeleteAsync);
    }

    private static async Task<IResult> ListAsync(RestrictionGroupStore store, CancellationToken cancellationToken) =>
        Results.Ok(await store.ListAsync(cancellationToken));

    private static async Task<IResult> CreateAsync(
        CreateRestrictionGroup request, RestrictionGroupStore store, CancellationToken cancellationToken)
    {
        if (NameRules.Validate(request.Name, CatalogLimits.MaxRestrictionGroupNameLength, out string name) is { } problem)
            return problem;

        return await store.AddAsync(name, cancellationToken) is { } group
            ? Results.Created((string?)null, group)
            : Results.Conflict();
    }

    private static async Task<IResult> SetArchivedAsync(
        int groupId, SetArchived request, RestrictionGroupStore store, CancellationToken cancellationToken) =>
        await store.SetArchivedAsync(groupId, request.IsArchived, cancellationToken) is { } group
            ? Results.Ok(group)
            : Results.NotFound();

    private static async Task<IResult> DeleteAsync(
        int groupId, RestrictionGroupStore store, CancellationToken cancellationToken)
    {
        DeleteRestrictionGroupResult result = await store.DeleteAsync(groupId, cancellationToken);
        return result.Status switch
        {
            DeleteRestrictionGroupStatus.NotFound => Results.NotFound(),
            DeleteRestrictionGroupStatus.InUse => Results.Conflict(),
            DeleteRestrictionGroupStatus.Deleted => Results.Ok(result.Group),
            _ => throw new UnreachableException($"Unexpected {nameof(DeleteRestrictionGroupStatus)}: {result.Status}.")
        };
    }
}
