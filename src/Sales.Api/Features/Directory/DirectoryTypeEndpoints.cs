using System.Diagnostics;
namespace Sales.Api.Features.Directory;

/// <summary>
///     Service registration for the Location Type and Contact Type lists, and the endpoints Head Office uses to
///     maintain them.
/// </summary>
internal static class DirectoryTypeEndpoints
{
    private sealed record AddType(string? Name);

    private sealed record SetArchived(bool IsArchived);

    public static IServiceCollection AddDirectoryTypeFeature(this IServiceCollection services)
    {
        services.AddScoped<DirectoryTypeStore>();
        return services;
    }

    public static void MapDirectoryTypeEndpoints(this RouteGroupBuilder headOffice)
    {
        MapList("/location-types", DirectoryTypeKind.Locations);
        MapList("/contact-types", DirectoryTypeKind.Contacts);

        void MapList(string path, DirectoryTypeKind kind)
        {
            RouteGroupBuilder list = headOffice.MapGroup(path);
            list.MapGet("/", async (DirectoryTypeStore store, CancellationToken cancellationToken) =>
                Results.Ok(await store.ListAsync(kind, cancellationToken)));
            list.MapPost("/", (AddType request, DirectoryTypeStore store, CancellationToken cancellationToken) =>
                AddAsync(kind, request, store, cancellationToken));
            list.MapPut("/{typeId:int}/archived", async (
                    int typeId, SetArchived request, DirectoryTypeStore store, CancellationToken cancellationToken) =>
                await store.SetArchivedAsync(kind, typeId, request.IsArchived, cancellationToken) is { } type
                    ? Results.Ok(type)
                    : Results.NotFound());
            list.MapDelete("/{typeId:int}", (
                    int typeId, DirectoryTypeStore store, CancellationToken cancellationToken) =>
                DeleteAsync(kind, typeId, store, cancellationToken));
        }
    }

    private static async Task<IResult> AddAsync(
        DirectoryTypeKind kind, AddType request, DirectoryTypeStore store, CancellationToken cancellationToken)
    {
        if (NameRules.Validate(request.Name, CustomerDirectory.MaxNameLength, out string name) is { } problem)
            return problem;

        return await store.AddAsync(kind, name, cancellationToken) is { } type
            ? Results.Created((string?)null, type)
            : Results.Conflict();
    }

    /// <summary>Answers 409 when a location or contact has the type.</summary>
    private static async Task<IResult> DeleteAsync(
        DirectoryTypeKind kind, int typeId, DirectoryTypeStore store, CancellationToken cancellationToken)
    {
        DeleteTypeResult result = await store.DeleteAsync(kind, typeId, cancellationToken);
        return result.Status switch
        {
            DeleteTypeStatus.NotFound => Results.NotFound(),
            DeleteTypeStatus.InUse => Results.Conflict(),
            DeleteTypeStatus.Deleted => Results.Ok(result.Type),
            _ => throw new UnreachableException($"Unexpected {nameof(DeleteTypeStatus)}: {result.Status}.")
        };
    }
}
