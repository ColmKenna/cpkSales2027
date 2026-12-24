namespace Sales.Api.Features.Catalog;

/// <summary>
///     Category service registration and the endpoints Head Office uses to browse, add and rename
///     categories, to add products to them, and to move products between them.
/// </summary>
internal static class CategoryEndpoints
{
    private sealed record CreateCategory(string? Name, int? ParentId);

    private sealed record RenameCategory(string? Name);

    private sealed record MoveProducts(int DestinationId, Guid[]? ProductIds);

    public static IServiceCollection AddCategoryFeature(this IServiceCollection services)
    {
        services.AddScoped<CategoryStore>();
        return services;
    }

    public static void MapCategoryEndpoints(this RouteGroupBuilder headOffice)
    {
        RouteGroupBuilder categories = headOffice.MapGroup("/categories");
        categories.MapGet("/", FindTopAsync);
        categories.MapGet("/{categoryId:int}", FindAsync);
        categories.MapGet("/search", SearchAsync);
        categories.MapPost("/", CreateAsync);
        categories.MapPut("/{categoryId:int}/name", RenameAsync);
        categories.MapPost("/{categoryId:int}/products", CreateProductAsync);
        categories.MapPost("/{categoryId:int}/products/move", MoveProductsAsync);
    }

    private static async Task<IResult> FindTopAsync(CategoryStore store, CancellationToken cancellationToken) =>
        Results.Ok(await store.FindAsync(null, null, cancellationToken));

    private static async Task<IResult> FindAsync(
        int categoryId, string? after, CategoryStore store, CancellationToken cancellationToken)
    {
        if (after?.Length > CatalogLimits.MaxSkuLength)
            return Results.BadRequest();

        return await store.FindAsync(categoryId, after, cancellationToken) is { } category
            ? Results.Ok(category)
            : Results.NotFound();
    }

    private static async Task<IResult> SearchAsync(
        string? name, CategoryStore store, CancellationToken cancellationToken) =>
        NameRules.Validate(name, ProductCategory.MaxNameLength, out string text) ??
        Results.Ok(await store.SearchAsync(text, cancellationToken));

    private static async Task<IResult> CreateAsync(
        CreateCategory request, CategoryStore store, CancellationToken cancellationToken)
    {
        if (NameRules.Validate(request.Name, ProductCategory.MaxNameLength, out string name) is { } problem)
            return problem;

        AddCategoryResult result = await store.AddAsync(name, request.ParentId, cancellationToken);
        return result.Status switch
        {
            AddCategoryStatus.ParentNotFound => Results.NotFound(),
            AddCategoryStatus.DuplicateName => Results.Conflict(),
            _ => Results.Created((string?)null, result.Category)
        };
    }

    private static async Task<IResult> RenameAsync(
        int categoryId, RenameCategory request, CategoryStore store, CancellationToken cancellationToken)
    {
        if (NameRules.Validate(request.Name, ProductCategory.MaxNameLength, out string name) is { } problem)
            return problem;

        RenameCategoryResult result = await store.RenameAsync(categoryId, name, cancellationToken);
        return result.Status switch
        {
            RenameCategoryStatus.NotFound => Results.NotFound(),
            RenameCategoryStatus.DuplicateName => Results.Conflict(),
            _ => Results.Ok(result.Category)
        };
    }

    private static async Task<IResult> MoveProductsAsync(
        int categoryId, MoveProducts request, CategoryStore store, CancellationToken cancellationToken)
    {
        if (request.ProductIds is not { Length: > 0 and <= CursorPagination.MaxPageLimit } productIds)
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                [nameof(request.ProductIds)] = [$"Choose from 1 to {CursorPagination.MaxPageLimit} products."]
            });

        return await store.MoveProductsAsync(categoryId, request.DestinationId, productIds, cancellationToken) is { } moved
            ? Results.Ok(moved)
            : Results.NotFound();
    }

    private static async Task<IResult> CreateProductAsync(
        int categoryId,
        CreateCatalogItemRequest request,
        CategoryStore categories,
        CatalogStore catalog,
        CancellationToken cancellationToken) =>
        await categories.ExistsAsync(categoryId, cancellationToken)
            ? await CatalogEndpoints.CreateItemAsync(request, categoryId, catalog, cancellationToken)
            : Results.NotFound();
}
