using Sales.Api.Features.Catalog;

namespace Sales.Api.Features.Pricing;

/// <summary>Promotion service registration and the endpoints Head Office uses to maintain promotions.</summary>
internal static class PromotionEndpoints
{
    // Buys one product, or any products of a range. The units are the ones that the caller saw, and a range has none.
    // RewardPrice is null for a free reward.
    private sealed record AddPromotion(
        string? Name,
        Guid? TriggerProductId,
        int? TriggerRangeId,
        decimal TriggerQuantity,
        Guid RewardProductId,
        decimal RewardQuantity,
        decimal? RewardPrice,
        int? MaxRepeats,
        UnitOfMeasure TriggerUnit = UnitOfMeasure.Each,
        UnitOfMeasure RewardUnit = UnitOfMeasure.Each);

    // The units are the ones that the caller saw.
    private sealed record AddBundle(string? Name, decimal Price, AddBundleItem[]? Items);

    private sealed record AddBundleItem(Guid ProductId, decimal Quantity, UnitOfMeasure Unit = UnitOfMeasure.Each);

    // Chooses from one range, one category or the products.
    private sealed record AddMixAndMatch(
        string? Name, int Quantity, decimal Price, int? RangeId, int? CategoryId, Guid[]? ProductIds);

    private sealed record AddSpendThreshold(string? Name, decimal MinimumSpend, decimal Discount);

    private sealed record ChangedPromotion(int Id);

    public static IServiceCollection AddPromotionFeature(this IServiceCollection services) =>
        services.AddScoped<PromotionStore>();

    public static void MapPromotionEndpoints(this RouteGroupBuilder headOffice)
    {
        RouteGroupBuilder promotions = headOffice.MapGroup("/promotions");
        promotions.MapGet("/", async (PromotionStore store, CancellationToken cancellationToken) =>
            Results.Ok(await store.ListAsync(cancellationToken)));
        promotions.MapPost("/", AddAsync);
        promotions.MapPost("/bundles", AddBundleAsync);
        promotions.MapPost("/mix-and-match", AddMixAndMatchAsync);
        promotions.MapPost("/spend-thresholds", AddSpendThresholdAsync);
        promotions.MapPost("/{promotionId:int}/end", EndAsync);
    }

    /// <summary>
    ///     Answers 409 when a running promotion has the name, 404 when a product or the range is gone, and 412 when a
    ///     product is sold by another unit now.
    /// </summary>
    private static async Task<IResult> AddAsync(
        AddPromotion request, PromotionStore store, CancellationToken cancellationToken)
    {
        if (NameRules.Validate(request.Name, PromotionRules.MaxNameLength, out string name) is { } problem)
            return problem;
        if (request.TriggerProductId is null == request.TriggerRangeId is null)
            return Problem(nameof(request.TriggerProductId), "Choose either one product or one range to buy.");
        if (request.TriggerRangeId is not null && request.TriggerUnit != UnitOfMeasure.Each)
            return Problem(nameof(request.TriggerUnit), "A range counts products that are sold as Each.");
        if (!Quantities.IsBreak(request.TriggerQuantity, request.TriggerUnit == UnitOfMeasure.Each))
            return Problem(nameof(request.TriggerQuantity), "Enter how much to buy, above zero.");
        if (request.RewardPrice is { } price && !CatalogLimits.IsPrice(price))
            return Problem(nameof(request.RewardPrice), "Enter a price above zero, with at most two decimal places.");
        if (request.MaxRepeats is { } repeats && !PromotionRules.IsRepeatLimit(repeats))
            return Problem(nameof(request.MaxRepeats), $"Enter a limit from 1 to {PromotionRules.MaxRepeats}.");

        AddPromotionResult result = await store.AddAsync(
            new NewPromotion(
                name,
                request.TriggerProductId,
                request.TriggerRangeId,
                request.TriggerQuantity,
                request.TriggerUnit,
                request.RewardProductId,
                request.RewardQuantity,
                request.RewardUnit,
                request.RewardPrice ?? 0m,
                request.MaxRepeats),
            cancellationToken);
        return result.Status switch
        {
            AddPromotionStatus.Added => Results.Created((string?)null, new ChangedPromotion(result.Id!.Value)),
            AddPromotionStatus.NotFound => Results.NotFound(),
            AddPromotionStatus.UnitChanged => Results.StatusCode(StatusCodes.Status412PreconditionFailed),
            AddPromotionStatus.QuantityNotAllowed => Problem(
                nameof(request.RewardQuantity), "Enter a quantity that fits the product's minimum and step."),
            AddPromotionStatus.PriceNotLower => Problem(
                nameof(request.RewardPrice), "Enter less than the product's base price."),
            _ => Results.Conflict()
        };
    }

