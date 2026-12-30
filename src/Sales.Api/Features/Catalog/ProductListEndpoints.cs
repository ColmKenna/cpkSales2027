using System.Diagnostics;

namespace Sales.Api.Features.Catalog;

/// <summary>
///     Service registration for the brand, supplier, profile and attribute lists, and the endpoints Head Office uses
///     to maintain them.
/// </summary>
internal static class ProductListEndpoints
{
    private sealed record AddEntry(string? Name);

    private sealed record SetArchived(bool IsArchived);

    public static IServiceCollection AddProductListFeature(this IServiceCollection services)
    {
        services.AddScoped<ProductListStore>();
        return services;
    }

    public static void MapProductListEndpoints(this RouteGroupBuilder headOffice)
    {
        MapList("brands", ProductListKind.Brands);
        MapList("suppliers", ProductListKind.Suppliers);
        MapList("profiles", ProductListKind.Profiles);
        MapList("attributes", ProductListKind.Attributes);

        void MapList(string path, ProductListKind kind)
        {
            RouteGroupBuilder list = headOffice.MapGroup($"/product-lists/{path}");
            list.MapGet("/", async (ProductListStore store, CancellationToken cancellationToken) =>
                Results.Ok(await store.SummarizeAsync(kind, cancellationToken)));
            list.MapPost("/", (AddEntry request, ProductListStore store, CancellationToken cancellationToken) =>
                AddAsync(kind, request, store, cancellationToken));
            list.MapPut("/{entryId:int}/archived", async (
                    int entryId, SetArchived request, ProductListStore store, CancellationToken cancellationToken) =>
                await store.SetArchivedAsync(kind, entryId, request.IsArchived, cancellationToken) is { } entry
                    ? Results.Ok(entry)
                    : Results.NotFound());
            list.MapDelete("/{entryId:int}", (
                    int entryId, ProductListStore store, CancellationToken cancellationToken) =>
                DeleteAsync(kind, entryId, store, cancellationToken));
        }
    }

    private static async Task<IResult> AddAsync(
        ProductListKind kind, AddEntry request, ProductListStore store, CancellationToken cancellationToken)
    {
        if (NameRules.Validate(request.Name, CatalogLimits.MaxListEntryNameLength, out string name) is { } problem)
            return problem;

        return await store.AddAsync(kind, name, cancellationToken) is { } entry
            ? Results.Created((string?)null, entry)
            : Results.Conflict();
    }

    private static async Task<IResult> DeleteAsync(
        ProductListKind kind, int entryId, ProductListStore store, CancellationToken cancellationToken)
    {
        DeleteListEntryResult result = await store.DeleteAsync(kind, entryId, cancellationToken);
        return result.Status switch
        {
            DeleteListEntryStatus.NotFound => Results.NotFound(),
            DeleteListEntryStatus.InUse => Results.Conflict(),
            DeleteListEntryStatus.Deleted => Results.Ok(result.Entry),
            _ => throw new UnreachableException($"Unexpected {nameof(DeleteListEntryStatus)}: {result.Status}.")
        };
    }
}
