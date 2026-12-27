using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.SelfService;

/// <summary>A branch that a buyer can order for.</summary>
/// <param name="Closure">Its temporary closure that has not ended, which can be still to come. Null when it has none.</param>
internal sealed record BuyerBranch(int Id, string Name, string Town, ClosedDays? Closure);

/// <summary>A product on a buyer's order for several branches. It has the parts of a <see cref="MultiBranchLine" />.</summary>
internal sealed record BuyerBranchLine(
    Guid ProductId,
    BuyerProduct? Product,
    decimal Quantity,
    UnitOfMeasure Unit,
    IReadOnlyList<BranchQuantity> Adjustments,
    bool NeedsNewQuantity);

/// <summary>
///     What a buyer has on their order for several branches. It has the parts of an <see cref="OpenMultiBranchOrder" />
///     that a customer may know.
/// </summary>
internal sealed record BuyerBranchOrder(
    int? Id,
    string Name,
    string Town,
    DateOnly Today,
    bool IsStarted,
    IReadOnlyList<BuyerBranch> Branches,
    IReadOnlyList<int> ChosenIds,
    int Dropped,
    IReadOnlyList<BuyerBranchLine> Lines)
{
    internal static BuyerBranchOrder From(OpenMultiBranchOrder order) => new(
        order.Id,
        order.Location.Name,
        order.Location.Town.Name,
        order.Today,
        order.IsStarted,
        [.. order.Branches.Select(branch => new BuyerBranch(branch.Id, branch.Name, branch.Town, branch.Closure))],
        order.ChosenIds,
        order.Dropped,
        [
            .. order.Lines.Select(line => new BuyerBranchLine(
                line.ProductId,
                line.Product is { } product ? BuyerProduct.From(product) : null,
                line.Quantity,
                line.Unit,
                line.Adjustments,
                line.NeedsNewQuantity))
        ]);
}

/// <summary>One page of products that match. Next is the opaque cursor for the following page, or null.</summary>
internal sealed record BuyerProductList(IReadOnlyList<BuyerProduct> Items, string? Next)
{
    internal static BuyerProductList From(RepProductMatches found) => new([.. found.Items.Select(BuyerProduct.From)], found.Next);
}

/// <summary>The products that a buyer can put on an order for several branches.</summary>
/// <param name="Ranges">The ranges agreed for the chain, oldest first.</param>
/// <param name="StartRangeId">The one that the buyer chose to see first, or null.</param>
/// <param name="RangeId">The one that is shown, or null when all products are.</param>
/// <param name="InRange">What matches in that one. Null without one.</param>
/// <param name="Others">
///     What else matches. Null when a range is shown by itself, which is so until the buyer searches or picks a category.
/// </param>
internal sealed record BuyerBranchProducts(
    IReadOnlyList<RepRange> Ranges,
    int? StartRangeId,
    int? RangeId,
    BuyerProductList? InRange,
    BuyerProductList? Others,
    IReadOnlyList<CategoryMatch> Categories);

/// <summary>
///     Lets a customer's buyer build one order for several branches of a chain, and place it as an order for each branch.
///     The location is the Master Location, and the buyer has one such order in progress there at most.
/// </summary>
internal static class BuyerBranchOrders
{
    /// <summary>What asks for all products instead of a range.</summary>
    public const int AllProducts = 0;

    private sealed record SetBranches(int[]? BranchIds);

    // Unit is the one that the buyer saw, so that a quantity never ends up in another unit than they meant.
    private sealed record SetQuantities(
        decimal Quantity, UnitOfMeasure Unit = UnitOfMeasure.Each, BranchQuantity[]? Adjustments = null);

    private sealed record ProductQuantity(Guid ProductId, decimal Quantity);

    private sealed record SetBranchQuantities(ProductQuantity[]? Lines);

    private sealed record PlaceOrder(string? Seen);

    private sealed record StartWith(int? RangeId);

    private sealed record ChangedBranchOrder(int LocationId);

