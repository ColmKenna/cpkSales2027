using Sales.Api.Features.Catalog;

namespace Sales.Api.Features.Visits;

internal sealed record SetBranches(int[]? BranchIds);

// Unit is the one that the caller saw, so that a quantity never ends up in another unit than they meant.
internal sealed record SetQuantities(
    decimal Quantity, UnitOfMeasure Unit = UnitOfMeasure.Each, BranchQuantity[]? Adjustments = null);

/// <summary>
///     What the endpoints of a rep and of a customer's buyer have in common when they change an order for several
///     branches: which requests are refused, and how each status is answered.
/// </summary>
internal static class MultiBranchOrderRequests
{
    private sealed record ChangedOrder(int LocationId);

    public static async Task<IResult> SetBranchesAsync(
        this MultiBranchOrderStore store, int masterId, OrderTaker taker, SetBranches request, CancellationToken cancellationToken) =>
        request.BranchIds is not { Length: > 0 } branchIds
            ? ValidationProblems.SingleField(nameof(SetBranches.BranchIds), "Choose at least one branch.")
            : Describe(masterId, await store.SetBranchesAsync(masterId, taker, branchIds, cancellationToken));

    public static async Task<IResult> SetLineAsync(
        this MultiBranchOrderStore store,
        int masterId,
        OrderTaker taker,
        Guid productId,
        SetQuantities request,
        CancellationToken cancellationToken)
    {
        BranchQuantity[] adjustments = request.Adjustments ?? [];
        if (adjustments.Any(adjustment => adjustment is null) ||
            adjustments.DistinctBy(adjustment => adjustment.BranchId).Count() != adjustments.Length)
            return ValidationProblems.SingleField(nameof(SetQuantities.Adjustments), "Adjust each branch once.");
        return Describe(masterId, await store.SetLineAsync(
            masterId, taker, productId, request.Quantity, request.Unit, adjustments, cancellationToken));
    }

    public static IResult Describe(int masterId, MultiBranchStatus status) => status switch
    {
        MultiBranchStatus.Done => Results.Ok(new ChangedOrder(masterId)),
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
