using System.Diagnostics;
using Sales.Api.Features.Pricing;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Catalog;

/// <summary>
///     Product service registration and the endpoints Head Office uses to find and open products, change or schedule
///     a price, set quantity breaks, mark a product as discontinuing, in run-out or temporarily unavailable,
///     retire it, link it to its replacements, and choose how it is sold and its restriction group, brands, supplier, profile and attributes.
/// </summary>
internal static class ProductEndpoints
{
    /// <summary>
    ///     CategoryPath runs from the top of the tree, and is empty for a product without a category.
    ///     RestrictionGroups are the ones to choose from: every active group, and the product's own. Choices are the
    ///     same for each list that a classification uses. Ranges are all the active ones, with or without the product.
    /// </summary>
    private sealed record ProductDetails(
        CatalogItemSummary Item,
        ProductAvailability Availability,
        ProductAvailability MarkedAs,
        RunOutDetails? RunOut,
        ExpectedBackDetails? ExpectedBack,
        IReadOnlyList<CategoryLink> CategoryPath,
        IReadOnlyList<BasePriceEntry> Prices,
        IReadOnlyList<ScheduledPrice> ScheduledPrices,
        IReadOnlyList<QuantityBreakEntry> QuantityBreaks,
        int? RestrictionGroupId,
        IReadOnlyList<RestrictionGroupSummary> RestrictionGroups,
        ProductClassification Classification,
        ClassificationChoices Choices,
        IReadOnlyList<ProductRangeChoice> Ranges,
        ProductReplacements Replacements)
    {
        public bool IsWatched { get; init; }
        public string? WatchedNote { get; init; }
    }

    private sealed record ClassificationChoices(
        IReadOnlyList<ProductListItem> Profiles,
        IReadOnlyList<ProductListItem> Attributes,
        IReadOnlyList<ProductListItem> Brands,
        IReadOnlyList<ProductListItem> Suppliers);

    /// <summary>The products found, and what to narrow the search by. Archived brands and suppliers are in it too.</summary>
    private sealed record FoundProducts(ProductMatches Products, SearchChoices Choices);

    private sealed record SearchChoices(
        IReadOnlyList<ProductListItem> Brands,
        IReadOnlyList<ProductListItem> Suppliers,
        IReadOnlyList<CategoryMatch> Categories);

    /// <summary>A classification as Head Office enters it. A list that is left out is empty.</summary>
    private sealed record SetClassification(
        int? ProfileId, int[]? AttributeIds, int? PrimaryBrandId, int[]? AlternativeBrandIds, int? SupplierId);

    private sealed record ChangeBasePrice(decimal Price, decimal ReplacesPrice);

    private sealed record RetiredProduct(Guid Id);

    private sealed record ReplacementLink(Guid ProductId, Guid ReplacementId);

    private sealed record CancelledPrice(DateOnly StartsOn);

    /// <summary>Unit is the one that the caller saw. The quantity is in it, and the price is for one of it.</summary>
    private sealed record AddQuantityBreak(decimal FromQuantity, decimal Price, UnitOfMeasure Unit);

    private sealed record RemovedQuantityBreak(decimal FromQuantity, UnitOfMeasure Unit);

    private sealed record SetRestrictionGroup(int? RestrictionGroupId);

    private sealed record SetWatched(bool IsWatched, string? Note = null);

    private sealed record WatchedProduct(bool IsWatched, string? Note);

    /// <summary>
    ///     RunOutQuantity is what there is left to sell, and Unit is what it is in, as the caller saw the product. They
    ///     are for RunOut only. ExpectedBack is for TemporarilyUnavailable only, and null when nobody knows the day.
    ///     BringBack is whether the caller saw that the product is retired. Without it, a retired one answers 409.
    /// </summary>
    private sealed record MarkProduct(
        ProductAvailability? MarkedAs,
        decimal? RunOutQuantity = null,
        UnitOfMeasure Unit = UnitOfMeasure.Each,
        DateOnly? ExpectedBack = null,
        bool BringBack = false);

    public static IServiceCollection AddProductFeature(this IServiceCollection services)
    {
        services.AddScoped<ProductStore>();
        services.AddScoped<ProductSearchStore>();
        services.AddScoped<ProductRetirementStore>();
        services.AddScoped<ProductReplacementStore>();
        services.AddScoped<ProductClassificationStore>();
        services.AddScoped<QuantityBreakStore>();
        services.AddHostedService<ScheduledPriceService>();
        return services;
    }