    public static void MapBuyerBranchOrders(this RouteGroupBuilder customer)
    {
        RouteGroupBuilder chain = customer.MapGroup("/chains/{masterId:int}");
        chain.MapGet("/products", FindProductsAsync);
        chain.MapGet("/products/{productId:guid}", ReadProductAsync);
        chain.MapPost("/start-range", SetStartRangeAsync);

        RouteGroupBuilder order = chain.MapGroup("/order");
        order.MapGet("/", ReadAsync);
        order.MapPost("/branches", SetBranchesAsync);
        order.MapPost("/branches/{branchId:int}/quantities", SetBranchQuantitiesAsync);
        order.MapPost("/lines/{productId:guid}", SetLineAsync);
        order.MapPost("/lines/{productId:guid}/removal", RemoveLineAsync);
        order.MapPost("/removal", DeleteAsync);
        order.MapGet("/review", ReviewAsync);
        order.MapPost("/{orderId:int}/placement", PlaceAsync);
        order.MapGet("/{orderId:int}/placement", ReadPlacedAsync);
    }

    private static async Task<IResult> ReadAsync(HttpContext http, int masterId, OrderingDbContext db,
        MultiBranchOrderStore store, TimeProvider clock, CancellationToken token)
    {
        if (await CustomerAuthentication.CurrentAsync(http, db, clock, token) is not { } account)
            return Results.Unauthorized();
        (MultiBranchStatus status, OpenMultiBranchOrder? order) =
            await store.ReadAsync(masterId, OrderTaker.From(account), token);
        return order is null ? Describe(masterId, status) : Results.Ok(BuyerBranchOrder.From(order));
    }

    private static async Task<IResult> SetBranchesAsync(HttpContext http, int masterId, SetBranches request,
        OrderingDbContext db, MultiBranchOrderStore store, TimeProvider clock, CancellationToken token)
    {
        if (await CustomerAuthentication.CurrentAsync(http, db, clock, token) is not { } account)
            return Results.Unauthorized();
        return request.BranchIds is not { Length: > 0 } branchIds
            ? ValidationProblems.SingleField(nameof(SetBranches.BranchIds), "Choose at least one branch.")
            : Describe(masterId, await store.SetBranchesAsync(masterId, OrderTaker.From(account), branchIds, token));
    }

    private static async Task<IResult> SetBranchQuantitiesAsync(HttpContext http, int masterId, int branchId,
        SetBranchQuantities request, OrderingDbContext db, MultiBranchOrderStore store, TimeProvider clock,
        CancellationToken token)
    {
        if (await CustomerAuthentication.CurrentAsync(http, db, clock, token) is not { } account)
            return Results.Unauthorized();
        if (request.Lines is not { Length: > 0 and <= CallLimits.MaxOrderLines } lines || lines.Any(line => line is null) ||
            lines.DistinctBy(line => line.ProductId).Count() != lines.Length)
            return ValidationProblems.SingleField(
                nameof(SetBranchQuantities.Lines), $"Send 1 to {CallLimits.MaxOrderLines} different products.");
        return Describe(masterId, await store.SetBranchQuantitiesAsync(
            masterId,
            OrderTaker.From(account),
            branchId,
            lines.ToDictionary(line => line.ProductId, line => line.Quantity),
            token));
    }

    private static async Task<IResult> SetLineAsync(HttpContext http, int masterId, Guid productId, SetQuantities request,
        OrderingDbContext db, MultiBranchOrderStore store, TimeProvider clock, CancellationToken token)
    {
        if (await CustomerAuthentication.CurrentAsync(http, db, clock, token) is not { } account)
            return Results.Unauthorized();
        BranchQuantity[] adjustments = request.Adjustments ?? [];
        if (adjustments.Any(adjustment => adjustment is null) ||
            adjustments.DistinctBy(adjustment => adjustment.BranchId).Count() != adjustments.Length)
            return ValidationProblems.SingleField(nameof(SetQuantities.Adjustments), "Adjust each branch once.");
        return Describe(masterId, await store.SetLineAsync(
            masterId, OrderTaker.From(account), productId, request.Quantity, request.Unit, adjustments, token));
    }

