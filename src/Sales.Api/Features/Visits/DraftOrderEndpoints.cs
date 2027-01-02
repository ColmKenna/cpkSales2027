using System.Security.Claims;
using Sales.Api.Features.Catalog;

namespace Sales.Api.Features.Visits;

/// <summary>
///     The endpoints a rep uses to build an order at a location, submit it, and change or cancel it until it is
///     accepted. The caller is always the rep.
/// </summary>
internal static class DraftOrderEndpoints
{
    // Unit is the one that the rep saw, so that a quantity never ends up in another unit than they meant.
    // Replaces is the product that this one is ordered instead of. IsFree says that the rep gives it free of charge.
    private sealed record StartOrder(
        Guid SubmissionId,
        Guid ProductId,
        decimal Quantity,
        UnitOfMeasure Unit = UnitOfMeasure.Each,
        Guid? Replaces = null,
        bool IsFree = false);

    // State is the one that the rep saw, so that a page showing a draft never changes an order submitted since.
    // UnitPrice is the price that they saw for the quantity, and only a product new to a submitted order needs it.
    private sealed record SetQuantity(
        decimal Quantity,
        UnitOfMeasure Unit = UnitOfMeasure.Each,
        LocationOrderState State = LocationOrderState.Draft,
        decimal? UnitPrice = null,
        Guid? Replaces = null);

    // Unit and State are the ones that the rep saw, as for a quantity.
    private sealed record GiveFree(
        decimal Quantity,
        UnitOfMeasure Unit = UnitOfMeasure.Each,
        LocationOrderState State = LocationOrderState.Draft);

    // State is the one that the rep saw, as for a quantity.
    private sealed record OverridePrice(
        decimal Price, string? Reason, LocationOrderState State = LocationOrderState.Draft);

    // State is the one that the rep saw, as for a quantity.
    private sealed record SetFlag(
        bool IsFlagged, string? Note = null, LocationOrderState State = LocationOrderState.Draft);

    // Lines leaves out the free rewards of offers, which Offers says.
    private sealed record SubmitOrder(ReviewedLine[]? Lines, ReviewedOffer[]? Offers = null);

    private sealed record UnsavedOrder(OrderEntry[]? Lines);

    private sealed record ChangedOrder(int Id, IReadOnlyList<DraftOrderOffer> LostOffers);

    public static void MapDraftOrderEndpoints(this RouteGroupBuilder rep)
    {
        RouteGroupBuilder orders = rep.MapGroup("/locations/{locationId:int}/orders");
        orders.MapGet("/{orderId:int?}", ReadAsync);
        orders.MapPost("/", StartAsync);
        orders.MapPost("/offers", FindUnsavedOffersAsync);
        orders.MapPut("/{orderId:int}/lines/{productId:guid}", SetLineAsync);
        orders.MapDelete("/{orderId:int}/lines/{productId:guid}", RemoveLineAsync);
        orders.MapPut("/{orderId:int}/lines/{productId:guid}/override", OverridePriceAsync);
        orders.MapDelete("/{orderId:int}/lines/{productId:guid}/override", RemoveOverrideAsync);
        orders.MapPut("/{orderId:int}/lines/{productId:guid}/free", SetFreeLineAsync);
        orders.MapDelete("/{orderId:int}/lines/{productId:guid}/free", RemoveFreeLineAsync);
        orders.MapPut("/{orderId:int}/flag", SetFlagAsync);
        orders.MapPost("/{orderId:int}/submission", SubmitAsync);
        orders.MapPost("/{orderId:int}/cancellation", CancelAsync);
        orders.MapDelete("/{orderId:int}", DeleteAsync);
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
        CancellationToken cancellationToken)
    {
        if (request.SubmissionId == Guid.Empty)
            return ValidationProblems.SingleField(nameof(StartOrder.SubmissionId), "Give the order an id.");

        string repId = user.FindFirstValue("sub")!;
        var line = new OrderEntry(request.ProductId, request.Quantity, request.Unit);
        return Describe(request.IsFree
            ? await store.StartFreeAsync(locationId, repId, request.SubmissionId, line, cancellationToken)
            : await store.StartAsync(
                locationId, repId, request.SubmissionId, line, request.Replaces, cancellationToken));
    }

