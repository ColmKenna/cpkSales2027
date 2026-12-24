using System.Security.Claims;

namespace Sales.Api.Features.Visits;

/// <summary>The endpoints a rep uses to build an order at a location and submit it. The caller is always the rep.</summary>
internal static class DraftOrderEndpoints
{
    private sealed record StartOrder(Guid SubmissionId, Guid ProductId, int Quantity);

    private sealed record SetQuantity(int Quantity);

    private sealed record SubmitOrder(ReviewedLine[]? Lines);

    private sealed record ChangedOrder(int Id);

    public static void MapDraftOrderEndpoints(this RouteGroupBuilder rep)
    {
        RouteGroupBuilder orders = rep.MapGroup("/locations/{locationId:int}/orders");
        orders.MapGet("/{orderId:int?}", ReadAsync);
        orders.MapPost("/", StartAsync);
        orders.MapPut("/{orderId:int}/lines/{productId:guid}", SetLineAsync);
        orders.MapDelete("/{orderId:int}/lines/{productId:guid}", RemoveLineAsync);
        orders.MapPost("/{orderId:int}/submission", SubmitAsync);
    }

    private static async Task<IResult> ReadAsync(
        int locationId,
        int? orderId,
        ClaimsPrincipal user,
        DraftOrderStore store,
        CancellationToken cancellationToken)
    {
        (DraftOrderStatus status, DraftOrder? order) =
            await store.ReadAsync(locationId, user.FindFirstValue("sub")!, orderId, cancellationToken);
        return order is null ? Describe(new DraftOrderResult(status)) : Results.Ok(order);
    }

    private static async Task<IResult> StartAsync(
        int locationId,
        StartOrder request,
        ClaimsPrincipal user,
        DraftOrderStore store,
        CancellationToken cancellationToken) =>
        request.SubmissionId == Guid.Empty
            ? Problem(nameof(StartOrder.SubmissionId), "Give the order an id.")
            : CheckQuantity(request.Quantity) ?? Describe(await store.StartAsync(
                locationId,
                user.FindFirstValue("sub")!,
                request.SubmissionId,
                new OrderEntry(request.ProductId, request.Quantity),
                cancellationToken));

    private static async Task<IResult> SetLineAsync(
        int locationId,
        int orderId,
        Guid productId,
        SetQuantity request,
        ClaimsPrincipal user,
        DraftOrderStore store,
        CancellationToken cancellationToken) =>
        CheckQuantity(request.Quantity) ?? Describe(await store.SetLineAsync(
            locationId,
            user.FindFirstValue("sub")!,
            orderId,
            new OrderEntry(productId, request.Quantity),
            cancellationToken));

    private static async Task<IResult> RemoveLineAsync(
        int locationId,
        int orderId,
        Guid productId,
        ClaimsPrincipal user,
        DraftOrderStore store,
        CancellationToken cancellationToken) =>
        Describe(await store.RemoveLineAsync(
            locationId, user.FindFirstValue("sub")!, orderId, productId, cancellationToken));

    private static async Task<IResult> SubmitAsync(
        int locationId,
        int orderId,
        SubmitOrder request,
        ClaimsPrincipal user,
        DraftOrderStore store,
        CancellationToken cancellationToken) =>
        request.Lines is not { Length: > 0 and <= CallLimits.MaxOrderLines } lines || lines.Any(line => line is null)
            ? Problem(nameof(SubmitOrder.Lines), $"Send 1 to {CallLimits.MaxOrderLines} lines.")
            : Describe(await store.SubmitAsync(
                locationId, user.FindFirstValue("sub")!, orderId, lines, cancellationToken));

    private static IResult? CheckQuantity(int quantity) =>
        quantity is < 1 or > CallLimits.MaxOrderQuantity
            ? Problem(nameof(SetQuantity.Quantity), $"Enter a quantity from 1 to {CallLimits.MaxOrderQuantity}.")
            : null;

    private static IResult Problem(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });

    private static IResult Describe(DraftOrderResult result) => result.Status switch
    {
        DraftOrderStatus.Done => Results.Ok(new ChangedOrder(result.OrderId!.Value)),
        DraftOrderStatus.NotFound => Results.NotFound(),
        DraftOrderStatus.Closed => Results.Conflict(),
        DraftOrderStatus.Changed => Results.StatusCode(StatusCodes.Status412PreconditionFailed),
        DraftOrderStatus.Full => Problem("Lines", $"An order can have up to {CallLimits.MaxOrderLines} products."),
        _ => Results.UnprocessableEntity()
    };
}
