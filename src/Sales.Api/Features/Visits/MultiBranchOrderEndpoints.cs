using System.Security.Claims;
using static Sales.Api.Features.Visits.MultiBranchOrderRequests;

namespace Sales.Api.Features.Visits;

/// <summary>
///     The endpoints a rep uses to build one order for several branches of a chain. The location is the Master Location,
///     and the caller is always the rep. The rep has one such order there at most, so it has no id of its own.
/// </summary>
internal static class MultiBranchOrderEndpoints
{
    private sealed record ReviewedOrder(int Id, int Revision, int[]? BranchIds);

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
        await store.SetBranchesAsync(locationId, user.FindFirstValue("sub")!, request, cancellationToken);

    private static async Task<IResult> SetLineAsync(
        int locationId,
        Guid productId,
        SetQuantities request,
        ClaimsPrincipal user,
        MultiBranchOrderStore store,
        CancellationToken cancellationToken) =>
        await store.SetLineAsync(locationId, user.FindFirstValue("sub")!, productId, request, cancellationToken);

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
}
