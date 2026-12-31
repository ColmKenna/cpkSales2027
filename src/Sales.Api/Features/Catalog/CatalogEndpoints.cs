using Sales.Api.Auth;

namespace Sales.Api.Features.Catalog;

/// <summary>
///     Catalog feature service registrations and minimal API endpoints.
/// </summary>
public static class CatalogEndpoints
{
    public const int DefaultPageLimit = CatalogStore.DefaultPageLimit;
    public const int MaxPageLimit = CatalogStore.MaxPageLimit;
    public const string NextCursorHeaderName = CursorPaginationQueryValidator.NextCursorHeaderName;

    public static IServiceCollection AddCatalogFeature(this IServiceCollection services)
    {
        services.AddScoped<CatalogStore>();
        services.AddScoped<ICatalogItemLookup>(sp => sp.GetRequiredService<CatalogStore>());
        return services;
    }

    public static IEndpointRouteBuilder MapCatalogEndpoints(this IEndpointRouteBuilder endpoints)
    {
        RouteGroupBuilder group = endpoints
            .MapGroup("/api/v1/catalog")
            .WithTags("Catalog");

        group.MapGet("/items", ListCatalogItemsAsync).AllowAnonymous();
        group.MapGet("/items/{id:guid}", GetCatalogItemByIdAsync).AllowAnonymous();
        group.MapPost("/items", CreateCatalogItemAsync)
            .RequireAuthorization(SalesAuthPolicies.AdminApiScopePolicy);

        return endpoints;
    }

    private static async Task<IResult> ListCatalogItemsAsync(
        HttpContext httpContext,
        string? limit,
        string? cursor,
        CatalogStore store,
        CancellationToken cancellationToken)
    {
        Dictionary<string, string[]>? validationErrors = CursorPaginationQueryValidator.Validate(
            limit,
            cursor,
            DefaultPageLimit,
            MaxPageLimit,
            static value => CatalogStore.TryParseCursor(value, out _),
            out int effectiveLimit);

        if (validationErrors is not null)
            return Results.ValidationProblem(validationErrors);

        CatalogPage page = await store.ListAsync(effectiveLimit, cursor, cancellationToken);

        if (page.NextCursor is not null)
            httpContext.Response.Headers[NextCursorHeaderName] = page.NextCursor;

        return Results.Ok(page.Items);
    }

    private static async Task<IResult> GetCatalogItemByIdAsync(
        Guid id,
        CatalogStore store,
        CancellationToken cancellationToken)
    {
        PublicCatalogItem? item = await store.FindByIdAsync(id, cancellationToken);
        return item is null ? Results.NotFound() : Results.Ok(item);
    }

    private static Task<IResult> CreateCatalogItemAsync(
        CreateCatalogItemRequest request,
        CatalogStore store,
        CancellationToken cancellationToken) =>
        CreateItemAsync(request, categoryId: null, rangeId: null, store, cancellationToken);

    /// <summary>Adds an item, in an existing category and an active range when they are given.</summary>
    internal static async Task<IResult> CreateItemAsync(
        CreateCatalogItemRequest request,
        int? categoryId,
        int? rangeId,
        CatalogStore store,
        CancellationToken cancellationToken)
    {
        Dictionary<string, string[]> errors = ValidateCreateRequest(request);
        ProductMeasure? measure = request.Measure is null ? ProductMeasure.Each : request.Measure.Read(errors);
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);

        CatalogCreateResult result = await store.TryAddAsync(
            request.Sku,
            request.Name,
            request.UnitPrice,
            categoryId,
            measure,
            rangeId,
            cancellationToken);
        if (result.IsRangeNotActive)
            return ValidationProblems.SingleField("RangeId", "Choose an active range, or none.");
        if (result.IsDuplicateSku)
            return Results.Problem(
                title: "Duplicate SKU.",
                detail: $"A catalog item with SKU '{result.ConflictingSku}' already exists.",
                statusCode: StatusCodes.Status409Conflict);

        return Results.Created($"/api/v1/catalog/items/{result.Item!.Id}", result.Item);
    }

    private static Dictionary<string, string[]> ValidateCreateRequest(CreateCatalogItemRequest request)
    {
        Dictionary<string, string[]> errors = [];
        string sku = request.Sku?.Trim() ?? string.Empty;
        string name = request.Name?.Trim() ?? string.Empty;

        if (sku.Length is 0 or > CatalogLimits.MaxSkuLength)
            errors[nameof(request.Sku)] = [$"SKU must be between 1 and {CatalogLimits.MaxSkuLength} characters."];

        if (name.Length is 0 or > CatalogLimits.MaxNameLength)
            errors[nameof(request.Name)] = [$"Name must be between 1 and {CatalogLimits.MaxNameLength} characters."];

        if (request.UnitPrice <= 0m)
            errors[nameof(request.UnitPrice)] = ["Unit price must be greater than zero."];
        else if (!CatalogLimits.IsPrice(request.UnitPrice))
            errors[nameof(request.UnitPrice)] =
                [$"Unit price must be at most {CatalogLimits.MaxUnitPrice:0} and have no more than two decimal places."];

        return errors;
    }
}
