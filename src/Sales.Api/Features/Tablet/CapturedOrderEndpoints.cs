using System.Diagnostics;
using System.Security.Claims;
using Sales.Api.Auth;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Prospecting;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Tablet;

/// <summary>The endpoint that a tablet sends finished orders to. The caller is always the rep.</summary>
internal static class CapturedOrderEndpoints
{
    private sealed record SendOrder(
        Guid SubmissionId,
        OfflineCapture Captured,
        Guid? CallSubmissionId,
        CapturedLine[]? Lines,
        ReviewedOffer[]? Offers,
        ReplacedProduct[]? Replaced,
        bool IsFlagged,
        string? FlagNote);

    public static void MapCapturedOrderEndpoints(this RouteGroupBuilder rep)
    {
        rep.MapPost("/locations/{locationId:int}/captured-orders", SaveAsync);
        rep.MapPost("/prospects/{prospectId:guid}/captured-orders", SaveAtProspectAsync);
    }

    private static async Task<IResult> SaveAsync(
        int locationId,
        SendOrder request,
        ClaimsPrincipal user,
        CapturedOrderStore store,
        CancellationToken cancellationToken)
    {
        if (FindProblem(request) is { } problem)
            return ValidationProblems.SingleField(problem.Field, problem.Message);

        string repId = user.FindFirstValue("sub")!;
        CapturedOrderResult result = await store.SaveAsync(locationId, repId, Read(request), cancellationToken);
        return result.OrderId is { } orderId
            ? Results.Ok(await store.ReadOutcomeAsync(orderId, repId, cancellationToken))
            : DescribeFailure(result.Status);
    }

    /// <summary>
    ///     Takes an order that a rep finished at their prospect, whatever happened to the prospect since. The tablet can have
    ///     saved the prospect itself, and need not know a location for it.
    /// </summary>
    /// <param name="prospectId">See <see cref="Prospect.SubmissionId" />.</param>
    private static async Task<IResult> SaveAtProspectAsync(
        Guid prospectId,
        SendOrder request,
        HttpContext context,
        CapturedOrderStore store,
        ProspectLocationStore prospects,
        CancellationToken cancellationToken)
    {
        if (FindProblem(request) is { } problem)
            return ValidationProblems.SingleField(problem.Field, problem.Message);

        StaffMember rep = context.GetStaffMember();
        if (await prospects.FindPlaceAsync(rep, prospectId, cancellationToken) is not { } place)
            return Results.NotFound();

        CapturedOrderResult result = await store.SaveAsync(
            place.LocationId, rep.Id, Read(request) with { ProspectId = prospectId }, cancellationToken);
        if (result.OrderId is not { } orderId)
            return DescribeFailure(result.Status);

        CapturedOrderOutcome outcome = await store.ReadOutcomeAsync(orderId, rep.Id, cancellationToken);
        return Results.Ok(outcome with
        {
            Changes = place.AddTo(outcome.Changes), LocationId = place.OwnLocationId
        });
    }

    private static CapturedOrder Read(SendOrder request) => new(
        request.SubmissionId,
        request.Captured,
        request.CallSubmissionId,
        [
            .. request.Lines!.Select(line => line with
            {
                Override = line.Override is { } lower ? lower with { Reason = lower.Reason.Trim() } : null
            })
        ],
        request.Offers ?? [],
        request.Replaced ?? [],
        request.IsFlagged,
        request.IsFlagged && !string.IsNullOrWhiteSpace(request.FlagNote) ? request.FlagNote.Trim() : null);

    private static IResult DescribeFailure(CapturedOrderStatus status) =>
        status switch
        {
            CapturedOrderStatus.NotInSnapshot => ValidationProblems.SingleField(
                nameof(SendOrder.Captured), "Name a snapshot of yours that has the location."),
            CapturedOrderStatus.SavedDifferently => Results.Conflict(),
            CapturedOrderStatus.DoesNotAddUp => Results.StatusCode(StatusCodes.Status412PreconditionFailed),
            _ => throw new UnreachableException($"Unexpected {nameof(CapturedOrderStatus)}: {status}.")
        };

    private static (string Field, string Message)? FindProblem(SendOrder order)
    {
        if (order.SubmissionId == Guid.Empty)
            return (nameof(SendOrder.SubmissionId), "Give the order an id.");
        if (order.Captured is null)
            return (nameof(SendOrder.Captured), "Say when the order was finished, and with which snapshot.");
        if (order.Lines is not { Length: > 0 and <= CallLimits.MaxOrderLines } lines || lines.Any(line => line is null))
            return (nameof(SendOrder.Lines), $"Order between 1 and {CallLimits.MaxOrderLines} products.");
        if (lines.DistinctBy(line => (line.ProductId, line.IsFree)).Count() != lines.Length)
            return (nameof(SendOrder.Lines), "Enter each product once, and once free of charge.");
        if (lines.Any(line => !Enum.IsDefined(line.Unit) || !ProductMeasure.AnyIn(line.Unit).Allows(line.Quantity)))
            return (nameof(SendOrder.Lines),
                $"Enter a quantity up to {CallLimits.MaxOrderQuantity}, in whole numbers for Each.");
        if (lines.Any(line => line.IsFree ? line.UnitPrice != 0m : !CatalogLimits.IsPrice(line.UnitPrice)))
            return (nameof(SendOrder.Lines), "Give the agreed price of what the customer pays for.");
        if (lines.Any(line => line.Override is { } lower && (line.IsFree || !CatalogLimits.IsPrice(lower.Price) ||
                lower.Reason?.Trim().Length is not (> 0 and <= CallLimits.MaxOverrideReasonLength))))
            return (nameof(SendOrder.Lines),
                $"Give a lower price a reason of up to {CallLimits.MaxOverrideReasonLength} characters.");
        if (order.Offers?.Any(offer => offer is null) == true ||
            order.Offers?.DistinctBy(offer => offer.PromotionId).Count() != order.Offers?.Length)
            return (nameof(SendOrder.Offers), "Give each offer once.");
        if (order.FlagNote?.Trim().Length > CallLimits.MaxOrderFlagNoteLength)
            return (nameof(SendOrder.FlagNote), $"Enter up to {CallLimits.MaxOrderFlagNoteLength} characters.");
        if (order.Replaced?.Any(replaced => replaced.ProductId == replaced.ReplacementId ||
                lines.All(line => line.ProductId != replaced.ReplacementId)) == true)
            return (nameof(SendOrder.Replaced), "Order each replacement, and not instead of itself.");
        return order.Replaced?.DistinctBy(replaced => replaced.ProductId).Count() > CallLimits.MaxProducts
            ? (nameof(SendOrder.Replaced), $"Replace up to {CallLimits.MaxProducts} products.")
            : null;
    }
}
