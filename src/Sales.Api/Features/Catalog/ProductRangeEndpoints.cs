using System.Diagnostics;
namespace Sales.Api.Features.Catalog;

/// <summary>
///     Range service registration and the endpoints Head Office uses to see ranges, create, copy, archive or un-archive
///     them, and add or remove products. The products to choose from come from the product search.
/// </summary>
internal static class ProductRangeEndpoints
{
    private sealed record CreateRange(string? Name, Guid[]? ProductIds);

    private sealed record CopyRange(string? Name);

    private sealed record AddProducts(Guid[]? ProductIds);

    private sealed record ArchiveRange(int Unavailable, int StayOnSale);

    private sealed record RangeDetails(RangeSummary Range, ProductMatches Products);

    public static IServiceCollection AddProductRangeFeature(this IServiceCollection services)
    {
        services.AddScoped<ProductRangeStore>();
        services.AddScoped<RangeArchiveStore>();
        return services;
    }

    public static void MapProductRangeEndpoints(this RouteGroupBuilder headOffice)
    {
        RouteGroupBuilder ranges = headOffice.MapGroup("/ranges");
        ranges.MapGet("/", ListAsync);
        ranges.MapPost("/", CreateAsync);
        ranges.MapGet("/{rangeId:int}", FindAsync);
        ranges.MapPost("/{rangeId:int}/products", AddProductsAsync);
        ranges.MapDelete("/{rangeId:int}/products/{productId:guid}", RemoveProductAsync);
        ranges.MapPost("/{rangeId:int}/copies", CopyAsync);
        ranges.MapGet("/{rangeId:int}/archive", PreviewArchiveAsync);
        ranges.MapPost("/{rangeId:int}/archive", ArchiveAsync);
        ranges.MapPost("/{rangeId:int}/unarchive", UnarchiveAsync);
    }

    /// <param name="archived">Whether to list the archived ranges instead of the active ones.</param>
    private static async Task<IResult> ListAsync(
        ProductRangeStore store, CancellationToken cancellationToken, bool archived = false) =>
        Results.Ok(await store.ListAsync(archived, cancellationToken));

    /// <param name="after">The SKU to list the range's products after.</param>
    private static async Task<IResult> FindAsync(
        int rangeId,
        string? after,
        ProductRangeStore store,
        ProductSearchStore products,
        CategoryStore categories,
        CancellationToken cancellationToken)
    {
        if (after?.Length > CatalogLimits.MaxSkuLength)
            return Results.BadRequest();
        if (await store.FindAsync(rangeId, cancellationToken) is not { } range)
            return Results.NotFound();

        return Results.Ok(new RangeDetails(
            range,
            await products.SearchAsync(
                new ProductSearch(InRangeId: rangeId, IncludeUnavailable: true),
                after,
                await categories.LoadHierarchyAsync(cancellationToken),
                cancellationToken: cancellationToken)));
    }

    private static async Task<IResult> CreateAsync(
        CreateRange request, ProductRangeStore store, CancellationToken cancellationToken)
    {
        if (NameRules.Validate(request.Name, CatalogLimits.MaxRangeNameLength, out string name) is { } invalidName)
            return invalidName;
        if (CheckProducts(request.ProductIds) is { } invalid)
            return invalid;

        CreateRangeResult result = await store.CreateAsync(name, request.ProductIds!.ToHashSet(), cancellationToken);
        return result.Status switch
        {
            ChangeRangeStatus.DuplicateName => Results.Conflict(),
            ChangeRangeStatus.UnknownProduct => UnknownProduct(),
            ChangeRangeStatus.Done => Results.Created((string?)null, result.Range),
            _ => throw new UnreachableException($"Unexpected {nameof(ChangeRangeStatus)}: {result.Status}.")
        };
    }

    private static async Task<IResult> AddProductsAsync(
        int rangeId, AddProducts request, ProductRangeStore store, CancellationToken cancellationToken)
    {
        if (CheckProducts(request.ProductIds) is { } invalid)
            return invalid;

        AddToRangeResult result = await store.AddProductsAsync(
            rangeId, request.ProductIds!.ToHashSet(), cancellationToken);
        return result.Status switch
        {
            ChangeRangeStatus.NotFound => Results.NotFound(),
            ChangeRangeStatus.UnknownProduct => UnknownProduct(),
            ChangeRangeStatus.Done => Results.Ok(result.Range),
            _ => throw new UnreachableException($"Unexpected {nameof(ChangeRangeStatus)}: {result.Status}.")
        };
    }

