using System.Security.Claims;
using Sales.Api.Features.Catalog;

namespace Sales.Api.Features.Visits;

/// <summary>
///     The endpoints a rep uses to build one order for several branches of a chain. The location is the Master Location,
///     and the caller is always the rep. The rep has one such order there at most, so it has no id of its own.
/// </summary>
internal static class MultiBranchOrderEndpoints
{
    private sealed record SetBranches(int[]? BranchIds);

    // Unit is the one that the rep saw, so that a quantity never ends up in another unit than they meant.
    private sealed record SetQuantities(
        decimal Quantity, UnitOfMeasure Unit = UnitOfMeasure.Each, BranchQuantity[]? Adjustments = null);

    private sealed record ReviewedOrder(int Id, int Revision, int[]? BranchIds);

    private sealed record ChangedMultiBranchOrder(int LocationId);

    private sealed record SavedSplit(int Orders);

    public static void MapMultiBranchOrderEndpoints(this RouteGroupBuilder rep)
    {
        RouteGroupBuilder order = rep.MapGroup("/locations/{locationId:int}/multi-branch-order");
        order.MapGet("/", ReadAsync);
        order.MapPut("/branches", SetBranchesAsync);
        order.MapPut("/lines/{productId:guid}", SetLineAsync);
        order.MapDelete("/lines/{productId:guid}", RemoveLineAsync);
        order.MapPost("/split", SplitAsync);
        order.MapDelete("/", DeleteAsync);
    }

    private static async Task<IResult> ReadAsync(
        int locationId, ClaimsPrincipal user, MultiBranchOrderStore store, CancellationToken cancellationToken)
    {
        (MultiBranchStatus status, OpenMultiBranchOrder? order) =
            await store.ReadAsync(locationId, user.FindFirstValue("sub")!, cancellationToken);
        return order is null ? Describe(locationId, status) : Results.Ok(order);
    }

    private static async Task<IResult> SetBranchesAsync(
        int locationId,
        SetBranches request,
        ClaimsPrincipal user,
        MultiBranchOrderStore store,
        CancellationToken cancellationToken) =>
        request.BranchIds is not { Length: > 0 } branchIds
            ? Problem(nameof(SetBranches.BranchIds), "Choose at least one branch.")
            : Describe(locationId, await store.SetBranchesAsync(
                locationId, user.FindFirstValue("sub")!, branchIds, cancellationToken));

    private static async Task<IResult> SetLineAsync(
        int locationId,
        Guid productId,
        SetQuantities request,
        ClaimsPrincipal user,
        MultiBranchOrderStore store,
        CancellationToken cancellationToken)
    {
        BranchQuantity[] adjustments = request.Adjustments ?? [];
        if (adjustments.Any(adjustment => adjustment is null) ||
            adjustments.DistinctBy(adjustment => adjustment.BranchId).Count() != adjustments.Length)
            return Problem(nameof(SetQuantities.Adjustments), "Adjust each branch once.");
        return Describe(locationId, await store.SetLineAsync(
            locationId,
            user.FindFirstValue("sub")!,
            productId,
            request.Quantity,
            request.Unit,
            adjustments,
            cancellationToken));
    }

    private static async Task<IResult> RemoveLineAsync(
        int locationId,
        Guid productId,
        ClaimsPrincipal user,
        MultiBranchOrderStore store,
        CancellationToken cancellationToken) =>
        Describe(locationId, await store.RemoveLineAsync(
            locationId, user.FindFirstValue("sub")!, productId, cancellationToken));

    private static async Task<IResult> SplitAsync(
        int locationId,
        ReviewedOrder request,
        ClaimsPrincipal user,
        MultiBranchOrderStore store,
        CancellationToken cancellationToken)
    {
        (MultiBranchStatus status, int orders) = await store.SplitAsync(
            locationId,
            user.FindFirstValue("sub")!,
            new ReviewedSplit(request.Id, request.Revision, request.BranchIds ?? []),
            cancellationToken);
        return status == MultiBranchStatus.Done ? Results.Ok(new SavedSplit(orders)) : Describe(locationId, status);
    }

    private static async Task<IResult> DeleteAsync(
        int locationId, ClaimsPrincipal user, MultiBranchOrderStore store, CancellationToken cancellationToken)
    {
        await store.DeleteAsync(locationId, user.FindFirstValue("sub")!, cancellationToken);
        return Describe(locationId, MultiBranchStatus.Done);
    }

    private static IResult Problem(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });

    private static IResult Describe(int locationId, MultiBranchStatus status) => status switch
    {
        MultiBranchStatus.Done => Results.Ok(new ChangedMultiBranchOrder(locationId)),
        MultiBranchStatus.NotFound => Results.NotFound(),
        MultiBranchStatus.Closed => Results.Conflict(),
        MultiBranchStatus.BranchesChanged or MultiBranchStatus.Changed => Results.StatusCode(StatusCodes.Status412PreconditionFailed),
        MultiBranchStatus.QuantityNotAllowed => Problem(
            nameof(SetQuantities.Quantity),
            $"Enter quantities up to {CallLimits.MaxOrderQuantity} that fit the product's minimum and step, for at least one branch."),
        MultiBranchStatus.Full => Problem("Lines", $"An order can have up to {CallLimits.MaxOrderLines} products."),
        _ => Results.UnprocessableEntity()
    };
}