    private static async Task<IResult> RemoveLineAsync(HttpContext http, int masterId, Guid productId,
        OrderingDbContext db, MultiBranchOrderStore store, TimeProvider clock, CancellationToken token) =>
        await CustomerAuthentication.CurrentAsync(http, db, clock, token) is { } account
            ? Describe(masterId, await store.RemoveLineAsync(masterId, OrderTaker.From(account), productId, token))
            : Results.Unauthorized();

    private static async Task<IResult> DeleteAsync(HttpContext http, int masterId, OrderingDbContext db,
        MultiBranchOrderStore store, TimeProvider clock, CancellationToken token)
    {
        if (await CustomerAuthentication.CurrentAsync(http, db, clock, token) is not { } account)
            return Results.Unauthorized();
        await store.DeleteAsync(masterId, OrderTaker.From(account), token);
        return Describe(masterId, MultiBranchStatus.Done);
    }

    private static async Task<IResult> ReviewAsync(HttpContext http, int masterId, OrderingDbContext db,
        BuyerBranchOrderStore store, TimeProvider clock, CancellationToken token)
    {
        if (await CustomerAuthentication.CurrentAsync(http, db, clock, token) is not { } account)
            return Results.Unauthorized();
        (MultiBranchStatus status, SplitReview? review) = await store.ReviewAsync(masterId, account, token);
        return review is null ? Describe(masterId, status) : Results.Ok(review);
    }

    private static async Task<IResult> PlaceAsync(HttpContext http, int masterId, int orderId, PlaceOrder request,
        OrderingDbContext db, BuyerBranchOrderStore store, TimeProvider clock, CancellationToken token) =>
        await CustomerAuthentication.CurrentAsync(http, db, clock, token) is { } account
            ? Describe(masterId, await store.PlaceAsync(masterId, account, orderId, request.Seen ?? "", token))
            : Results.Unauthorized();

    private static async Task<IResult> ReadPlacedAsync(HttpContext http, int masterId, int orderId, OrderingDbContext db,
        BuyerBranchOrderStore store, TimeProvider clock, CancellationToken token)
    {
        if (await CustomerAuthentication.CurrentAsync(http, db, clock, token) is not { } account)
            return Results.Unauthorized();
        return await store.FindPlacedAsync(masterId, account, orderId, token) is { } placed
            ? Results.Ok(placed)
            : Results.NotFound();
    }

    private static async Task<IResult> FindProductsAsync(HttpContext http, int masterId, OrderingDbContext db,
        RepProductStore products, TimeProvider clock, CancellationToken token, string? search = null,
        int? categoryId = null, int? rangeId = null, string? cursor = null)
    {
        if (await CustomerAuthentication.CurrentAsync(http, db, clock, token) is not { } account)
            return Results.Unauthorized();
        if (!await BuyerLocations.Branches(db, account, masterId).AnyAsync(token))
            return Results.NotFound();
        if ((cursor is not null && !RepProductStore.TryParseCursor(cursor, out _)) ||
            search?.Length > CatalogLimits.MaxNameLength)
            return Results.BadRequest();

        IReadOnlyList<RepRange> ranges = await products.ReadAgreedRangesAsync(null, masterId, token);
        int? start = await db.BuyerStartRanges.AsNoTracking()
            .Where(s => s.ContactId == account.ContactId && s.MasterLocationId == masterId)
            .Select(s => (int?)s.RangeId).SingleOrDefaultAsync(token);
        if (!ranges.Any(range => range.Id == start))
            start = null;

        // A range that is not agreed any more falls back to where the buyer starts.
        int? shown = rangeId == AllProducts ? null
            : ranges.Any(range => range.Id == rangeId) ? rangeId
            : start ?? ranges.FirstOrDefault()?.Id;
        bool isSearch = !string.IsNullOrWhiteSpace(search);
        BuyerProductList? inRange = shown is null ? null : await SearchAsync(shown, null);
        BuyerProductList? others = shown is null || isSearch || categoryId is not null ? await SearchAsync(null, shown) : null;
        return Results.Ok(new BuyerBranchProducts(
            ranges, start, shown, inRange, others, await products.BuyerCategoriesAsync(token)));

        async Task<BuyerProductList> SearchAsync(int? inside, int? outside) => BuyerProductList.From(await products.SearchAsync(
            null,
            search,
            categoryId,
            inside,
            cursor: cursor,
            excludeUnavailable: !isSearch,
            locationId: masterId,
            outsideRangeId: outside,
            cancellationToken: token));
    }

