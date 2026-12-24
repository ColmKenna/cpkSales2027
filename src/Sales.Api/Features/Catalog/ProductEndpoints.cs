namespace Sales.Api.Features.Catalog;

/// <summary>
///     Product service registration and the endpoints Head Office uses to open a product and change its price.
/// </summary>
internal static class ProductEndpoints
{
    /// <summary>CategoryPath runs from the top of the tree, and is empty for a product without a category.</summary>
    private sealed record ProductDetails(
        CatalogItemSummary Item, IReadOnlyList<CategoryLink> CategoryPath, IReadOnlyList<BasePriceEntry> Prices);

    private sealed record ChangeBasePrice(decimal Price, decimal ReplacesPrice);

    public static IServiceCollection AddProductFeature(this IServiceCollection services)
    {
        services.AddScoped<ProductStore>();
        return services;
    }

    public static void MapProductEndpoints(this RouteGroupBuilder headOffice)
    {
        RouteGroupBuilder product = headOffice.MapGroup("/products/{productId:guid}");
        product.MapGet("/", FindAsync);
        product.MapPut("/base-price", ChangeBasePriceAsync);
    }

    private static async Task<IResult> FindAsync(
        Guid productId, ProductStore products, CategoryStore categories, CancellationToken cancellationToken)
    {
        if (await products.FindAsync(productId, cancellationToken) is not { } product)
            return Results.NotFound();

        IReadOnlyList<CategoryLink> path = product.CategoryId is { } categoryId
            ? await categories.FindPathAsync(categoryId, cancellationToken)
            : [];
        return Results.Ok(new ProductDetails(product.Item, path, product.Prices));
    }

    private static async Task<IResult> ChangeBasePriceAsync(
        Guid productId, ChangeBasePrice request, ProductStore products, CancellationToken cancellationToken)
    {
        if (!CatalogLimits.IsPrice(request.Price))
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                [nameof(request.Price)] =
                [
                    $"Price must be above zero, at most {CatalogLimits.MaxUnitPrice:0} and have no more than two decimal places."
                ]
            });

        ChangeBasePriceResult result = await products.ChangeBasePriceAsync(
            productId, request.Price, request.ReplacesPrice, cancellationToken);
        return result.Status switch
        {
            ChangeBasePriceStatus.NotFound => Results.NotFound(),
            ChangeBasePriceStatus.CurrentPriceChanged => Results.Conflict(),
            _ => Results.Ok(result.Item)
        };
    }
}
