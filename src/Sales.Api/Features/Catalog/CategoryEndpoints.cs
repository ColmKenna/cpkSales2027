using System.Diagnostics;

namespace Sales.Api.Features.Catalog;

/// <summary>
///     Category service registration and the endpoints Head Office uses to browse, add, rename, move and
///     archive categories, to add products to them, and to move products between them.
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

    private sealed record ArchiveCategory(int? DestinationId, int Subcategories, int Products);

    /// <summary>What archiving does as the API describes it, with the status as text.</summary>
    private sealed record CategoryArchiveResponse(
        IReadOnlyList<CategoryLink> Path,
        IReadOnlyList<CategoryLink> Destination,
        string Status,
        int Subcategories,
        int Products)
    {
        public static CategoryArchiveResponse From(CategoryArchivePreview archive) =>
            new(
                archive.Path,
                archive.Destination,
                archive.Status.ToString(),
                archive.Impact.Subcategories,
                archive.Impact.Products);
    }

    private sealed record MoveProducts(int DestinationId, Guid[]? ProductIds);

    /// <param name="Measure">Each when it is left out.</param>
    /// <param name="RangeId">The active range to put the product in, or null for none.</param>
    private sealed record CreateProduct(
        string Sku, string Name, decimal UnitPrice, ProductMeasureRequest? Measure = null, int? RangeId = null);

    public static IServiceCollection AddCategoryFeature(this IServiceCollection services)
    {
        services.AddScoped<CategoryStore>();
        services.AddScoped<CategoryArchiveStore>();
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
        categories.MapGet("/{categoryId:int}/archive", PreviewArchiveAsync);
        categories.MapPost("/{categoryId:int}/archive", ArchiveAsync);
        categories.MapPost("/{categoryId:int}/unarchive", UnarchiveAsync);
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
        string? name, bool? includeArchived, CategoryStore store, CancellationToken cancellationToken) =>
        NameRules.Validate(name, ProductCategory.MaxNameLength, out string text) ??
        Results.Ok(await store.SearchAsync(text, includeArchived ?? false, cancellationToken));

    private static async Task<IResult> CreateAsync(
        CreateCategory request, CategoryStore store, CancellationToken cancellationToken)
    {
        if (NameRules.Validate(request.Name, ProductCategory.MaxNameLength, out string name) is { } problem)
            return problem;

        AddCategoryResult result = await store.AddAsync(name, request.ParentId, cancellationToken);
        return ToResult(result);
    }

    private static async Task<IResult> RenameAsync(
        int categoryId, RenameCategory request, CategoryStore store, CancellationToken cancellationToken)
    {
        if (NameRules.Validate(request.Name, ProductCategory.MaxNameLength, out string name) is { } problem)
            return problem;

        RenameCategoryResult result = await store.RenameAsync(categoryId, name, cancellationToken);
        return ToResult(result);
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
        return ToResult(result);
    }

    private static async Task<IResult> PreviewArchiveAsync(
        int categoryId, int? destinationId, CategoryArchiveStore store, CancellationToken cancellationToken) =>
        await store.PreviewAsync(categoryId, destinationId, cancellationToken) is { } archive
            ? Results.Ok(CategoryArchiveResponse.From(archive))
            : Results.NotFound();

    private static async Task<IResult> ArchiveAsync(
        int categoryId, ArchiveCategory request, CategoryArchiveStore store, CancellationToken cancellationToken)
    {
        ArchiveCategoryResult result = await store.ArchiveAsync(
            categoryId,
            request.DestinationId,
            new CategoryArchiveImpact(request.Subcategories, request.Products),
            cancellationToken);
        return ToResult(result);
    }

    private static async Task<IResult> UnarchiveAsync(
        int categoryId, CategoryArchiveStore store, CancellationToken cancellationToken)
    {
        UnarchiveCategoryResult result = await store.UnarchiveAsync(categoryId, cancellationToken);
        return ToResult(result);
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
            return ValidationProblems.SingleField(
                nameof(request.ProductIds), $"Choose from 1 to {CategoryStore.MoveProductsLimit} products.");
        if (request.DestinationId == categoryId)
            return ValidationProblems.SingleField(nameof(request.DestinationId), "Choose a different category.");

        return await store.MoveProductsAsync(categoryId, request.DestinationId, productIds, cancellationToken) is { } moved
            ? Results.Ok(moved)
            : Results.NotFound();
    }

    private static async Task<IResult> CreateProductAsync(
        int categoryId,
        CreateProduct request,
        CategoryStore categories,
        CatalogStore catalog,
        CancellationToken cancellationToken) =>
        await categories.ChangeIfActiveAsync(
            categoryId,
            (_, cancellation) => CatalogEndpoints.CreateItemAsync(
                new CreateCatalogItemRequest(request.Sku, request.Name, request.UnitPrice, request.Measure),
                categoryId,
                request.RangeId,
                catalog,
                cancellation),
            cancellationToken) ?? Results.NotFound();

    internal static IResult ToResult(AddCategoryResult result) =>
        result.Status switch
        {
            AddCategoryStatus.Added => Results.Created((string?)null, result.Category),
            AddCategoryStatus.ParentNotFound => Results.NotFound(),
            AddCategoryStatus.DuplicateName => Results.Conflict(),
            _ => throw new UnreachableException($"Unexpected {nameof(AddCategoryStatus)}: {result.Status}.")
        };

    internal static IResult ToResult(RenameCategoryResult result) =>
        result.Status switch
        {
            RenameCategoryStatus.Renamed => Results.Ok(result.Category),
            RenameCategoryStatus.NotFound => Results.NotFound(),
            RenameCategoryStatus.DuplicateName => Results.Conflict(),
            _ => throw new UnreachableException($"Unexpected {nameof(RenameCategoryStatus)}: {result.Status}.")
        };

    internal static IResult ToResult(MoveCategoryResult result) =>
        result.Status switch
        {
            MoveCategoryStatus.Moved => Results.Ok(CategoryMoveResponse.From(result.Move!)),
            MoveCategoryStatus.NotFound => Results.NotFound(),
            MoveCategoryStatus.Refused => Results.Conflict(),
            _ => throw new UnreachableException($"Unexpected {nameof(MoveCategoryStatus)}: {result.Status}.")
        };

    internal static IResult ToResult(ArchiveCategoryResult result) =>
        result.Status switch
        {
            ArchiveCategoryStatus.Archived => Results.Ok(CategoryArchiveResponse.From(result.Archive!)),
            ArchiveCategoryStatus.NotFound => Results.NotFound(),
            ArchiveCategoryStatus.Refused => Results.Conflict(),
            _ => throw new UnreachableException($"Unexpected {nameof(ArchiveCategoryStatus)}: {result.Status}.")
        };

    internal static IResult ToResult(UnarchiveCategoryResult result) =>
        result.Status switch
        {
            UnarchiveCategoryStatus.Active => Results.Ok(result.Category),
            UnarchiveCategoryStatus.NotFound => Results.NotFound(),
            UnarchiveCategoryStatus.ParentArchived => Results.Conflict(),
            _ => throw new UnreachableException($"Unexpected {nameof(UnarchiveCategoryStatus)}: {result.Status}.")
        };
}
