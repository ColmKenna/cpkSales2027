namespace Sales.Api.Features.Catalog;

/// <summary>
///     Category service registration and the endpoints Head Office uses to browse, add, rename and move
///     categories, to add products to them, and to move products between them.
/// </summary>
internal static class CategoryEndpoints
{
    private sealed record CreateCategory(string? Name, int? ParentId);

    private sealed record RenameCategory(string? Name);

    private sealed record MoveCategory(int? ParentId, int Subcategories, int Products);

    /// <summary>A move as the API describes it, with the status as text.</summary>
    private sealed record CategoryMoveResponse(
        IReadOnlyList<CategoryLink> Path,
        IReadOnlyList<CategoryLink> Destination,
        string Status,
        int Subcategories,
        int Products)
    {
        public static CategoryMoveResponse From(CategoryMovePreview move) =>
            new(move.Path, move.Destination, move.Status.ToString(), move.Impact.Subcategories, move.Impact.Products);
    }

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
        categories.MapGet("/{categoryId:int}/move", PreviewMoveAsync);
        categories.MapPost("/{categoryId:int}/move", MoveAsync);
        categories.MapGet("/{categoryId:int}/products", FindProductsAsync);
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

    private static async Task<IResult> PreviewMoveAsync(
        int categoryId, int? parentId, CategoryStore store, CancellationToken cancellationToken) =>
        await store.PreviewMoveAsync(categoryId, parentId, cancellationToken) is { } move
            ? Results.Ok(CategoryMoveResponse.From(move))
            : Results.NotFound();

    private static async Task<IResult> MoveAsync(
        int categoryId, MoveCategory request, CategoryStore store, CancellationToken cancellationToken)
    {
        MoveCategoryResult result = await store.MoveAsync(
            categoryId,
            request.ParentId,
            new CategoryMoveImpact(request.Subcategories, request.Products),
            cancellationToken);
        return result.Status switch
        {
            MoveCategoryStatus.NotFound => Results.NotFound(),
            MoveCategoryStatus.Refused => Results.Conflict(),
            _ => Results.Ok(CategoryMoveResponse.From(result.Move!))
        };
    }

    private static async Task<IResult> FindProductsAsync(
        int categoryId, string? search, string? after, CategoryStore store, CancellationToken cancellationToken)
    {
        if (search?.Length > CatalogLimits.MaxNameLength || after?.Length > CatalogLimits.MaxSkuLength)
            return Results.BadRequest();

        return await store.FindProductsAsync(categoryId, search, after, cancellationToken) is { } products
            ? Results.Ok(products)
            : Results.NotFound();
    }

    private static async Task<IResult> MoveProductsAsync(
        int categoryId, MoveProducts request, CategoryStore store, CancellationToken cancellationToken)
    {
        if (request.ProductIds is not { Length: > 0 and <= CategoryStore.MoveProductsLimit } productIds)
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                [nameof(request.ProductIds)] = [$"Choose from 1 to {CategoryStore.MoveProductsLimit} products."]
            });
        if (request.DestinationId == categoryId)
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                [nameof(request.DestinationId)] = ["Choose a different category."]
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
