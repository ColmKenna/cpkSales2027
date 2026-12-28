using Sales.Api.Features.Catalog;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Pricing;

/// <summary>Promotion service registration and the endpoints Head Office uses to maintain promotions.</summary>
internal static class PromotionEndpoints
{
    // Who a promotion is for and on which days. Without it, or with nothing in it, that is every customer from now on.
    private sealed record Reach(DateOnly? StartsOn, DateOnly? EndsOn, int[]? PriceTierIds, int[]? CustomerIds);

    // Every request to add a promotion can send SeenOverlaps: the ids of the promotions that the caller knows beat it.
    // Unless it is null, another promotion that beats the new one is answered instead of adding it.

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
        UnitOfMeasure RewardUnit = UnitOfMeasure.Each,
        Reach? Reach = null,
        int[]? SeenOverlaps = null);

    // The units are the ones that the caller saw.
    private sealed record AddBundle(string? Name, decimal Price, AddBundleItem[]? Items, Reach? Reach, int[]? SeenOverlaps);

    private sealed record AddBundleItem(Guid ProductId, decimal Quantity, UnitOfMeasure Unit = UnitOfMeasure.Each);

    // Chooses from one range, one category or the products.
    private sealed record AddMixAndMatch(
        string? Name,
        int Quantity,
        decimal Price,
        int? RangeId,
        int? CategoryId,
        Guid[]? ProductIds,
        Reach? Reach,
        int[]? SeenOverlaps);

    private sealed record AddSpendThreshold(
        string? Name, decimal MinimumSpend, decimal Discount, Reach? Reach, int[]? SeenOverlaps);

    private sealed record ChangedPromotion(int Id);

    // Has the id of the promotion that was added, or else the promotions that beat it.
    private sealed record AddedPromotion(int? Id, IReadOnlyList<PromotionOverlap> Overlaps);

    public static IServiceCollection AddPromotionFeature(this IServiceCollection services) =>
        services.AddScoped<PromotionStore>();

    public static void MapPromotionEndpoints(this RouteGroupBuilder headOffice)
    {
        RouteGroupBuilder promotions = headOffice.MapGroup("/promotions");
        promotions.MapGet("/", ListAsync);
        promotions.MapGet("/audience-choices", ReadChoicesAsync);
        promotions.MapPost("/", AddAsync);
        promotions.MapPost("/bundles", AddBundleAsync);
        promotions.MapPost("/mix-and-match", AddMixAndMatchAsync);
        promotions.MapPost("/spend-thresholds", AddSpendThresholdAsync);
        promotions.MapPost("/{promotionId:int}/end", EndAsync);
    }

    /// <param name="after">The ended promotion to continue after. The other lists have one page.</param>
    private static async Task<IResult> ListAsync(
        PromotionStore store,
        CancellationToken cancellationToken,
        PromotionStatus status = PromotionStatus.Live,
        int? after = null) =>
        Enum.IsDefined(status)
            ? Results.Ok(await store.ListAsync(status, after, cancellationToken))
            : Results.BadRequest();

    private static async Task<IResult> ReadChoicesAsync(
        string? find, int[] customerIds, PromotionStore store, CancellationToken cancellationToken) =>
        find?.Length > CustomerDirectory.MaxNameLength || customerIds.Length > PromotionRules.MaxCustomers
            ? Results.BadRequest()
            : Results.Ok(await store.ReadChoicesAsync(find, customerIds, cancellationToken));

    /// <summary>
    ///     Answers 409 when a live or scheduled promotion has the name, 404 when a product or the range is gone, and
    ///     412 when a product is sold by another unit now.
    /// </summary>
    private static async Task<IResult> AddAsync(
        AddPromotion request, PromotionStore store, TimeProvider timeProvider, CancellationToken cancellationToken)
    {
        if (NameRules.Validate(request.Name, PromotionRules.MaxNameLength, out string name) is { } problem)
            return problem;
        if (ReadReach(request.Reach, timeProvider, out NewReach reach) is { } reachProblem)
            return reachProblem;
        if (request.TriggerProductId is null == request.TriggerRangeId is null)
            return ValidationProblems.SingleField(
                nameof(request.TriggerProductId), "Choose either one product or one range to buy.");
        if (request.TriggerRangeId is not null && request.TriggerUnit != UnitOfMeasure.Each)
            return ValidationProblems.SingleField(nameof(request.TriggerUnit), "A range counts products that are sold as Each.");
        if (!Quantities.IsBreak(request.TriggerQuantity, request.TriggerUnit == UnitOfMeasure.Each))
            return ValidationProblems.SingleField(nameof(request.TriggerQuantity), "Enter how much to buy, above zero.");
        if (request.RewardPrice is { } price && !CatalogLimits.IsPrice(price))
            return ValidationProblems.SingleField(
                nameof(request.RewardPrice), "Enter a price above zero, with at most two decimal places.");
        if (request.MaxRepeats is { } repeats && !PromotionRules.IsRepeatLimit(repeats))
            return ValidationProblems.SingleField(
                nameof(request.MaxRepeats), $"Enter a limit from 1 to {PromotionRules.MaxRepeats}.");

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
            reach,
            request.SeenOverlaps,
            cancellationToken);
        return result.Status switch
        {
            AddPromotionStatus.QuantityNotAllowed => ValidationProblems.SingleField(
                nameof(request.RewardQuantity), "Enter a quantity that fits the product's minimum and step."),
            AddPromotionStatus.PriceNotLower => ValidationProblems.SingleField(
                nameof(request.RewardPrice), "Enter less than the product's base price."),
            _ => Answer(result)
        };
    }

    /// <summary>
    ///     Answers 409 when a live or scheduled promotion has the name, 404 when a product is gone, and 412 when a
    ///     product is sold by another unit now.
    /// </summary>
    private static async Task<IResult> AddBundleAsync(
        AddBundle request, PromotionStore store, TimeProvider timeProvider, CancellationToken cancellationToken)
    {
        if (NameRules.Validate(request.Name, PromotionRules.MaxNameLength, out string name) is { } problem)
            return problem;
        if (ReadReach(request.Reach, timeProvider, out NewReach reach) is { } reachProblem)
            return reachProblem;
        if (request.Items is not
                { Length: >= PromotionRules.MinBundleProducts and <= PromotionRules.MaxBundleProducts } items ||
            items.Any(item => item is null) || items.DistinctBy(item => item.ProductId).Count() != items.Length)
            return ValidationProblems.SingleField(nameof(request.Items),
                $"Send {PromotionRules.MinBundleProducts} to {PromotionRules.MaxBundleProducts} different products.");
        if (!CatalogLimits.IsPrice(request.Price))
            return ValidationProblems.SingleField(
                nameof(request.Price), "Enter a price above zero, with at most two decimal places.");

        AddPromotionResult result = await store.AddBundleAsync(
            name,
            request.Price,
            [.. items.Select(item => new NewBundleItem(item.ProductId, item.Quantity, item.Unit))],
            reach,
            request.SeenOverlaps,
            cancellationToken);
        return result.Status switch
        {
            AddPromotionStatus.QuantityNotAllowed => ValidationProblems.SingleField(
                nameof(request.Items), "Enter quantities that fit each product's minimum and step."),
            AddPromotionStatus.PriceNotLower => ValidationProblems.SingleField(
                nameof(request.Price), "Enter less than the products cost together at their base prices."),
            _ => Answer(result)
        };
    }

    /// <summary>
    ///     Answers 409 when a live or scheduled promotion has the name, 404 when the range, the category or a product
    ///     is gone, and 412 when a product is not sold as Each.
    /// </summary>
    private static async Task<IResult> AddMixAndMatchAsync(
        AddMixAndMatch request, PromotionStore store, TimeProvider timeProvider, CancellationToken cancellationToken)
    {
        if (NameRules.Validate(request.Name, PromotionRules.MaxNameLength, out string name) is { } problem)
            return problem;
        if (ReadReach(request.Reach, timeProvider, out NewReach reach) is { } reachProblem)
            return reachProblem;
        Guid[] productIds = request.ProductIds ?? [];
        if (new[] { request.RangeId is not null, request.CategoryId is not null, productIds.Length > 0 }.Count(given => given) != 1)
            return ValidationProblems.SingleField(
                nameof(request.ProductIds), "Choose either one range, one category or some products.");
        if (productIds.Length > 0 &&
            (productIds.Length is < PromotionRules.MinMixProducts or > PromotionRules.MaxMixProducts ||
             productIds.Distinct().Count() != productIds.Length))
            return ValidationProblems.SingleField(nameof(request.ProductIds),
                $"Send {PromotionRules.MinMixProducts} to {PromotionRules.MaxMixProducts} different products.");
        if (!PromotionRules.IsMixQuantity(request.Quantity))
            return ValidationProblems.SingleField(nameof(request.Quantity),
                $"Enter how many to buy, from {PromotionRules.MinMixQuantity} to {PromotionRules.MaxMixQuantity}.");
        if (!CatalogLimits.IsPrice(request.Price))
            return ValidationProblems.SingleField(
                nameof(request.Price), "Enter a price above zero, with at most two decimal places.");

        AddPromotionResult result = await store.AddMixAndMatchAsync(
            new NewMixAndMatch(name, request.Quantity, request.Price, request.RangeId, request.CategoryId, productIds),
            reach,
            request.SeenOverlaps,
            cancellationToken);
        return result.Status switch
        {
            AddPromotionStatus.PriceNotLower => ValidationProblems.SingleField(
                nameof(request.Price), "Enter less than that many of the dearest product cost at its base price."),
            _ => Answer(result)
        };
    }

    /// <summary>Answers 409 when a live or scheduled promotion has the name.</summary>
    private static async Task<IResult> AddSpendThresholdAsync(
        AddSpendThreshold request, PromotionStore store, TimeProvider timeProvider, CancellationToken cancellationToken)
    {
        if (NameRules.Validate(request.Name, PromotionRules.MaxNameLength, out string name) is { } problem)
            return problem;
        if (ReadReach(request.Reach, timeProvider, out NewReach reach) is { } reachProblem)
            return reachProblem;
        if (!CatalogLimits.IsPrice(request.MinimumSpend))
            return ValidationProblems.SingleField(
                nameof(request.MinimumSpend), "Enter an amount above zero, with at most two decimal places.");
        if (!CatalogLimits.IsPrice(request.Discount) || request.Discount >= request.MinimumSpend)
            return ValidationProblems.SingleField(nameof(request.Discount),
                "Enter an amount above zero and below what the order must come to, with at most two decimal places.");

        AddPromotionResult result = await store.AddSpendThresholdAsync(
            name, request.MinimumSpend, request.Discount, reach, request.SeenOverlaps, cancellationToken);
        return Answer(result);
    }

    /// <summary>
    ///     Answers for the results that mean the same for every kind of promotion. It is 201 for one that was added, and
    ///     200 with the promotions that beat it when the caller has to see those first.
    /// </summary>
    private static IResult Answer(AddPromotionResult result) => result.Status switch
    {
        AddPromotionStatus.Added => Results.Created((string?)null, new AddedPromotion(result.Id, [])),
        AddPromotionStatus.Beaten => Results.Ok(new AddedPromotion(null, result.Overlaps!)),
        AddPromotionStatus.NotFound => Results.NotFound(),
        AddPromotionStatus.UnitChanged => Results.StatusCode(StatusCodes.Status412PreconditionFailed),
        AddPromotionStatus.DuplicateName => Results.Conflict(),
        _ => throw new NotSupportedException($"{result.Status} needs an answer of its own.")
    };

    /// <summary>Returns the problem with who a promotion is for or with its days, or null.</summary>
    private static IResult? ReadReach(Reach? request, TimeProvider timeProvider, out NewReach reach)
    {
        reach = request is null
            ? NewReach.Everyone
            : new NewReach(request.StartsOn, request.EndsOn, request.PriceTierIds ?? [], request.CustomerIds ?? []);
        if (reach is { PriceTierIds.Count: > 0, CustomerIds.Count: > 0 })
            return ValidationProblems.SingleField(nameof(request.PriceTierIds), "Choose either price tiers or customers.");
        if (reach.PriceTierIds.Distinct().Count() != reach.PriceTierIds.Count)
            return ValidationProblems.SingleField(nameof(request.PriceTierIds), "Send each price tier once.");
        if (reach.CustomerIds.Count > PromotionRules.MaxCustomers ||
            reach.CustomerIds.Distinct().Count() != reach.CustomerIds.Count)
            return ValidationProblems.SingleField(
                nameof(request.CustomerIds), $"Send up to {PromotionRules.MaxCustomers} different customers.");

        DateOnly today = new BusinessCalendar(timeProvider).Today;
        if (PromotionRules.FindStartProblem(reach.StartsOn, today) is { } startProblem)
            return ValidationProblems.SingleField(nameof(request.StartsOn), startProblem);
        return PromotionRules.FindEndProblem(reach.StartsOn, reach.EndsOn, today) is { } endProblem
            ? ValidationProblems.SingleField(nameof(request.EndsOn), endProblem)
            : null;
    }

    private static async Task<IResult> EndAsync(
        int promotionId, PromotionStore store, CancellationToken cancellationToken) =>
        await store.EndAsync(promotionId, cancellationToken)
            ? Results.Ok(new ChangedPromotion(promotionId))
            : Results.NotFound();
}