    // A POST because of the number of lines. It stores nothing.
    private static async Task<IResult> FindUnsavedOffersAsync(
        int locationId,
        UnsavedOrder request,
        ClaimsPrincipal user,
        DraftOrderStore store,
        CancellationToken cancellationToken)
    {
        if (request.Lines is not { Length: > 0 and <= CallLimits.MaxOrderLines } lines)
            return ValidationProblems.SingleField(nameof(UnsavedOrder.Lines), $"Send 1 to {CallLimits.MaxOrderLines} lines.");
        if (OrderEntry.FindProblem(lines) is { } problem)
            return ValidationProblems.SingleField(nameof(UnsavedOrder.Lines), problem);
        return await store.FindUnsavedOffersAsync(
            locationId, user.FindFirstValue("sub")!, lines, cancellationToken) is { } offers
            ? Results.Ok(offers)
            : Results.NotFound();
    }

    private static async Task<IResult> SetLineAsync(
        int locationId,
        int orderId,
        Guid productId,
        SetQuantity request,
        ClaimsPrincipal user,
        DraftOrderStore store,
        CancellationToken cancellationToken) =>
        Describe(await store.SetLineAsync(
            new SetLineRequest(
                locationId,
                user.FindFirstValue("sub")!,
                orderId,
                new OrderEntry(productId, request.Quantity, request.Unit),
                request.State,
                request.UnitPrice,
                request.Replaces),
            cancellationToken));

    private static async Task<IResult> RemoveLineAsync(
        int locationId,
        int orderId,
        Guid productId,
        ClaimsPrincipal user,
        DraftOrderStore store,
        CancellationToken cancellationToken,
        LocationOrderState state = LocationOrderState.Draft) =>
        Describe(await store.RemoveLineAsync(
            locationId, user.FindFirstValue("sub")!, orderId, productId, state, cancellationToken));

    private static async Task<IResult> OverridePriceAsync(
        int locationId,
        int orderId,
        Guid productId,
        OverridePrice request,
        ClaimsPrincipal user,
        DraftOrderStore store,
        CancellationToken cancellationToken)
    {
        if (!CatalogLimits.IsPrice(request.Price))
            return ValidationProblems.SingleField(
                nameof(OverridePrice.Price), "Enter a price above zero, with at most two decimal places.");
        if (request.Reason?.Trim() is not { Length: > 0 and <= CallLimits.MaxOverrideReasonLength } reason)
            return ValidationProblems.SingleField(
                nameof(OverridePrice.Reason), $"Give a reason of up to {CallLimits.MaxOverrideReasonLength} characters.");
        return Describe(await store.OverridePriceAsync(
            new PriceOverrideRequest(
                locationId,
                user.FindFirstValue("sub")!,
                orderId,
                productId,
                request.Price,
                reason,
                request.State),
            cancellationToken));
    }

    private static async Task<IResult> RemoveOverrideAsync(
        int locationId,
        int orderId,
        Guid productId,
        ClaimsPrincipal user,
        DraftOrderStore store,
        CancellationToken cancellationToken,
        LocationOrderState state = LocationOrderState.Draft) =>
        Describe(await store.RemoveOverrideAsync(
            locationId, user.FindFirstValue("sub")!, orderId, productId, state, cancellationToken));

    private static async Task<IResult> SetFreeLineAsync(
        int locationId,
        int orderId,
        Guid productId,
        GiveFree request,
        ClaimsPrincipal user,
        DraftOrderStore store,
        CancellationToken cancellationToken) =>
        Describe(await store.SetFreeLineAsync(
            locationId,
            user.FindFirstValue("sub")!,
            orderId,
            new OrderEntry(productId, request.Quantity, request.Unit),
            request.State,
            cancellationToken));

    private static async Task<IResult> RemoveFreeLineAsync(
        int locationId,
        int orderId,
        Guid productId,
        ClaimsPrincipal user,
        DraftOrderStore store,
        CancellationToken cancellationToken,
        LocationOrderState state = LocationOrderState.Draft) =>
        Describe(await store.RemoveFreeLineAsync(
            locationId, user.FindFirstValue("sub")!, orderId, productId, state, cancellationToken));