    public static void MapProductEndpoints(this RouteGroupBuilder headOffice)
    {
        headOffice.MapGet("/products", SearchAsync);
        headOffice.MapGet("/products/summaries", FindSummariesAsync);
        RouteGroupBuilder product = headOffice.MapGroup("/products/{productId:guid}");
        product.MapGet("/", FindAsync);
        product.MapPut("/base-price", ChangeBasePriceAsync);
        product.MapPost("/scheduled-prices", SchedulePriceAsync);
        product.MapDelete("/scheduled-prices/{startsOn}", CancelScheduledPriceAsync);
        product.MapPost("/quantity-breaks", AddQuantityBreakAsync);
        product.MapDelete("/quantity-breaks/{fromQuantity:decimal}", RemoveQuantityBreakAsync);
        product.MapPut("/measure", SetMeasureAsync);
        product.MapPut("/availability", MarkAsync);
        product.MapGet("/retirement", PreviewRetirementAsync);
        product.MapPost("/retirement", RetireAsync);
        product.MapPut("/replacements/{replacementId:guid}", LinkReplacementAsync);
        product.MapDelete("/replacements/{replacementId:guid}", UnlinkReplacementAsync);
        product.MapPut("/restriction-group", SetRestrictionGroupAsync);
        product.MapPut("/watched", SetWatchedAsync);
        product.MapPut("/classification", SetClassificationAsync);
    }

    private static async Task<IResult> SearchAsync(
        [AsParameters] ProductSearch search,
        string? after,
        int? limit,
        ProductSearchStore products,
        CategoryStore categories,
        ProductListStore lists,
        CancellationToken cancellationToken)
    {
        if (search.Text?.Length > CatalogLimits.MaxNameLength || after?.Length > CatalogLimits.MaxSkuLength ||
            limit is < 1 or > CatalogLimits.MaxRangeSelection)
            return Results.BadRequest();

        CategoryHierarchy tree = await categories.LoadHierarchyAsync(cancellationToken);
        return Results.Ok(new FoundProducts(
            await products.SearchAsync(
                search, after, tree, limit ?? ProductSearchStore.PageLimit, cancellationToken),
            new SearchChoices(
                await lists.ListAsync(ProductListKind.Brands, cancellationToken),
                await lists.ListAsync(ProductListKind.Suppliers, cancellationToken),
                [
                    .. tree.InTreeOrder()
                        .Where(node => !node.IsArchived || search.IncludeUnavailable || node.Id == search.CategoryId)
                        .Select(node => new CategoryMatch(
                            node.Id, [.. tree.PathTo(node).Select(step => step.Name)], node.IsArchived))
                ])));
    }

    /// <summary>Reads the products that a page lists, all at once. Answers 404 when one of them does not exist.</summary>
    private static async Task<IResult> FindSummariesAsync(
        Guid[] productId, ProductStore products, CancellationToken cancellationToken)
    {
        if (productId.Length is < 1 or > PromotionRules.MaxMixProducts)
            return Results.BadRequest();
        return await products.FindSummariesAsync(productId, cancellationToken) is { } found
            ? Results.Ok(found)
            : Results.NotFound();
    }

