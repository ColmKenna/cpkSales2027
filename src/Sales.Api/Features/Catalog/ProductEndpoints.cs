namespace Sales.Api.Features.Catalog;

/// <summary>
///     Product service registration and the endpoints Head Office uses to open a product, change or schedule its
///     price, choose how it is sold, and choose its restriction group, brands, supplier, profile and attributes.
/// </summary>
internal static class ProductEndpoints
{
    /// <summary>
    ///     CategoryPath runs from the top of the tree, and is empty for a product without a category.
    ///     RestrictionGroups are the ones to choose from: every active group, and the product's own. Choices are the
    ///     same for each list that a classification uses.
    /// </summary>
    private sealed record ProductDetails(
        CatalogItemSummary Item,
        IReadOnlyList<CategoryLink> CategoryPath,
        IReadOnlyList<BasePriceEntry> Prices,
        IReadOnlyList<ScheduledPrice> ScheduledPrices,
        int? RestrictionGroupId,
        IReadOnlyList<RestrictionGroupSummary> RestrictionGroups,
        ProductClassification Classification,
        ClassificationChoices Choices);

    private sealed record ClassificationChoices(
        IReadOnlyList<ProductListItem> Profiles,
        IReadOnlyList<ProductListItem> Attributes,
        IReadOnlyList<ProductListItem> Brands,
        IReadOnlyList<ProductListItem> Suppliers);

    /// <summary>A classification as Head Office enters it. A list that is left out is empty.</summary>
    private sealed record SetClassification(
        int? ProfileId, int[]? AttributeIds, int? PrimaryBrandId, int[]? AlternativeBrandIds, int? SupplierId);

    private sealed record ChangeBasePrice(decimal Price, decimal ReplacesPrice);

    private sealed record CancelledPrice(DateOnly StartsOn);

    private sealed record SetRestrictionGroup(int? RestrictionGroupId);

    public static IServiceCollection AddProductFeature(this IServiceCollection services)
    {
        services.AddScoped<ProductStore>();
        services.AddScoped<ProductClassificationStore>();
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
        product.MapPut("/classification", SetClassificationAsync);
    }

    private static async Task<IResult> FindAsync(
        Guid productId,
        ProductStore products,
        CategoryStore categories,
        RestrictionGroupStore restrictionGroups,
        ProductClassificationStore classifications,
        ProductListStore lists,
        CancellationToken cancellationToken)
    {
        if (await products.FindAsync(productId, cancellationToken) is not { } product ||
            await classifications.FindAsync(productId, cancellationToken) is not { } classification)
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
            [.. groups.Where(group => !group.IsArchived || group.Id == product.RestrictionGroupId)],
            classification,
            new ClassificationChoices(
                await ChoicesAsync(ProductListKind.Profiles, [classification.ProfileId]),
                await ChoicesAsync(ProductListKind.Attributes, [.. classification.AttributeIds]),
                await ChoicesAsync(
                    ProductListKind.Brands, [classification.PrimaryBrandId, .. classification.AlternativeBrandIds]),
                await ChoicesAsync(ProductListKind.Suppliers, [classification.SupplierId]))));

        async Task<IReadOnlyList<ProductListItem>> ChoicesAsync(ProductListKind kind, int?[] own) =>
        [
            .. (await lists.ListAsync(kind, cancellationToken))
                .Where(entry => !entry.IsArchived || own.Contains(entry.Id))
        ];
    }

    private static async Task<IResult> SetClassificationAsync(
        Guid productId,
        SetClassification request,
        ProductClassificationStore classifications,
        CancellationToken cancellationToken)
    {
        var classification = new ProductClassification(
            request.ProfileId,
            [.. (request.AttributeIds ?? []).Distinct()],
            request.PrimaryBrandId,
            [.. (request.AlternativeBrandIds ?? []).Distinct()],
            request.SupplierId);
        if (BrandRules.FindProblem(classification.PrimaryBrandId, classification.AlternativeBrandIds) is { } problem)
            return Problem(nameof(request.AlternativeBrandIds), problem);

        return await classifications.SetAsync(productId, classification, cancellationToken) switch
        {
            SetClassificationStatus.ProductNotFound => Results.NotFound(),
            SetClassificationStatus.EntryNotAvailable => Results.Conflict(),
            _ => Results.Ok(classification)
        };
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
