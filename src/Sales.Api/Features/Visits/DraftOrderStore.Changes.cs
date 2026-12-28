using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Pricing;
using Sales.Api.Features.SelfService;

namespace Sales.Api.Features.Visits;

internal sealed partial class DraftOrderStore
{
    /// <summary>
    ///     Applies a change to an order of the rep's, and saves it unless the change refuses. It starts again from
    ///     what is stored when another request changes the order first, such as the one that accepts it.
    /// </summary>
    /// <param name="state">The state that the order must be in, draft or pending.</param>
    /// <param name="isDoneAlready">Tells whether an order in another state is what the change would make.</param>
    /// <param name="needsLocation">Whether the rep must be able to change the draft, as <see cref="CanChangeDraftAsync" /> says.</param>
    /// <param name="changedProductId">
    ///     The product that the customer buys more or less of with the change. The result then says which offers that lost.
    /// </param>
    private async Task<DraftOrderResult> ChangeAsync(
        int locationId,
        OrderTaker taker,
        int orderId,
        LocationOrderState state,
        Func<LocationOrder, RepProduct?, Task<DraftOrderStatus>> changeAsync,
        CancellationToken cancellationToken,
        Func<LocationOrder, bool>? isDoneAlready = null,
        bool needsLocation = true,
        Guid? changedProductId = null,
        bool recalculateOffers = true)
    {
        for (int attempt = 1; ; attempt++)
        {
            db.ChangeTracker.Clear();
            LocationOrder? order = await OrdersOf(taker)
                .Include(o => o.Lines).Include(o => o.RemovedLines).Include(o => o.Replacements)
                .Include(o => o.Offers).ThenInclude(offer => offer.Matches)
                .AsSplitQuery()
                .SingleOrDefaultAsync(o => o.Id == orderId && o.LocationId == locationId, cancellationToken);
            if (order is null)
                return new DraftOrderResult(DraftOrderStatus.NotFound);
            if (order.State != state || !IsOpen(order))
                return isDoneAlready?.Invoke(order) == true
                    ? new DraftOrderResult(DraftOrderStatus.Done, orderId)
                    : new DraftOrderResult(DraftOrderStatus.Closed);
            if (needsLocation && state == LocationOrderState.Draft &&
                !await CanChangeDraftAsync(orderId, taker, cancellationToken))
                return new DraftOrderResult(DraftOrderStatus.Closed);

            Dictionary<Guid, RepProduct> sold = [];
            IReadOnlyList<OrderOffer> before = [];
            if (changedProductId is { } changed)
            {
                sold = (await products.ReadAtAsync(
                        locationId, taker.RepId, [.. order.Lines.Select(line => line.ProductId).Append(changed).Distinct()], cancellationToken))
                    .ToDictionary(product => product.Id);
                if (order.Lines.Any(IsPaid))
                    before = [.. (await FindOffersAsync(order, sold, cancellationToken)).Where(offer => offer.Applies)];
            }

            RepProduct? product = changedProductId is { } id ? sold.GetValueOrDefault(id) : null;
            DraftOrderStatus status = await changeAsync(order, product);
            if (status != DraftOrderStatus.Done)
            {
                // The order and its lines are read one after the other. Another request can have changed them in between,
                // and what was refused is then not the order as it is.
                int? revision = await db.LocationOrders.Where(o => o.Id == orderId)
                    .Select(o => (int?)o.Revision).SingleOrDefaultAsync(cancellationToken);
                if (revision != order.Revision && attempt < MaxAttempts)
                    continue;
                return new DraftOrderResult(status);
            }

            // A repeated request changes nothing, and must not get in the way of others.
            if (!db.ChangeTracker.HasChanges())
                return new DraftOrderResult(DraftOrderStatus.Done, orderId);

            bool isPending = recalculateOffers && state == LocationOrderState.Pending && order.State == state;
            IReadOnlyList<OrderOffer> after = isPending || before.Count > 0
                ? await FindOffersAsync(order, sold, cancellationToken)
                : [];
            if (isPending)
                FixOffers(order, after);
            OrderOffer[] lost = recalculateOffers ? FindLost(before, after, isPending) : [];
            order.Revision++;
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                return new DraftOrderResult(DraftOrderStatus.Done, orderId)
                {
                    LostOffers = lost.Length == 0
                        ? null
                        : await DescribeOffersAsync(lost, taker.RepId, cancellationToken)
                };
            }
            catch (DbUpdateException) when (attempt < MaxAttempts)
            {
                // The revision moved on, or another request has just added the same line.
            }
        }
    }
}
