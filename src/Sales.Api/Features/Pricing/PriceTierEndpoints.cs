using Sales.Api.Features.Catalog;

namespace Sales.Api.Features.Pricing;

/// <summary>Price Tier service registration and the endpoints Head Office uses to maintain the tiers.</summary>
internal static class PriceTierEndpoints
{
    /// <param name="PercentOff">Null for a price-list tier.</param>
    private sealed record AddTier(string? Name, decimal? PercentOff);

    private sealed record NameTier(string? Name);

    private sealed record SetPercentOff(decimal PercentOff);

    private sealed record SetTerms(IReadOnlyList<TierTermsChange?>? Products);

    private sealed record SavedTerms(int Products);

    /// <param name="Replaces">The tiers that the caller saw.</param>
    private sealed record SetCustomerTiers(IReadOnlyList<int>? TierIds, IReadOnlyList<int>? Replaces);

    public static IServiceCollection AddPriceTierFeature(this IServiceCollection services)
    {
        services.AddScoped<PriceTierStore>();
        services.AddScoped<CustomerPriceTierStore>();
        return services;
    }

    public static void MapPriceTierEndpoints(this RouteGroupBuilder headOffice)
    {
        RouteGroupBuilder tiers = headOffice.MapGroup("/price-tiers");
        tiers.MapGet("/", async (PriceTierStore store, CancellationToken cancellationToken) =>
            Results.Ok(await store.ListAsync(cancellationToken)));
        tiers.MapPost("/", AddAsync);
        tiers.MapGet("/{tierId:int}", FindAsync);
        tiers.MapPut("/{tierId:int}/name", RenameAsync);
        tiers.MapPut("/{tierId:int}/percent-off", SetPercentOffAsync);
        tiers.MapGet("/{tierId:int}/prices", PriceAsync);
        tiers.MapPut("/{tierId:int}/prices", SetTermsAsync);

        RouteGroupBuilder assigned = headOffice.MapGroup("/customers/{customerId:int}/price-tiers");
        assigned.MapGet("/", FindForCustomerAsync);
        assigned.MapPut("/", SetForCustomerAsync);
    }

    /// <summary>Answers 409 when another tier has the name.</summary>
    private static async Task<IResult> AddAsync(
        AddTier request, PriceTierStore store, CancellationToken cancellationToken)
    {
        if (NameRules.Validate(request.Name, PriceTierRules.MaxNameLength, out string name) is { } problem)
            return problem;
        if (request.PercentOff is { } percentOff && !PriceTierRules.IsDefaultPercentOff(percentOff))
            return WrongPercentOff();

        return await store.AddAsync(name, request.PercentOff, cancellationToken) is { } tier
            ? Results.Created((string?)null, tier)
            : Results.Conflict();
    }

    /// <summary>Reads a tier with the products that it has its own price for.</summary>
    /// <param name="after">The SKU to list the products after.</param>
    private static async Task<IResult> FindAsync(
        int tierId, string? after, PriceTierStore store, CancellationToken cancellationToken)
    {
        if (after?.Length > CatalogLimits.MaxSkuLength)
            return Results.BadRequest();
        return await store.FindAsync(tierId, after, cancellationToken) is { } tier
            ? Results.Ok(tier)
            : Results.NotFound();
    }

    /// <summary>Answers 409 when another tier has the name.</summary>
    private static async Task<IResult> RenameAsync(
        int tierId, NameTier request, PriceTierStore store, CancellationToken cancellationToken)
    {
        if (NameRules.Validate(request.Name, PriceTierRules.MaxNameLength, out string name) is { } problem)
            return problem;

        return Answer(await store.RenameAsync(tierId, name, cancellationToken), new NameTier(name));
    }

    /// <summary>Changes the default of a percentage tier. A price-list tier has none, which answers 400.</summary>
    private static async Task<IResult> SetPercentOffAsync(
        int tierId, SetPercentOff request, PriceTierStore store, CancellationToken cancellationToken) =>
        PriceTierRules.IsDefaultPercentOff(request.PercentOff)
            ? Answer(await store.SetPercentOffAsync(tierId, request.PercentOff, cancellationToken), request)
            : WrongPercentOff();

