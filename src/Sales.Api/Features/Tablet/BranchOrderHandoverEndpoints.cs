using System.Security.Claims;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Tablet;

/// <summary>The endpoint that a tablet sends multi-branch orders to. The caller is always the rep.</summary>
internal static class BranchOrderHandoverEndpoints
{
    /// <summary>Far more than any chain has.</summary>
    private const int MaxBranches = 1000;

    private sealed record SendLine(Guid ProductId, decimal Quantity, UnitOfMeasure Unit, BranchQuantity[]? Adjustments);

    private sealed record SendBranchOrder(
        Guid SubmissionId, OfflineCapture? Captured, int[]? BranchIds, SendLine[]? Lines);

    public static void MapBranchOrderHandoverEndpoints(this RouteGroupBuilder rep) =>
        rep.MapPost("/locations/{locationId:int}/captured-branch-orders", SaveAsync);

    private static async Task<IResult> SaveAsync(
        int locationId,
        SendBranchOrder request,
        ClaimsPrincipal user,
        BranchOrderHandoverStore store,
        CancellationToken cancellationToken)
    {
        if (FindProblem(request) is { } problem)
            return ValidationProblems.SingleField(problem.Field, problem.Message);

        return await store.SaveAsync(
            locationId,
            user.FindFirstValue("sub")!,
            new CapturedBranchOrder(
                request.SubmissionId,
                request.Captured!,
                request.BranchIds!,
                [
                    .. request.Lines!.Select(line =>
                        new CapturedBranchLine(line.ProductId, line.Quantity, line.Unit, line.Adjustments ?? []))
                ]),
            cancellationToken) switch
        {
            { Saved: { } saved } => Results.Ok(saved),
            { Status: HandoverStatus.NotInSnapshot } => ValidationProblems.SingleField(
                nameof(request.Captured), "Name a snapshot of yours that has the location."),
            { Status: HandoverStatus.Unknown } => ValidationProblems.SingleField(
                nameof(request.Lines), "Name branches and products that exist."),
            _ => Results.Conflict()
        };
    }

    private static (string Field, string Message)? FindProblem(SendBranchOrder order)
    {
        if (order.SubmissionId == Guid.Empty)
            return (nameof(order.SubmissionId), "Give the order an id.");
        if (order.Captured is null)
            return (nameof(order.Captured), "Say when the order was finished, and with which snapshot.");
        if (order.BranchIds is not { Length: > 0 and <= MaxBranches } branchIds ||
            branchIds.Distinct().Count() != branchIds.Length)
            return (nameof(order.BranchIds), "Choose at least one branch, each once.");
        if (order.Lines is not { Length: > 0 and <= CallLimits.MaxOrderLines } lines || lines.Any(line => line is null) ||
            lines.DistinctBy(line => line.ProductId).Count() != lines.Length)
            return (nameof(order.Lines), $"Order between 1 and {CallLimits.MaxOrderLines} products, each once.");
        if (lines.Any(line => line.Adjustments is { } own && (own.Any(adjusted => adjusted is null) ||
                own.DistinctBy(adjusted => adjusted.BranchId).Count() != own.Length ||
                own.Any(adjusted => !branchIds.Contains(adjusted.BranchId)))))
            return (nameof(order.Lines), "Adjust branches that the order is for, each once.");
        return lines.All(line => Enum.IsDefined(line.Unit) && Quantities(line).All(quantity =>
                quantity == 0m || ProductMeasure.AnyIn(line.Unit).Allows(quantity)) &&
            (Quantities(line).Skip(1).Any(quantity => quantity > 0m) ||
             (line.Quantity > 0m && (line.Adjustments?.Length ?? 0) < branchIds.Length)))
            ? null
            : (nameof(order.Lines),
                $"Enter quantities up to {CallLimits.MaxOrderQuantity}, in whole numbers for Each, for at least one branch.");
    }

    /// <summary>What every branch gets, and then what the adjusted ones get.</summary>
    private static IEnumerable<decimal> Quantities(SendLine line) =>
        [line.Quantity, .. (line.Adjustments ?? []).Select(own => own.Quantity)];
}