    private static async Task<IResult> SetFlagAsync(
        int locationId,
        int orderId,
        SetFlag request,
        ClaimsPrincipal user,
        DraftOrderStore store,
        CancellationToken cancellationToken)
    {
        string? note = request.IsFlagged && !string.IsNullOrWhiteSpace(request.Note) ? request.Note.Trim() : null;
        if (note?.Length > CallLimits.MaxOrderFlagNoteLength)
            return ValidationProblems.SingleField(
                nameof(SetFlag.Note), $"Enter a note of up to {CallLimits.MaxOrderFlagNoteLength} characters.");

        return Describe(await store.SetFlagAsync(
            new OrderFlagRequest(locationId, user.FindFirstValue("sub")!, orderId, request.IsFlagged, note, request.State),
            cancellationToken));
    }

    private static async Task<IResult> SubmitAsync(
        int locationId,
        int orderId,
        SubmitOrder request,
        ClaimsPrincipal user,
        DraftOrderStore store,
        CancellationToken cancellationToken) =>
        request.Lines is not { Length: > 0 and <= CallLimits.MaxOrderLines } lines || lines.Any(line => line is null)
            ? ValidationProblems.SingleField(nameof(SubmitOrder.Lines), $"Send 1 to {CallLimits.MaxOrderLines} lines.")
            : Describe(await store.SubmitAsync(
                locationId, user.FindFirstValue("sub")!, orderId, lines, request.Offers, cancellationToken));

    private static async Task<IResult> CancelAsync(
        int locationId,
        int orderId,
        ClaimsPrincipal user,
        DraftOrderStore store,
        CancellationToken cancellationToken) =>
        Describe(await store.CancelAsync(locationId, user.FindFirstValue("sub")!, orderId, cancellationToken));

    private static async Task<IResult> DeleteAsync(
        int locationId,
        int orderId,
        ClaimsPrincipal user,
        DraftOrderStore store,
        CancellationToken cancellationToken) =>
        Describe(await store.DeleteAsync(locationId, user.FindFirstValue("sub")!, orderId, cancellationToken));

    private static IResult Describe(DraftOrderResult result) => result.Status switch
    {
        DraftOrderStatus.Done => Results.Ok(new ChangedOrder(result.OrderId!.Value, result.LostOffers ?? [])),
        DraftOrderStatus.NotFound => Results.NotFound(),
        DraftOrderStatus.Closed => Results.Conflict(),
        DraftOrderStatus.Changed => Results.StatusCode(StatusCodes.Status412PreconditionFailed),
        DraftOrderStatus.QuantityNotAllowed => ValidationProblems.SingleField(
            nameof(SetQuantity.Quantity),
            $"Enter a quantity up to {CallLimits.MaxOrderQuantity} that fits the product's minimum and step."),
        DraftOrderStatus.Full => ValidationProblems.SingleField(
            "Lines", $"An order can have up to {CallLimits.MaxOrderLines} lines."),
        DraftOrderStatus.LastLine => ValidationProblems.SingleField(
            "Lines", "A submitted order needs at least one product. Cancel it instead."),
        DraftOrderStatus.PriceNotLower => ValidationProblems.SingleField(
            nameof(OverridePrice.Price), "Enter less than the line costs now. An override can only lower the price."),
        DraftOrderStatus.BelowFloor => ValidationProblems.SingleField(
            nameof(OverridePrice.Price), "The price is lower than your discount allowance reaches."),
        DraftOrderStatus.InOffer => ValidationProblems.SingleField(
            nameof(OverridePrice.Price), "The line is part of an offer, which can't be combined with another discount."),
        DraftOrderStatus.NotDiscontinuing => ValidationProblems.SingleField(
            nameof(GiveFree.Quantity), "Only a product that is being discontinued can be given free of charge."),
        DraftOrderStatus.OverFreeAllowance => ValidationProblems.SingleField(
            nameof(GiveFree.Quantity), "It is more than you may still give free of charge this month."),
        _ => Results.UnprocessableEntity()
    };
}
