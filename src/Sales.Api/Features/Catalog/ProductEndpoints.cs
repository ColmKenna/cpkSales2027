namespace Sales.Api.Features.Catalog;

/// <summary>
///     Product service registration and the endpoints Head Office uses to open a product, change or schedule its
///     price, choose how it is sold and choose its restriction group.
/// </summary>
internal static class ProductEndpoints
{
    /// <summary>
    ///     CategoryPath runs from the top of the tree, and is empty for a product without a category.
    ///     RestrictionGroups are the ones to choose from: every active group, and the product's own.
    /// </summary>
    private sealed record ProductDetails(
        CatalogItemSummary Item,
        IReadOnlyList<CategoryLink> CategoryPath,
        IReadOnlyList<BasePriceEntry> Prices,
        IReadOnlyList<ScheduledPrice> ScheduledPrices,
        int? RestrictionGroupId,
        IReadOnlyList<RestrictionGroupSummary> RestrictionGroups);

    private sealed record ChangeBasePrice(decimal Price, decimal ReplacesPrice);

    private sealed record CancelledPrice(DateOnly StartsOn);

    private sealed record SetRestrictionGroup(int? RestrictionGroupId);

    public static IServiceCollection AddProductFeature(this IServiceCollection services)
    {
        services.AddScoped<ProductStore>();
        services.AddHostedService<ScheduledPriceService>();
        return services;
    }

    public static void MapProductEndpoints(this RouteGroupBuilder headOffice)
    {
        RouteGroupBuilder product = headOffice.MapGroup("/products/{productId:guid}");
        product.MapGet("/", FindAsync);
        product.MapPut("/base-price", ChangeBasePriceAsync);
        product.MapPost("/scheduled-prices", SchedulePriceAsync);
        product.MapDelete("/scheduled-prices/{startsOn}", CancelScheduledPriceAsync);
        product.MapPut("/measure", SetMeasureAsync);
        product.MapPut("/restriction-group", SetRestrictionGroupAsync);
    }

    private static async Task<IResult> FindAsync(
        Guid productId,
        ProductStore products,
        CategoryStore categories,
        RestrictionGroupStore restrictionGroups,
        CancellationToken cancellationToken)
    {
        if (await products.FindAsync(productId, cancellationToken) is not { } product)
            return Results.NotFound();

        IReadOnlyList<CategoryLink> path = product.CategoryId is { } categoryId
            ? await categories.FindPathAsync(categoryId, cancellationToken)
            : [];
        IReadOnlyList<RestrictionGroupSummary> groups = await restrictionGroups.ListAsync(cancellationToken);
        return Results.Ok(new ProductDetails(
            product.Item,
            path,
            product.Prices,
            product.ScheduledPrices,
            product.RestrictionGroupId,
            [.. groups.Where(group => !group.IsArchived || group.Id == product.RestrictionGroupId)]));
    }

    private static async Task<IResult> SetMeasureAsync(
        Guid productId, ProductMeasureRequest request, ProductStore products, CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        if (request.Read(errors) is not { } measure)
            return Results.ValidationProblem(errors);

        return await products.SetMeasureAsync(productId, measure, cancellationToken) is { } item
            ? Results.Ok(item)
            : Results.NotFound();
    }

    private static async Task<IResult> SetRestrictionGroupAsync(
        Guid productId, SetRestrictionGroup request, ProductStore products, CancellationToken cancellationToken) =>
        await products.SetRestrictionGroupAsync(productId, request.RestrictionGroupId, cancellationToken) switch
        {
            SetRestrictionGroupStatus.ProductNotFound => Results.NotFound(),
            SetRestrictionGroupStatus.GroupNotAvailable => Results.Conflict(),
            _ => Results.Ok(request)
        };

    private static async Task<IResult> ChangeBasePriceAsync(
        Guid productId, ChangeBasePrice request, ProductStore products, CancellationToken cancellationToken)
    {
        if (CheckPrice(request.Price) is { } invalid)
            return invalid;

        ChangeBasePriceResult result = await products.ChangeBasePriceAsync(
            productId, request.Price, request.ReplacesPrice, cancellationToken);
        return result.Status switch
        {
            ChangeBasePriceStatus.NotFound => Results.NotFound(),
            ChangeBasePriceStatus.CurrentPriceChanged => Results.Conflict(),
            _ => Results.Ok(result.Item)
        };
    }

    private static async Task<IResult> SchedulePriceAsync(
        Guid productId, ScheduledPrice request, ProductStore products, CancellationToken cancellationToken)
    {
        if (CheckPrice(request.Price) is { } invalid)
            return invalid;

        return await products.SchedulePriceAsync(
                productId, request.Price, request.StartsOn, cancellationToken) switch
            {
                SchedulePriceStatus.NotFound => Results.NotFound(),
                SchedulePriceStatus.NotInFuture => Problem(
                    nameof(request.StartsOn), "A scheduled price must start on a day after today, in Ireland."),
                SchedulePriceStatus.DuplicateDate => Results.Conflict(),
                _ => Results.Ok(request)
            };
    }

    private static async Task<IResult> CancelScheduledPriceAsync(
        Guid productId, DateOnly startsOn, ProductStore products, CancellationToken cancellationToken) =>
        await products.CancelScheduledPriceAsync(productId, startsOn, cancellationToken)
            ? Results.Ok(new CancelledPrice(startsOn))
            : Results.NotFound();

    private static IResult? CheckPrice(decimal price) =>
        CatalogLimits.IsPrice(price)
            ? null
            : Problem(
                "Price",
                $"Price must be above zero, at most {CatalogLimits.MaxUnitPrice:0} and have no more than two decimal places.");

    private static IResult Problem(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });
}