    /// <summary>
    ///     Answers 409 when a running promotion has the name, 404 when a product is gone, and 412 when a product is sold by
    ///     another unit now.
    /// </summary>
    private static async Task<IResult> AddBundleAsync(
        AddBundle request, PromotionStore store, CancellationToken cancellationToken)
    {
        if (NameRules.Validate(request.Name, PromotionRules.MaxNameLength, out string name) is { } problem)
            return problem;
        if (request.Items is not
                { Length: >= PromotionRules.MinBundleProducts and <= PromotionRules.MaxBundleProducts } items ||
            items.Any(item => item is null) || items.DistinctBy(item => item.ProductId).Count() != items.Length)
            return Problem(nameof(request.Items),
                $"Send {PromotionRules.MinBundleProducts} to {PromotionRules.MaxBundleProducts} different products.");
        if (!CatalogLimits.IsPrice(request.Price))
            return Problem(nameof(request.Price), "Enter a price above zero, with at most two decimal places.");

        AddPromotionResult result = await store.AddBundleAsync(
            name,
            request.Price,
            [.. items.Select(item => new NewBundleItem(item.ProductId, item.Quantity, item.Unit))],
            cancellationToken);
        return result.Status switch
        {
            AddPromotionStatus.Added => Results.Created((string?)null, new ChangedPromotion(result.Id!.Value)),
            AddPromotionStatus.NotFound => Results.NotFound(),
            AddPromotionStatus.UnitChanged => Results.StatusCode(StatusCodes.Status412PreconditionFailed),
            AddPromotionStatus.QuantityNotAllowed => Problem(
                nameof(request.Items), "Enter quantities that fit each product's minimum and step."),
            AddPromotionStatus.PriceNotLower => Problem(
                nameof(request.Price), "Enter less than the products cost together at their base prices."),
            _ => Results.Conflict()
        };
    }

    /// <summary>
    ///     Answers 409 when a running promotion has the name, 404 when the range, the category or a product is gone, and 412
    ///     when a product is not sold as Each.
    /// </summary>
    private static async Task<IResult> AddMixAndMatchAsync(
        AddMixAndMatch request, PromotionStore store, CancellationToken cancellationToken)
    {
        if (NameRules.Validate(request.Name, PromotionRules.MaxNameLength, out string name) is { } problem)
            return problem;
        Guid[] productIds = request.ProductIds ?? [];
        if (new[] { request.RangeId is not null, request.CategoryId is not null, productIds.Length > 0 }.Count(given => given) != 1)
            return Problem(nameof(request.ProductIds), "Choose either one range, one category or some products.");
        if (productIds.Length > 0 &&
            (productIds.Length is < PromotionRules.MinMixProducts or > PromotionRules.MaxMixProducts ||
             productIds.Distinct().Count() != productIds.Length))
            return Problem(nameof(request.ProductIds),
                $"Send {PromotionRules.MinMixProducts} to {PromotionRules.MaxMixProducts} different products.");
        if (!PromotionRules.IsMixQuantity(request.Quantity))
            return Problem(nameof(request.Quantity),
                $"Enter how many to buy, from {PromotionRules.MinMixQuantity} to {PromotionRules.MaxMixQuantity}.");
        if (!CatalogLimits.IsPrice(request.Price))
            return Problem(nameof(request.Price), "Enter a price above zero, with at most two decimal places.");

        AddPromotionResult result = await store.AddMixAndMatchAsync(
            new NewMixAndMatch(name, request.Quantity, request.Price, request.RangeId, request.CategoryId, productIds),
            cancellationToken);
        return result.Status switch
        {
            AddPromotionStatus.Added => Results.Created((string?)null, new ChangedPromotion(result.Id!.Value)),
            AddPromotionStatus.NotFound => Results.NotFound(),
            AddPromotionStatus.UnitChanged => Results.StatusCode(StatusCodes.Status412PreconditionFailed),
            AddPromotionStatus.PriceNotLower => Problem(
                nameof(request.Price), "Enter less than that many of the dearest product cost at its base price."),
            _ => Results.Conflict()
        };
    }

    /// <summary>Answers 409 when a running promotion has the name.</summary>
    private static async Task<IResult> AddSpendThresholdAsync(
        AddSpendThreshold request, PromotionStore store, CancellationToken cancellationToken)
    {
        if (NameRules.Validate(request.Name, PromotionRules.MaxNameLength, out string name) is { } problem)
            return problem;
        if (!CatalogLimits.IsPrice(request.MinimumSpend))
            return Problem(
                nameof(request.MinimumSpend), "Enter an amount above zero, with at most two decimal places.");
        if (!CatalogLimits.IsPrice(request.Discount) || request.Discount >= request.MinimumSpend)
            return Problem(nameof(request.Discount),
                "Enter an amount above zero and below what the order must come to, with at most two decimal places.");

        AddPromotionResult result = await store.AddSpendThresholdAsync(
            name, request.MinimumSpend, request.Discount, cancellationToken);
        return result.Status == AddPromotionStatus.Added
            ? Results.Created((string?)null, new ChangedPromotion(result.Id!.Value))
            : Results.Conflict();
    }

    private static async Task<IResult> EndAsync(
        int promotionId, PromotionStore store, CancellationToken cancellationToken) =>
        await store.EndAsync(promotionId, cancellationToken)
            ? Results.Ok(new ChangedPromotion(promotionId))
            : Results.NotFound();

    private static IResult Problem(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });
}
