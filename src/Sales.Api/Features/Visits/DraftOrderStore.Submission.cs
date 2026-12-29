using Sales.Api.Features.Pricing;

namespace Sales.Api.Features.Visits;

internal sealed partial class DraftOrderStore
{
    /// <summary>
    ///     Submits a draft and fixes its prices, units and offers, provided that it still is what the rep reviewed. A product
    ///     that has become unavailable since a rep added it goes through, because it was on sale then. A buyer must take it
    ///     off first. Submitting the same order again succeeds without changing it.
    /// </summary>
    /// <param name="reviewed">The lines, without the free rewards of offers.</param>
    /// <param name="reviewedOffers">The offers that applied, or null when there were none.</param>
    public Task<DraftOrderResult> SubmitAsync(
        int locationId,
        OrderTaker taker,
        int orderId,
        IReadOnlyCollection<ReviewedLine> reviewed,
        IReadOnlyCollection<ReviewedOffer>? reviewedOffers = null,
        CancellationToken cancellationToken = default) =>
        ChangeAsync(
            new OrderChangeOptions(
                locationId,
                taker,
                orderId,
                LocationOrderState.Draft,
                IsDoneAlready: order => order.State != LocationOrderState.Cancelled && reviewed.ToHashSet().SetEquals(order.Lines
                    .Where(line => line is { UnitPrice: not null, IsReward: false })
                    .Select(line => new ReviewedLine(line.ProductId, line.Quantity, line.UnitPrice!.Value)))),
            (order, _) => FixAsync(
                order,
                taker,
                (lines, offers) => reviewed.ToHashSet().SetEquals(lines) && (reviewedOffers ?? []).ToHashSet().SetEquals(offers),
                cancellationToken),
            cancellationToken);

    /// <summary>
    ///     Submits a draft without saving it: fixes its prices, units and offers and makes it pending. Unless it is Done,
    ///     the order must not be saved.
    /// </summary>
    /// <param name="isReviewed">
    ///     Tells whether these lines, without the free rewards of offers, and these offers are what the taker reviewed.
    /// </param>
    public async Task<DraftOrderStatus> FixAsync(
        LocationOrder order,
        OrderTaker taker,
        Func<IReadOnlyList<ReviewedLine>, IReadOnlyList<ReviewedOffer>, bool> isReviewed,
        CancellationToken cancellationToken = default)
    {
        Guid[] productIds = [.. order.Lines.Select(line => line.ProductId).Distinct()];
        Dictionary<Guid, RepProduct> sold =
            (await products.ReadAtAsync(order.LocationId, taker.RepId, productIds, cancellationToken))
            .ToDictionary(product => product.Id);
        return await FixPricedAsync(order, taker, sold, isReviewed, cancellationToken);
    }

    internal async Task<DraftOrderStatus> FixPricedAsync(
        LocationOrder order,
        OrderTaker taker,
        IReadOnlyDictionary<Guid, RepProduct> sold,
        Func<IReadOnlyList<ReviewedLine>, IReadOnlyList<ReviewedOffer>, bool> isReviewed,
        CancellationToken cancellationToken)
    {
        if (order.Lines.Any(line => !sold.ContainsKey(line.ProductId)))
            return DraftOrderStatus.ProductUnavailable;

        // A buyer has agreed nothing with a rep yet, so there is no reason to let them buy what is off sale.
        if (taker.Buyer is not null && sold.Values.Any(product => !product.IsOrderable))
            return DraftOrderStatus.ProductUnavailable;

        DraftOrderStatus status = Fix(
            order,
            sold,
            await FindOffersAsync(order, sold, cancellationToken),
            await ReadDiscountPercentAsync(taker.RepId, cancellationToken),
            isReviewed,
            timeProvider.GetUtcNow());

        // A buyer can leave products in an order for weeks, and buys them only by placing it.
        if (status == DraftOrderStatus.Done && taker.Buyer is not null)
            order.CapturedAtUtc = order.SubmittedAtUtc!.Value;
        return status;
    }

    /// <summary>Does what <see cref="FixAsync" /> says with what the order's prices depend on, which is read already.</summary>
    /// <param name="sold">Every product on the order, at the customer's prices.</param>
    /// <param name="found">The offers that the order earns, also those that wait for their reward.</param>
    internal static DraftOrderStatus Fix(
        LocationOrder order,
        IReadOnlyDictionary<Guid, RepProduct> sold,
        IReadOnlyList<OrderOffer> found,
        decimal discountPercent,
        Func<IReadOnlyList<ReviewedLine>, IReadOnlyList<ReviewedOffer>, bool> isReviewed,
        DateTimeOffset now)
    {
        if (order.Lines.Any(line => !IsSoldLike(line, sold[line.ProductId])))
            return DraftOrderStatus.Changed;

        IReadOnlyList<OrderOffer> offers = [.. found.Where(offer => offer.Applies)];
        ClearOfferLineOverrides(order, offers);
        if (!MatchesReviewedSubmission(order, sold, offers, discountPercent, isReviewed))
            return DraftOrderStatus.Changed;

        FixLinePrices(order, sold);
        FixOffers(order, offers);
        order.State = LocationOrderState.Pending;
        order.SubmittedAtUtc = now;
        return DraftOrderStatus.Done;
    }

    private static decimal ResolveLinePrice(LocationOrderLine line, IReadOnlyDictionary<Guid, RepProduct> sold) =>
        line.IsFree ? 0m : sold[line.ProductId].PriceAt(line.Quantity);

    // An offer takes no other discount, so a lower price from the rep ends here.
    private static void ClearOfferLineOverrides(LocationOrder order, IReadOnlyList<OrderOffer> offers)
    {
        HashSet<Guid> inOffer = [.. offers.SelectMany(offer => offer.ProductIds)];
        foreach (LocationOrderLine line in order.Lines.Where(line => IsPaid(line) && inOffer.Contains(line.ProductId)))
            ClearOverride(line);
    }

    private static bool MatchesReviewedSubmission(
        LocationOrder order,
        IReadOnlyDictionary<Guid, RepProduct> sold,
        IReadOnlyList<OrderOffer> offers,
        decimal discountPercent,
        Func<IReadOnlyList<ReviewedLine>, IReadOnlyList<ReviewedOffer>, bool> isReviewed)
    {
        if (order.Lines.Any(line =>
                line.OverridePrice < DiscountAllowance.FloorFor(ResolveLinePrice(line, sold), discountPercent)))
            return false;
        ReviewedLine[] lines =
        [
            .. order.Lines.Select(line => new ReviewedLine(
                line.ProductId, line.Quantity, LowerOf(line.OverridePrice, ResolveLinePrice(line, sold))!.Value))
        ];
        ReviewedOffer[] reviewedOffers =
            [.. offers.Select(offer => new ReviewedOffer(offer.Promotion.Id, offer.Quantity, offer.Discount))];
        return isReviewed(lines, reviewedOffers);
    }

    private static void FixLinePrices(LocationOrder order, IReadOnlyDictionary<Guid, RepProduct> sold)
    {
        foreach (LocationOrderLine line in order.Lines)
        {
            decimal price = ResolveLinePrice(line, sold);
            if (line.OverridePrice < price)
                (line.UnitPrice, line.PriceBeforeOverride) = (line.OverridePrice, price);
            else
            {
                line.UnitPrice = price;
                ClearOverride(line);
            }
        }
    }
}