    private static async Task<IResult> ReadProductAsync(HttpContext http, int masterId, Guid productId,
        OrderingDbContext db, RepProductStore products, TimeProvider clock, CancellationToken token)
    {
        if (await CustomerAuthentication.CurrentAsync(http, db, clock, token) is not { } account)
            return Results.Unauthorized();
        return await BuyerLocations.Branches(db, account, masterId).AnyAsync(token) &&
            (await products.ReadAtAsync(masterId, null, [productId], token)).SingleOrDefault() is { } product
                ? Results.Ok(BuyerProduct.From(product))
                : Results.NotFound();
    }

    /// <summary>Remembers which range the buyer wants to see first, or forgets it when there is no range id.</summary>
    private static async Task<IResult> SetStartRangeAsync(HttpContext http, int masterId, StartWith request,
        OrderingDbContext db, RepProductStore products, TimeProvider clock, CancellationToken token)
    {
        if (await CustomerAuthentication.CurrentAsync(http, db, clock, token) is not { } account)
            return Results.Unauthorized();
        if (!await BuyerLocations.Branches(db, account, masterId).AnyAsync(token))
            return Results.NotFound();

        IQueryable<BuyerStartRange> own = db.BuyerStartRanges
            .Where(s => s.ContactId == account.ContactId && s.MasterLocationId == masterId);
        if (request.RangeId is not { } rangeId)
        {
            await own.ExecuteDeleteAsync(token);
            return Describe(masterId, MultiBranchStatus.Done);
        }

        if ((await products.ReadAgreedRangesAsync(null, masterId, token)).All(range => range.Id != rangeId))
            return Results.UnprocessableEntity();
        if (await UpdateAsync() == 0 && !await db.TryInsertAsync(
                new BuyerStartRange { ContactId = account.ContactId, MasterLocationId = masterId, RangeId = rangeId },
                () => own.AnyAsync(token),
                token))
            await UpdateAsync();
        return Describe(masterId, MultiBranchStatus.Done);

        Task<int> UpdateAsync() => own.ExecuteUpdateAsync(s => s.SetProperty(x => x.RangeId, rangeId), token);
    }

    private static IResult Describe(int masterId, MultiBranchStatus status) => status switch
    {
        MultiBranchStatus.Done => Results.Ok(new ChangedBranchOrder(masterId)),
        MultiBranchStatus.NotFound => Results.NotFound(),
        MultiBranchStatus.Closed => Results.Conflict(),
        MultiBranchStatus.BranchesChanged or MultiBranchStatus.Changed =>
            Results.StatusCode(StatusCodes.Status412PreconditionFailed),
        MultiBranchStatus.QuantityNotAllowed => ValidationProblems.SingleField(
            nameof(SetQuantities.Quantity),
            $"Enter quantities up to {CallLimits.MaxOrderQuantity} that fit the product's minimum and step, for at least one branch."),
        MultiBranchStatus.Full => ValidationProblems.SingleField(
            "Lines", $"An order can have up to {CallLimits.MaxOrderLines} products."),
        _ => Results.UnprocessableEntity()
    };
}
