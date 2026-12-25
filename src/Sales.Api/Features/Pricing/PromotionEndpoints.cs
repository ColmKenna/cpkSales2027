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

    private sealed record ChangedPromotion(int Id);

    public static IServiceCollection AddPromotionFeature(this IServiceCollection services) =>
        services.AddScoped<PromotionStore>();

    public static void MapPromotionEndpoints(this RouteGroupBuilder headOffice)
    {
        RouteGroupBuilder promotions = headOffice.MapGroup("/promotions");
        promotions.MapGet("/", async (PromotionStore store, CancellationToken cancellationToken) =>
            Results.Ok(await store.ListAsync(cancellationToken)));
        promotions.MapPost("/", AddAsync);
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
            AddPromotionStatus.RewardQuantityNotAllowed => Problem(
                nameof(request.RewardQuantity), "Enter a quantity that fits the product's minimum and step."),
            AddPromotionStatus.RewardPriceNotLower => Problem(
                nameof(request.RewardPrice), "Enter less than the product's base price."),
            _ => Results.Conflict()
        };
    }

    private static async Task<IResult> EndAsync(
        int promotionId, PromotionStore store, CancellationToken cancellationToken) =>
        await store.EndAsync(promotionId, cancellationToken)
            ? Results.Ok(new ChangedPromotion(promotionId))
            : Results.NotFound();

    private static IResult Problem(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });
}
