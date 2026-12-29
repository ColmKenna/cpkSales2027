using Microsoft.EntityFrameworkCore;

namespace Sales.Api.Features.Visits;

internal sealed partial class DraftOrderStore
{
    private readonly record struct OrderChangeOptions(
        int LocationId,
        OrderTaker Taker,
        int OrderId,
        LocationOrderState State,
        Func<LocationOrder, bool>? IsDoneAlready = null,
        bool NeedsLocation = true,
        Guid? ChangedProductId = null,
        bool RecalculateOffers = true);

    private async Task<DraftOrderResult> RunWithRetryAsync(
        Func<bool, Task<DraftOrderResult?>> attemptAsync)
    {
        for (int attempt = 1; ; attempt++)
        {
            db.ChangeTracker.Clear();
            bool canRetry = attempt < MaxAttempts;
            try
            {
                if (await attemptAsync(canRetry) is { } result)
                    return result;
            }
            catch (DbUpdateException) when (canRetry)
            {
                // The revision moved on, or another request changed the order or allowance first.
            }
        }
    }

    /// <summary>
    ///     Applies a change to an order of the rep's, and saves it unless the change refuses. It starts again from
    ///     what is stored when another request changes the order first, such as the one that accepts it.
    /// </summary>
    private Task<DraftOrderResult> ChangeAsync(
        OrderChangeOptions options,
        Func<LocationOrder, RepProduct?, Task<DraftOrderStatus>> changeAsync,
        CancellationToken cancellationToken) =>
        RunWithRetryAsync(canRetry => TryChangeOnceAsync(options, changeAsync, canRetry, cancellationToken));

    private async Task<DraftOrderResult?> TryChangeOnceAsync(
        OrderChangeOptions options,
        Func<LocationOrder, RepProduct?, Task<DraftOrderStatus>> changeAsync,
        bool canRetry,
        CancellationToken cancellationToken)
    {
        (LocationOrder? order, DraftOrderResult? refusal) = await LoadOrderForChangeAsync(options, cancellationToken);
        if (refusal is not null)
            return refusal;

        (Dictionary<Guid, RepProduct> sold, IReadOnlyList<OrderOffer> before, RepProduct? product) =
            await ReadChangeContextAsync(options, order!, cancellationToken);
        DraftOrderStatus status = await changeAsync(order!, product);
        if (status != DraftOrderStatus.Done)
            return canRetry && await HasRevisionChangedAsync(options.OrderId, order!.Revision, cancellationToken)
                ? null
                : new DraftOrderResult(status);

        // A repeated request changes nothing, and must not get in the way of others.
        return !db.ChangeTracker.HasChanges()
            ? new DraftOrderResult(DraftOrderStatus.Done, options.OrderId)
            : await SaveChangedOrderAsync(options, order!, sold, before, cancellationToken);
    }

    private async Task<(LocationOrder? Order, DraftOrderResult? Refusal)> LoadOrderForChangeAsync(
        OrderChangeOptions options, CancellationToken cancellationToken)
    {
        LocationOrder? order = await OrdersOf(options.Taker)
            .Include(o => o.Lines).Include(o => o.RemovedLines).Include(o => o.Replacements)
            .Include(o => o.Offers).ThenInclude(offer => offer.Matches)
            .AsSplitQuery()
            .SingleOrDefaultAsync(o => o.Id == options.OrderId && o.LocationId == options.LocationId, cancellationToken);
        if (order is null)
            return (null, new DraftOrderResult(DraftOrderStatus.NotFound));
        if (order.State != options.State || !IsOpen(order))
            return (null, options.IsDoneAlready?.Invoke(order) == true
                ? new DraftOrderResult(DraftOrderStatus.Done, options.OrderId)
                : new DraftOrderResult(DraftOrderStatus.Closed));
        if (options.NeedsLocation && options.State == LocationOrderState.Draft &&
            !await CanChangeDraftAsync(options.OrderId, options.Taker, cancellationToken))
            return (null, new DraftOrderResult(DraftOrderStatus.Closed));
        return (order, null);
    }

    private async Task<(Dictionary<Guid, RepProduct> Sold, IReadOnlyList<OrderOffer> Before, RepProduct? ChangedProduct)>
        ReadChangeContextAsync(OrderChangeOptions options, LocationOrder order, CancellationToken cancellationToken)
    {
        if (options.ChangedProductId is not { } changed)
            return ([], [], null);

        Guid[] productIds = [.. order.Lines.Select(line => line.ProductId).Append(changed).Distinct()];
        Dictionary<Guid, RepProduct> sold =
            (await products.ReadAtAsync(options.LocationId, options.Taker.RepId, productIds, cancellationToken))
            .ToDictionary(product => product.Id);
        IReadOnlyList<OrderOffer> before = order.Lines.Any(IsPaid)
            ? [.. (await FindOffersAsync(order, sold, cancellationToken)).Where(offer => offer.Applies)]
            : [];
        return (sold, before, sold.GetValueOrDefault(changed));
    }

    // The order and its lines are read one after the other. Another request can have changed them in between,
    // and what was refused is then not the order as it is.
    private async Task<bool> HasRevisionChangedAsync(
        int orderId, int expectedRevision, CancellationToken cancellationToken) =>
        await db.LocationOrders.Where(o => o.Id == orderId)
            .Select(o => (int?)o.Revision).SingleOrDefaultAsync(cancellationToken) != expectedRevision;

    private async Task<DraftOrderResult> SaveChangedOrderAsync(
        OrderChangeOptions options,
        LocationOrder order,
        Dictionary<Guid, RepProduct> sold,
        IReadOnlyList<OrderOffer> before,
        CancellationToken cancellationToken)
    {
        bool isPending = options.RecalculateOffers &&
            options.State == LocationOrderState.Pending && order.State == options.State;
        IReadOnlyList<OrderOffer> after = isPending || before.Count > 0
            ? await FindOffersAsync(order, sold, cancellationToken)
            : [];
        if (isPending)
            FixOffers(order, after);
        OrderOffer[] lost = options.RecalculateOffers ? FindLost(before, after, isPending) : [];
        order.Revision++;
        await db.SaveChangesAsync(cancellationToken);
        return new DraftOrderResult(DraftOrderStatus.Done, options.OrderId)
        {
            LostOffers = lost.Length == 0
                ? null
                : await DescribeOffersAsync(lost, options.Taker.RepId, cancellationToken)
        };
    }
}