    /// <summary>Reads what the given products cost in a tier, whether or not it has its own price for them.</summary>
    private static async Task<IResult> PriceAsync(
        int tierId, Guid[] productId, PriceTierStore store, CancellationToken cancellationToken)
    {
        if (productId.Length > PriceTierRules.MaxProductsAtOnce)
            return Results.BadRequest();
        return await store.PriceAsync(tierId, productId, cancellationToken) is { } prices
            ? Results.Ok(prices)
            : Results.NotFound();
    }

    /// <summary>
    ///     Sets or takes away the tier's own prices for some products, all together or not at all. Answers 412 when a
    ///     product is sold by another unit now, and 409 when a price is not the one that the caller replaces.
    /// </summary>
    private static async Task<IResult> SetTermsAsync(
        int tierId, SetTerms request, PriceTierStore store, CancellationToken cancellationToken)
    {
        if (request.Products is not { Count: > 0 and <= PriceTierRules.MaxProductsAtOnce } products)
            return WrongProducts($"Send 1 to {PriceTierRules.MaxProductsAtOnce} products.");

        var changes = new List<TierTermsChange>(products.Count);
        foreach (TierTermsChange? change in products)
        {
            if (change is not { Terms: not null, Replaces: not null })
                return WrongProducts("Every product needs its terms and the ones that they replace.");
            if (change.Terms is { FixedPrice: not null, PercentOff: not null })
                return WrongProducts("Send a fixed price or a % off for a product, not both.");
            if (change.Terms.FixedPrice is { } price && !CatalogLimits.IsPrice(price))
                return WrongProducts("A fixed price must be above zero, within the limit and in whole cents.");
            if (change.Terms.PercentOff is { } percentOff && !PriceTierRules.IsPercentOff(percentOff))
                return WrongProducts("A % off must be from 0 to below 100, with at most two decimal places.");
            changes.Add(change);
        }

        if (changes.DistinctBy(change => change.ProductId).Count() < changes.Count)
            return WrongProducts("Send each product once.");

        return Answer(await store.SetTermsAsync(tierId, changes, cancellationToken), new SavedTerms(changes.Count));
    }

    private static async Task<IResult> FindForCustomerAsync(
        int customerId, CustomerPriceTierStore store, CancellationToken cancellationToken) =>
        await store.FindAsync(customerId, cancellationToken) is { } customer
            ? Results.Ok(customer)
            : Results.NotFound();

    /// <summary>
    ///     Replaces the tiers that a customer has. Answers 409 when they are not the ones that the caller replaces.
    /// </summary>
    private static async Task<IResult> SetForCustomerAsync(
        int customerId, SetCustomerTiers request, CustomerPriceTierStore store, CancellationToken cancellationToken)
    {
        if (request is not { TierIds: { } tierIds, Replaces: { } replaces })
            return WrongTiers("Send the customer's tiers and the ones that they replace.");

        return await store.SetAsync(customerId, tierIds, replaces, cancellationToken) switch
        {
            SetCustomerPriceTiersStatus.Saved => Results.Ok(new SetCustomerTiers(tierIds, replaces)),
            SetCustomerPriceTiersStatus.CustomerNotFound => Results.NotFound(),
            SetCustomerPriceTiersStatus.UnknownTier => WrongTiers("Choose tiers that exist."),
            _ => Results.Conflict()
        };
    }

    private static IResult Answer(ChangePriceTierStatus status, object saved) => status switch
    {
        ChangePriceTierStatus.Saved => Results.Ok(saved),
        ChangePriceTierStatus.NotFound => Results.NotFound(),
        ChangePriceTierStatus.WrongKind => Results.ValidationProblem(new Dictionary<string, string[]>
        {
            ["PercentOff"] = ["A price-list tier has fixed prices only."]
        }),
        ChangePriceTierStatus.UnitChanged => Results.StatusCode(StatusCodes.Status412PreconditionFailed),
        _ => Results.Conflict()
    };

    private static IResult WrongPercentOff() => Results.ValidationProblem(new Dictionary<string, string[]>
    {
        ["PercentOff"] = ["Enter a % above 0 and below 100, with at most two decimal places."]
    });

    private static IResult WrongTiers(string problem) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { ["TierIds"] = [problem] });

    private static IResult WrongProducts(string problem) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { ["Products"] = [problem] });
}