    private static async Task<IResult> FindAsync(
        Guid productId,
        ProductStore products,
        CategoryStore categories,
        RestrictionGroupStore restrictionGroups,
        ProductClassificationStore classifications,
        ProductListStore lists,
        ProductRangeStore ranges,
        ProductReplacementStore replacements,
        QuantityBreakStore quantityBreaks,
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
            product.Availability,
            product.MarkedAs,
            product.RunOut,
            product.ExpectedBack,
            path,
            product.Prices,
            product.ScheduledPrices,
            await quantityBreaks.ListAsync(productId, cancellationToken),
            product.RestrictionGroupId,
            [.. groups.Where(group => !group.IsArchived || group.Id == product.RestrictionGroupId)],
            classification,
            new ClassificationChoices(
                await ChoicesAsync(ProductListKind.Profiles, [classification.ProfileId]),
                await ChoicesAsync(ProductListKind.Attributes, [.. classification.AttributeIds]),
                await ChoicesAsync(
                    ProductListKind.Brands, [classification.PrimaryBrandId, .. classification.AlternativeBrandIds]),
                await ChoicesAsync(ProductListKind.Suppliers, [classification.SupplierId])),
            await ranges.ListForProductAsync(productId, cancellationToken),
            await replacements.FindAsync(productId, cancellationToken))
        {
            IsWatched = product.IsWatched,
            WatchedNote = product.WatchedNote
        });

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
            return ValidationProblems.SingleField(nameof(request.AlternativeBrandIds), problem);

        return ToResult(await classifications.SetAsync(productId, classification, cancellationToken), classification);
    }

    private static async Task<IResult> SetMeasureAsync(
        Guid productId, ProductMeasureRequest request, ProductStore products, CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        if (request.Read(errors) is not { } measure)
            return Results.ValidationProblem(errors);

        SetMeasureResult result = await products.SetMeasureAsync(productId, measure, cancellationToken);
        return ToResult(result);
    }

    private static async Task<IResult> MarkAsync(
        Guid productId,
        MarkProduct request,
        ProductStore products,
        BusinessCalendar calendar,
        CancellationToken cancellationToken)
    {
        if (request.MarkedAs == ProductAvailability.RunOut)
        {
            if (request.RunOutQuantity is not { } quantity ||
                !Quantities.IsRunOut(quantity, isWhole: request.Unit == UnitOfMeasure.Each))
                return ValidationProblems.SingleField(
                    nameof(request.RunOutQuantity), "Enter what is left to sell, above zero.");

            return ToResult(
                await products.SetRunOutAsync(
                    productId, quantity, request.Unit, request.BringBack, cancellationToken),
                request);
        }

        // Unavailable is not a choice here: it follows from the product's ranges and what is left of it, or from
        // retiring the product, which shows the impact first.
        if (request.MarkedAs is not { } markedAs ||
            markedAs is not (ProductAvailability.Active or ProductAvailability.Discontinuing or
                ProductAvailability.TemporarilyUnavailable))
            return ValidationProblems.SingleField(
                nameof(request.MarkedAs),
                "A product can be marked as Active, Discontinuing, RunOut or TemporarilyUnavailable.");

        // Reps and customers read the day without its year, so it must be the next one with that name.
        DateOnly? expectedBack = markedAs == ProductAvailability.TemporarilyUnavailable ? request.ExpectedBack : null;
        if (expectedBack <= calendar.Today || expectedBack >= calendar.Today.AddYears(1))
            return ValidationProblems.SingleField(
                nameof(request.ExpectedBack), "Expected Back must be after today, in Ireland, and less than a year away.");

        return ToResult(
            await products.MarkAsync(productId, markedAs, expectedBack, request.BringBack, cancellationToken), request);
    }

    /// <summary>Answers 409 when the product is retired already.</summary>
    private static async Task<IResult> PreviewRetirementAsync(
        Guid productId, ProductRetirementStore store, CancellationToken cancellationToken)
    {
        PreviewRetirementResult result = await store.PreviewAsync(productId, cancellationToken);
        return ToResult(result);
    }

    /// <summary>Answers 409 when the product is retired already.</summary>
    private static async Task<IResult> RetireAsync(
        Guid productId, ProductRetirementStore store, CancellationToken cancellationToken) =>
        ToResult(await store.RetireAsync(productId, cancellationToken), productId);

    /// <summary>Answers 409 when the product replaces the other one already.</summary>
    private static async Task<IResult> LinkReplacementAsync(
        Guid productId, Guid replacementId, ProductReplacementStore store, CancellationToken cancellationToken) =>
        ToResult(await store.LinkAsync(productId, replacementId, cancellationToken), productId, replacementId);

    private static async Task<IResult> UnlinkReplacementAsync(
        Guid productId, Guid replacementId, ProductReplacementStore store, CancellationToken cancellationToken) =>
        await store.UnlinkAsync(productId, replacementId, cancellationToken)
            ? Results.Ok(new ReplacementLink(productId, replacementId))
            : Results.NotFound();

    private static async Task<IResult> SetRestrictionGroupAsync(
        Guid productId, SetRestrictionGroup request, ProductStore products, CancellationToken cancellationToken) =>
        ToResult(
            await products.SetRestrictionGroupAsync(productId, request.RestrictionGroupId, cancellationToken), request);

    private static async Task<IResult> SetWatchedAsync(
        Guid productId, SetWatched request, ProductStore products, CancellationToken cancellationToken)
    {
        string? note = request.IsWatched && !string.IsNullOrWhiteSpace(request.Note) ? request.Note.Trim() : null;
        if (note?.Length > CatalogLimits.MaxWatchedNoteLength)
            return ValidationProblems.SingleField(
                nameof(request.Note), $"Enter a note of up to {CatalogLimits.MaxWatchedNoteLength} characters.");

        return await products.SetWatchedAsync(productId, request.IsWatched, note, cancellationToken)
            ? Results.Ok(new WatchedProduct(request.IsWatched, note))
            : Results.NotFound();
    }

    private static async Task<IResult> ChangeBasePriceAsync(
        Guid productId, ChangeBasePrice request, ProductStore products, CancellationToken cancellationToken)
    {
        if (CheckPrice(request.Price) is { } invalid)
            return invalid;

        ChangeBasePriceResult result = await products.ChangeBasePriceAsync(
            productId, request.Price, request.ReplacesPrice, cancellationToken);
        return ToResult(result);
    }

    private static async Task<IResult> SchedulePriceAsync(
        Guid productId, ScheduledPrice request, ProductStore products, CancellationToken cancellationToken)
    {
        if (CheckPrice(request.Price) is { } invalid)
            return invalid;

        return ToResult(
            await products.SchedulePriceAsync(productId, request.Price, request.StartsOn, cancellationToken), request);
    }

    private static async Task<IResult> CancelScheduledPriceAsync(
        Guid productId, DateOnly startsOn, ProductStore products, CancellationToken cancellationToken) =>
        await products.CancelScheduledPriceAsync(productId, startsOn, cancellationToken)
            ? Results.Ok(new CancelledPrice(startsOn))
            : Results.NotFound();

    /// <summary>
    ///     Answers 412 when the product is sold by another unit now, and 409 when it has a break from this quantity
    ///     already. A break that may never apply is added all the same, and the answer says why.
    /// </summary>
    private static async Task<IResult> AddQuantityBreakAsync(
        Guid productId, AddQuantityBreak request, QuantityBreakStore store, CancellationToken cancellationToken)
    {
        if (CheckPrice(request.Price) is { } invalid)
            return invalid;
        if (!Enum.IsDefined(request.Unit) ||
            !Quantities.IsBreak(request.FromQuantity, isWhole: request.Unit == UnitOfMeasure.Each))
            return ValidationProblems.SingleField(
                nameof(request.FromQuantity),
                $"Send a quantity above zero and up to {CallLimits.MaxOrderQuantity} that is whole for Each, and its unit.");

        AddQuantityBreakResult result = await store.AddAsync(
            productId, request.FromQuantity, request.Price, request.Unit, cancellationToken);
        return ToResult(result);
    }

    private static async Task<IResult> RemoveQuantityBreakAsync(
        Guid productId,
        decimal fromQuantity,
        UnitOfMeasure unit,
        QuantityBreakStore store,
        CancellationToken cancellationToken) =>
        await store.RemoveAsync(productId, fromQuantity, unit, cancellationToken)
            ? Results.Ok(new RemovedQuantityBreak(fromQuantity, unit))
            : Results.NotFound();

    private static IResult? CheckPrice(decimal price) =>
        CatalogLimits.IsPrice(price)
            ? null
            : ValidationProblems.SingleField(
                "Price",
                $"Price must be above zero, at most {CatalogLimits.MaxUnitPrice:0} and have no more than two decimal places.");

    internal static IResult ToResult(SetClassificationStatus status, ProductClassification classification) =>
        status switch
        {
            SetClassificationStatus.Set => Results.Ok(classification),
            SetClassificationStatus.ProductNotFound => Results.NotFound(),
            SetClassificationStatus.EntryNotAvailable => Results.Conflict(),
            _ => throw new UnreachableException($"Unexpected {nameof(SetClassificationStatus)}: {status}.")
        };

    internal static IResult ToResult(SetMeasureResult result) =>
        result.Status switch
        {
            SetMeasureStatus.Set => Results.Ok(result.Item),
            SetMeasureStatus.NotFound => Results.NotFound(),
            SetMeasureStatus.InRunOut => Results.Conflict(),
            _ => throw new UnreachableException($"Unexpected {nameof(SetMeasureStatus)}: {result.Status}.")
        };

    internal static IResult ToResult<T>(SetRunOutStatus status, T response) =>
        status switch
        {
            SetRunOutStatus.Set => Results.Ok(response),
            SetRunOutStatus.NotFound => Results.NotFound(),
            SetRunOutStatus.Retired => Results.Conflict(),
            SetRunOutStatus.UnitChanged => Results.StatusCode(StatusCodes.Status412PreconditionFailed),
            _ => throw new UnreachableException($"Unexpected {nameof(SetRunOutStatus)}: {status}.")
        };

    internal static IResult ToResult<T>(MarkProductStatus status, T response) =>
        status switch
        {
            MarkProductStatus.Marked => Results.Ok(response),
            MarkProductStatus.NotFound => Results.NotFound(),
            MarkProductStatus.Retired => Results.Conflict(),
            _ => throw new UnreachableException($"Unexpected {nameof(MarkProductStatus)}: {status}.")
        };

    internal static IResult ToResult(PreviewRetirementResult result) =>
        result.Status switch
        {
            RetireProductStatus.Retired => Results.Ok(result.Preview),
            RetireProductStatus.NotFound => Results.NotFound(),
            RetireProductStatus.AlreadyRetired => Results.Conflict(),
            _ => throw new UnreachableException($"Unexpected {nameof(RetireProductStatus)}: {result.Status}.")
        };

    internal static IResult ToResult(RetireProductStatus status, Guid productId) =>
        status switch
        {
            RetireProductStatus.Retired => Results.Ok(new RetiredProduct(productId)),
            RetireProductStatus.NotFound => Results.NotFound(),
            RetireProductStatus.AlreadyRetired => Results.Conflict(),
            _ => throw new UnreachableException($"Unexpected {nameof(RetireProductStatus)}: {status}.")
        };

    internal static IResult ToResult(LinkReplacementStatus status, Guid productId, Guid replacementId) =>
        status switch
        {
            LinkReplacementStatus.Linked => Results.Ok(new ReplacementLink(productId, replacementId)),
            LinkReplacementStatus.NotFound => Results.NotFound(),
            LinkReplacementStatus.SameProduct => ValidationProblems.SingleField(
                nameof(replacementId), "A product can't replace itself."),
            LinkReplacementStatus.LinkedTheOtherWay => Results.Conflict(),
            _ => throw new UnreachableException($"Unexpected {nameof(LinkReplacementStatus)}: {status}.")
        };

    internal static IResult ToResult<T>(SetRestrictionGroupStatus status, T response) =>
        status switch
        {
            SetRestrictionGroupStatus.Set => Results.Ok(response),
            SetRestrictionGroupStatus.ProductNotFound => Results.NotFound(),
            SetRestrictionGroupStatus.GroupNotAvailable => Results.Conflict(),
            _ => throw new UnreachableException($"Unexpected {nameof(SetRestrictionGroupStatus)}: {status}.")
        };

    internal static IResult ToResult(ChangeBasePriceResult result) =>
        result.Status switch
        {
            ChangeBasePriceStatus.Changed => Results.Ok(result.Item),
            ChangeBasePriceStatus.NotFound => Results.NotFound(),
            ChangeBasePriceStatus.CurrentPriceChanged => Results.Conflict(),
            _ => throw new UnreachableException($"Unexpected {nameof(ChangeBasePriceStatus)}: {result.Status}.")
        };

    internal static IResult ToResult(SchedulePriceStatus status, ScheduledPrice request) =>
        status switch
        {
            SchedulePriceStatus.Scheduled => Results.Ok(request),
            SchedulePriceStatus.NotFound => Results.NotFound(),
            SchedulePriceStatus.NotInFuture => ValidationProblems.SingleField(
                nameof(request.StartsOn), "A scheduled price must start on a day after today, in Ireland."),
            SchedulePriceStatus.DuplicateDate => Results.Conflict(),
            _ => throw new UnreachableException($"Unexpected {nameof(SchedulePriceStatus)}: {status}.")
        };

    internal static IResult ToResult(AddQuantityBreakResult result) =>
        result.Status switch
        {
            AddQuantityBreakStatus.Added => Results.Ok(result.Break),
            AddQuantityBreakStatus.ProductNotFound => Results.NotFound(),
            AddQuantityBreakStatus.UnitChanged => Results.StatusCode(StatusCodes.Status412PreconditionFailed),
            AddQuantityBreakStatus.NotAboveMinimum => ValidationProblems.SingleField(
                nameof(AddQuantityBreak.FromQuantity), "A break must start above the least that can be ordered."),
            AddQuantityBreakStatus.DuplicateQuantity => Results.Conflict(),
            _ => throw new UnreachableException($"Unexpected {nameof(AddQuantityBreakStatus)}: {result.Status}.")
        };
}
