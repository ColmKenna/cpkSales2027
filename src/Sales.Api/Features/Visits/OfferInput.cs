using Sales.Api.Features.Catalog;
using Sales.Api.Features.Pricing;

namespace Sales.Api.Features.Visits;

// The reps' tablet app compiles this file too, so that both work out the same offers. It must not need the database.

/// <summary>A line that the customer pays for.</summary>
/// <param name="Price">What one costs before the rep lowers the price.</param>
/// <param name="OverridePrice">The lower price that the rep gave, or null.</param>
/// <param name="IsAgreed">
///     Whether that price was agreed on a submitted order, so that no offer takes it away. On a draft the offer wins, but
///     uses other lines first.
/// </param>
internal sealed record PricedLine(
    Guid ProductId, decimal Quantity, UnitOfMeasure Unit, decimal Price, decimal? OverridePrice, bool IsAgreed = false);

/// <summary>What an order's offers depend on.</summary>
/// <param name="Priced">Every line that the customer pays for and that has a price.</param>
/// <param name="Lines">Those of them that can count towards the candidates, from <see cref="LinesFor" />.</param>
/// <param name="Candidates">The promotions that use lines.</param>
internal sealed record OfferInput(
    IReadOnlyList<PricedLine> Priced,
    IReadOnlyList<OfferLine> Lines,
    IReadOnlyList<OfferCandidate> Candidates,
    IReadOnlyList<SpendThresholdPromotion> Thresholds)
{
    /// <summary>Lists the lines that can count towards promotions, in the order in which offers use them.</summary>
    public static OfferLine[] LinesFor(IEnumerable<PricedLine> priced) =>
    [
        .. priced
            .Where(line => !line.IsAgreed)
            .OrderBy(line => line.OverridePrice is not null)
            .ThenByDescending(line => line.Quantity)
            .ThenBy(line => line.ProductId)
            .Select(line => new OfferLine(line.ProductId, line.Quantity, line.Unit, line.Price))
    ];

    /// <summary>Works out the offers that the order earns, with the spend threshold that applies on top of them.</summary>
    public IReadOnlyList<OrderOffer> FindOffers() => WithThreshold(OrderOffers.Find(Lines, Candidates));

    internal IReadOnlyList<OrderOffer> WithThreshold(IReadOnlyList<OrderOffer> offers) =>
        Thresholds.Count > 0 && FindSpendThreshold(offers) is { } spend ? [.. offers, spend] : offers;

    /// <summary>Finds the spend threshold that the order is close to, or null.</summary>
    public SpendWithinReach? FindSpendWithinReach() =>
        FindSpendWithinReach(OrderOffers.Find(Lines, Candidates));

    internal SpendWithinReach? FindSpendWithinReach(IReadOnlyList<OrderOffer> offers) =>
        Thresholds.Count == 0 ? null : OrderOffers.FindSpendWithinReach(SpendOf(offers), Thresholds);

    /// <summary>
    ///     Finds the spend threshold that applies on top of an order's other offers. What the rep takes off does not stop
    ///     the order from reaching it.
    /// </summary>
    private OrderOffer? FindSpendThreshold(IReadOnlyList<OrderOffer> others)
    {
        // A draft does not use the rep's price on a line that another offer uses.
        HashSet<Guid> inOffer = [.. others.SelectMany(offer => offer.ProductIds)];
        return OrderOffers.FindSpendThreshold(
            SpendOf(others),
            Priced.Sum(line => Quantities.Cost(
                line.Quantity,
                !inOffer.Contains(line.ProductId) && line.OverridePrice < line.Price ? line.OverridePrice.Value : line.Price)) -
            others.Sum(offer => offer.Discount),
            Thresholds);
    }

    /// <summary>What the order comes to for a spend threshold, after its other offers.</summary>
    private decimal SpendOf(IReadOnlyList<OrderOffer> others) =>
        Priced.Sum(line => Quantities.Cost(line.Quantity, line.Price)) - others.Sum(offer => offer.Discount);
}

/// <summary>What offers give free of a product.</summary>
internal sealed record FreeReward(Guid ProductId, UnitOfMeasure Unit, decimal Quantity)
{
    /// <summary>Lists what offers give free, with one for each product however many offers give it.</summary>
    public static IEnumerable<FreeReward> Of(IEnumerable<OrderOffer> offers) => offers
        .Where(offer => offer.Applies)
        .Select(offer => (offer.Quantity, Terms: offer.Promotion as BuyXGetYPromotion))
        .Where(offer => offer.Terms is { IsFree: true })
        .GroupBy(offer => (offer.Terms!.RewardProductId, offer.Terms.RewardUnit), offer => offer.Quantity)
        .Select(reward => new FreeReward(reward.Key.RewardProductId, reward.Key.RewardUnit, reward.Sum()));
}
