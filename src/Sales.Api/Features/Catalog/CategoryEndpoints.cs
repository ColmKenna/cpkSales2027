namespace Sales.Api.Features.Catalog;

/// <summary>
///     Category service registration and the endpoints Head Office uses to browse categories and to add
///     categories and products.
/// </summary>
internal static class CategoryEndpoints
{
    private sealed record CreateCategory(string? Name, int? ParentId);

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
        categories.MapPost("/{categoryId:int}/products", CreateProductAsync);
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
