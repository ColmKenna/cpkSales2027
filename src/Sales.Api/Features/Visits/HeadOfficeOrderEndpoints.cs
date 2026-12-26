using System.Globalization;
using System.Security.Claims;

namespace Sales.Api.Features.Visits;

/// <summary>
///     The endpoints Head Office uses to look at submitted orders and record what the warehouse sent. There is none
///     that accepts one, because the order cut-off does that.
/// </summary>
internal static class HeadOfficeOrderEndpoints
{
    private sealed record RecordDespatch(
        Guid SubmissionId, int Revision, DateOnly DespatchedOn, DespatchEntry[]? Lines);

    private sealed record RecordedDespatch(DespatchProgress Despatched);

    private sealed record HoldOrder(int Revision, string? Note);

    private sealed record ReleaseOrder(int Revision);

    private sealed record ReleasedOrder(LocationOrderState State);

    private sealed record RejectOrder(int Revision, string? Reason);

    private sealed record DecidedOrder(int Id);

    public static void MapHeadOfficeOrderEndpoints(this RouteGroupBuilder headOffice)
    {
        RouteGroupBuilder orders = headOffice.MapGroup("/orders");
        orders.MapGet("/", ListAsync);
        orders.MapGet("/held", ListHeldAsync);
        orders.MapGet("/{orderId:int}", FindAsync);
        orders.MapPost("/{orderId:int}/despatches", RecordDespatchAsync);
        orders.MapPost("/{orderId:int}/hold", HoldAsync);
        orders.MapPost("/{orderId:int}/release", ReleaseAsync);
        orders.MapPost("/{orderId:int}/rejection", RejectAsync);
    }

    private static async Task<IResult> ListAsync(
        LocationOrderState state, int? after, HeadOfficeOrderStore store, CancellationToken cancellationToken)
    {
        if (!Enum.IsDefined(state) || state == LocationOrderState.Draft)
            return Results.BadRequest();

        return await store.ListAsync(state, after, cancellationToken) is { } orders
            ? Results.Ok(orders)
            : Results.NotFound();
    }

    private static async Task<IResult> ListHeldAsync(
        HeadOfficeOrderStore store, CancellationToken cancellationToken) =>
        Results.Ok(await store.ListHeldQueueAsync(cancellationToken));

    private static async Task<IResult> FindAsync(
        int orderId, HeadOfficeOrderStore store, CancellationToken cancellationToken) =>
        await store.FindAsync(orderId, cancellationToken) is { } order ? Results.Ok(order) : Results.NotFound();

    private static async Task<IResult> HoldAsync(
        int orderId,
        HoldOrder request,
        ClaimsPrincipal user,
        OrderHoldStore store,
        CancellationToken cancellationToken)
    {
        if (request.Note?.Trim() is not { Length: > 0 and <= CallLimits.MaxHoldNoteLength } note)
            return Problem(
                nameof(HoldOrder.Note), $"Enter a hold note of up to {CallLimits.MaxHoldNoteLength} characters.");

        return await store.HoldAsync(orderId, user.FindFirstValue("sub")!, request.Revision, note, cancellationToken) switch
        {
            OrderHoldDecisionStatus.Done => Results.Ok(new DecidedOrder(orderId)),
            OrderHoldDecisionStatus.NotFound => Results.NotFound(),
            _ => Results.Conflict()
        };
    }

    private static async Task<IResult> ReleaseAsync(
        int orderId,
        ReleaseOrder request,
        OrderHoldStore store,
        CancellationToken cancellationToken) =>
        await store.ReleaseAsync(orderId, request.Revision, cancellationToken) switch
        {
            ReleaseOrderStatus.Accepted => Results.Ok(new ReleasedOrder(LocationOrderState.Accepted)),
            ReleaseOrderStatus.CancelledAllUnavailable => Results.Ok(new ReleasedOrder(LocationOrderState.Cancelled)),
            ReleaseOrderStatus.NotFound => Results.NotFound(),
            _ => Results.Conflict()
        };

    private static async Task<IResult> RejectAsync(
        int orderId,
        RejectOrder request,
        ClaimsPrincipal user,
        OrderHoldStore store,
        CancellationToken cancellationToken)
    {
        if (request.Reason?.Trim() is not { Length: > 0 and <= CallLimits.MaxRejectionReasonLength } reason)
            return Problem(
                nameof(RejectOrder.Reason),
                $"Enter a reason of up to {CallLimits.MaxRejectionReasonLength} characters.");

        return await store.RejectAsync(orderId, user.FindFirstValue("sub")!, request.Revision, reason, cancellationToken) switch
        {
            OrderHoldDecisionStatus.Done => Results.Ok(new DecidedOrder(orderId)),
            OrderHoldDecisionStatus.NotFound => Results.NotFound(),
            _ => Results.Conflict()
        };
    }

    private static async Task<IResult> RecordDespatchAsync(
        int orderId,
        RecordDespatch request,
        ClaimsPrincipal user,
        DespatchStore store,
        CancellationToken cancellationToken)
    {
        if (request.SubmissionId == Guid.Empty)
            return Problem(nameof(request.SubmissionId), "Give the despatch an id.");
        if (request.Lines is not { Length: > 0 and <= CallLimits.MaxOrderLines } lines ||
            lines.Any(line => line is not { Quantity: > 0 and <= CallLimits.MaxOrderQuantity } ||
                !Quantities.IsPrecise(line.Quantity)) ||
            lines.DistinctBy(line => line.ProductId).Count() != lines.Length)
            return Problem(nameof(request.Lines), "Send each product that was despatched once, with how much.");

        RecordDespatchResult result = await store.RecordAsync(
            orderId,
            user.FindFirstValue("sub")!,
            new NewDespatch(request.SubmissionId, request.Revision, request.DespatchedOn, lines),
            cancellationToken);
        return result.Status switch
        {
            RecordDespatchStatus.Done => Results.Ok(new RecordedDespatch(result.Despatched)),
            RecordDespatchStatus.NotFound => Results.NotFound(),
            RecordDespatchStatus.OrderChanged => Results.Conflict(),
            RecordDespatchStatus.InvalidDate => Problem(
                nameof(request.DespatchedOn), "Give a day from when the order was accepted until today."),
            RecordDespatchStatus.NotWhole => Problem(
                nameof(request.Lines), "Give a whole number of each product that is sold as Each."),
            _ => Results.ValidationProblem(result.Outstanding.ToDictionary(
                product => product.Key.ToString(), product => new[]
                {
                    string.Create(CultureInfo.InvariantCulture, $"Only {product.Value:0.###} outstanding")
                }))
        };
    }

    private static IResult Problem(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });
}