    /// <param name="allowUnavailable">
    ///     Whether the product may become unavailable. Without it, removing one from its last active range answers 409.
    /// </param>
    private static async Task<IResult> RemoveProductAsync(
        int rangeId,
        Guid productId,
        ProductRangeStore store,
        CancellationToken cancellationToken,
        bool allowUnavailable = false)
    {
        RemoveFromRangeResult result = await store.RemoveProductAsync(
            rangeId, productId, allowUnavailable, cancellationToken);
        return result.Status switch
        {
            ChangeRangeStatus.NotFound => Results.NotFound(),
            ChangeRangeStatus.WouldBecomeUnavailable => Results.Conflict(),
            ChangeRangeStatus.Done => Results.Ok(result.Range),
            _ => throw new UnreachableException($"Unexpected {nameof(ChangeRangeStatus)}: {result.Status}.")
        };
    }

    private static async Task<IResult> CopyAsync(
        int rangeId, CopyRange request, ProductRangeStore store, CancellationToken cancellationToken)
    {
        if (NameRules.Validate(request.Name, CatalogLimits.MaxRangeNameLength, out string name) is { } invalid)
            return invalid;

        CreateRangeResult result = await store.CopyAsync(rangeId, name, cancellationToken);
        return result.Status switch
        {
            ChangeRangeStatus.NotFound => Results.NotFound(),
            ChangeRangeStatus.DuplicateName => Results.Conflict(),
            ChangeRangeStatus.Done => Results.Created((string?)null, result.Range),
            _ => throw new UnreachableException($"Unexpected {nameof(ChangeRangeStatus)}: {result.Status}.")
        };
    }

    /// <summary>Answers 409 when the range is archived already.</summary>
    private static async Task<IResult> PreviewArchiveAsync(
        int rangeId, RangeArchiveStore store, CancellationToken cancellationToken)
    {
        PreviewRangeArchiveResult result = await store.PreviewAsync(rangeId, cancellationToken);
        return result.Status switch
        {
            ArchiveRangeStatus.NotFound => Results.NotFound(),
            ArchiveRangeStatus.AlreadyArchived => Results.Conflict(),
            ArchiveRangeStatus.Archived => Results.Ok(result.Preview),
            _ => throw new UnreachableException($"Unexpected {nameof(ArchiveRangeStatus)}: {result.Status}.")
        };
    }

    /// <summary>
    ///     Answers 409 when the range is archived already, or when archiving it would not affect as many products as the
    ///     preview said.
    /// </summary>
    private static async Task<IResult> ArchiveAsync(
        int rangeId, ArchiveRange request, RangeArchiveStore store, CancellationToken cancellationToken)
    {
        ArchiveRangeResult result = await store.ArchiveAsync(
            rangeId, new RangeArchiveImpact(request.Unavailable, request.StayOnSale), cancellationToken);
        return result.Status switch
        {
            ArchiveRangeStatus.NotFound => Results.NotFound(),
            ArchiveRangeStatus.Archived => Results.Ok(result.Range),
            _ => Results.Conflict()
        };
    }

    /// <summary>Answers 409 when another active range has the name.</summary>
    private static async Task<IResult> UnarchiveAsync(
        int rangeId, RangeArchiveStore store, CancellationToken cancellationToken)
    {
        UnarchiveRangeResult result = await store.UnarchiveAsync(rangeId, cancellationToken);
        return result.Status switch
        {
            UnarchiveRangeStatus.NotFound => Results.NotFound(),
            UnarchiveRangeStatus.DuplicateName => Results.Conflict(),
            UnarchiveRangeStatus.Active => Results.Ok(result.Range),
            _ => throw new UnreachableException($"Unexpected {nameof(UnarchiveRangeStatus)}: {result.Status}.")
        };
    }

    private static IResult? CheckProducts(Guid[]? productIds) =>
        productIds is { Length: > 0 and <= CatalogLimits.MaxRangeSelection }
            ? null
            : ValidationProblems.SingleField("ProductIds", $"Choose 1 to {CatalogLimits.MaxRangeSelection} products.");

    private static IResult UnknownProduct() =>
        ValidationProblems.SingleField("ProductIds", "One of the products does not exist.");
}
